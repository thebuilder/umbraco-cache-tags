using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TheBuilder.CacheTags.Configuration;
using TheBuilder.CacheTags.Delivery;
using TheBuilder.CacheTags.Ledger;
using TheBuilder.CacheTags.Storage;
using TheBuilder.CacheTags.Targets;

namespace TheBuilder.CacheTags.Tests;

/// <summary>The delivery worker and the heartbeat run for the life of the site: an error must not stop them, or the host.</summary>
public sealed class BackgroundLoopTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static OptionsValidationException Invalid()
        => new(Options.DefaultName, typeof(CacheTagsOptions), ["CacheTags:MaxHeaderKeys must be above 1."]);

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(Patience);
        while (condition() is false)
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    [Fact]
    public async Task The_delivery_worker_keeps_running_when_its_settings_cannot_be_read()
    {
        using var database = new TestDatabase(installed: false);
        var fail = true;
        var options = new TestOptions(() => fail ? throw Invalid() : new CacheTagsOptions());
        var signal = new DeliverySignal();
        var worker = new DeliveryWorker(database.Package, null!, null!, null!, null!, signal, options, NullLogger<DeliveryWorker>.Instance);

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await Until(() => options.Reads >= 1);
            fail = false;
            signal.Wake();
            await Until(() => options.Reads >= 2);

            Assert.False(worker.ExecuteTask!.IsCompleted);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    /// <summary>A target that never answers.</summary>
    private sealed class HangingTarget : IPurgeTarget
    {
        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string Type => "hanging";

        public async Task<string?> SendAsync(PurgeRequest request, CacheTagsTargetOptions target, CancellationToken cancellationToken)
        {
            Reached.TrySetResult();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return null;
        }
    }

    [Fact]
    public async Task Changes_are_released_while_a_target_does_not_answer()
    {
        using var database = new TestDatabase();
        using var notInstalled = new TestDatabase(installed: false);
        TimeProvider time = TimeProvider.System;
        var options = new TestOptions(new CacheTagsOptions { Targets = { ["frontend"] = new CacheTagsTargetOptions { Type = "hanging" } } });
        var ledger = new LedgerStore(database.Package);
        var keySets = new KeySetStore(database.Package);
        var transport = new DatabaseAckTransport(database.Package);
        var identity = new ServerIdentity(time);
        var signal = new DeliverySignal();
        var target = new HangingTarget();
        var eviction = new OutputCacheEviction(Fake.Of<IServiceProvider>());
        var targets = new PurgeTargets(options, null!, notInstalled.Package, [target], new ConfigurationBuilder().Build(), time, NullLogger<PurgeTargets>.Instance);
        var recorder = new ChangeRecorder(new PurgePlanner(new PurgePlannerTests.Tree()), database.Package, ledger, identity, signal, options, NullLogger<ChangeRecorder>.Instance);
        var acks = new AckProcessor(ledger, keySets, eviction, transport, identity, signal, options, time, NullLogger<AckProcessor>.Instance);
        var changes = new CacheTagsChanges(recorder, acks, time);
        var delivery = new DeliveryWorker(
            database.Package,
            recorder,
            acks,
            new IndexStage(ledger, transport, null!, eviction, identity, targets, options, time, NullLogger<IndexStage>.Instance),
            new Releaser(ledger, keySets, transport, identity, targets, options, time, NullLogger<Releaser>.Instance),
            signal,
            options,
            NullLogger<DeliveryWorker>.Instance);
        var purges = new PurgeWorker(
            database.Package,
            new PurgeSender(ledger, [target], targets, identity, options, time, NullLogger<PurgeSender>.Instance),
            signal,
            options,
            NullLogger<PurgeWorker>.Instance);

        await delivery.StartAsync(CancellationToken.None);
        await purges.StartAsync(CancellationToken.None);
        try
        {
            changes.Record(["x-first"]);
            await target.Reached.Task.WaitAsync(Patience);

            changes.Record(["x-second"]);
            await Until(() => ledger.Latest(10).Count(change => change.Stage == ChangeStage.Released) == 2);
        }
        finally
        {
            await delivery.StopAsync(CancellationToken.None);
            await purges.StopAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task The_heartbeat_beats_again_once_its_settings_can_be_read()
    {
        using var database = new TestDatabase();
        var fail = true;
        var options = new TestOptions(() => fail ? throw Invalid() : new CacheTagsOptions());
        var transport = new DatabaseAckTransport(database.Package);
        var time = new FastTime();
        var heartbeat = new Heartbeat(transport, database.Package, new ServerIdentity(time), options, time, NullLogger<Heartbeat>.Instance);

        await heartbeat.StartAsync(CancellationToken.None);
        try
        {
            await Until(() => options.Reads >= 1);
            fail = false;
            await Until(() => transport.GetServersAsync().Result.Count == 1);

            Assert.False(heartbeat.ExecuteTask!.IsCompleted);
        }
        finally
        {
            await heartbeat.StopAsync(CancellationToken.None);
        }
    }

    private static (IConfigurationRoot Configuration, IOptionsMonitor<CacheTagsOptions> Options) Settings(params (string Key, string Value)[] values)
    {
        IConfigurationRoot configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(value => new KeyValuePair<string, string?>(value.Key, value.Value)))
            .Build();
        ServiceProvider services = new ServiceCollection().AddLogging().AddCacheTagsOptions(configuration).BuildServiceProvider();
        return (configuration, services.GetRequiredService<IOptionsMonitor<CacheTagsOptions>>());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("ten")]
    public void Settings_that_become_invalid_on_a_reload_keep_their_last_valid_values(string invalid)
    {
        (IConfigurationRoot configuration, IOptionsMonitor<CacheTagsOptions> options) = Settings(("CacheTags:MaxHeaderKeys", "7"));
        Assert.Equal(7, options.CurrentValue.MaxHeaderKeys);

        configuration["CacheTags:MaxHeaderKeys"] = invalid;
        configuration.Reload();
        Assert.Equal(7, options.CurrentValue.MaxHeaderKeys);

        configuration["CacheTags:MaxHeaderKeys"] = "3";
        configuration.Reload();
        Assert.Equal(3, options.CurrentValue.MaxHeaderKeys);
    }

    [Fact]
    public void A_header_limit_must_leave_room_past_umbraco()
    {
        (_, IOptionsMonitor<CacheTagsOptions> tooSmall) = Settings(("CacheTags:MaxHeaderKeys", "1"));
        (_, IOptionsMonitor<CacheTagsOptions> smallest) = Settings(("CacheTags:MaxHeaderKeys", "2"));

        Assert.Throws<OptionsValidationException>(() => tooSmall.CurrentValue);
        Assert.Equal(2, smallest.CurrentValue.MaxHeaderKeys);
    }

    [Fact]
    public void Settings_that_are_invalid_from_the_start_still_fail()
    {
        (_, IOptionsMonitor<CacheTagsOptions> options) = Settings(("CacheTags:MaxHeaderKeys", "0"));

        Assert.Throws<OptionsValidationException>(() => options.CurrentValue);
    }
}
