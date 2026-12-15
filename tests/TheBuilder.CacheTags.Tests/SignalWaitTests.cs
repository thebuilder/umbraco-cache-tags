using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TheBuilder.CacheTags.Configuration;
using TheBuilder.CacheTags.Delivery;
using TheBuilder.CacheTags.Ledger;
using TheBuilder.CacheTags.Storage;
using TheBuilder.CacheTags.Targets;

namespace TheBuilder.CacheTags.Tests;

/// <summary>
///     How long a site's own change waits for its signal (ICacheTagsChanges.RecordAndWait), recorded and
///     released against the ledger in SQLite. Only this server runs, and it never reports the signal
///     unless a test says so.
/// </summary>
public sealed class SignalWaitTests : IDisposable
{
    private static readonly DateTime Noon = new(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
    private const string SearchKey = "x-search-news";

    private readonly TestDatabase _database = new();
    private readonly ManualTime _time = new(Noon);
    private readonly TestOptions _options = new(new CacheTagsOptions { Targets = { ["nextjs"] = new CacheTagsTargetOptions { Type = "test" } } });
    private readonly LedgerStore _ledger;
    private readonly ServerIdentity _identity;
    private readonly AckProcessor _acks;
    private readonly ICacheTagsChanges _changes;
    private readonly Releaser _releaser;

    public SignalWaitTests()
    {
        _ledger = new LedgerStore(_database.Package);
        _identity = new ServerIdentity(_time);
        var keySets = new KeySetStore(_database.Package);
        var transport = new DatabaseAckTransport(_database.Package);
        _acks = new AckProcessor(_ledger, keySets, new OutputCacheEviction(Fake.Of<IServiceProvider>()), transport, _identity, new DeliverySignal(), _options, _time, NullLogger<AckProcessor>.Instance);
        var recorder = new ChangeRecorder(new PurgePlanner(new PurgePlannerTests.Tree()), _database.Package, _ledger, _identity, new DeliverySignal(), _options, NullLogger<ChangeRecorder>.Instance);
        _changes = new CacheTagsChanges(recorder, _acks, _time);
        var targets = new PurgeTargets(_options, new TargetStore(_database.Package, _time), _database.Package, [new NoTarget()], new ConfigurationBuilder().Build(), _time, NullLogger<PurgeTargets>.Instance);
        _releaser = new Releaser(_ledger, keySets, transport, _identity, targets, _options, _time, NullLogger<Releaser>.Instance);
    }

    public void Dispose() => _database.Dispose();

    [Fact]
    public async Task A_change_without_a_wait_of_its_own_is_sent_after_sixty_seconds()
    {
        Guid id = _changes.Record([SearchKey], waitFor: "search-index");

        await ReleaseAt(TimeSpan.FromSeconds(59));
        Assert.Empty(_ledger.PurgesOf(id));

        await ReleaseAt(TimeSpan.FromSeconds(60));
        Assert.Equal([SearchKey], Assert.Single(_ledger.PurgesOf(id)).Keys);
    }

    [Fact]
    public async Task A_change_that_waits_five_minutes_is_not_sent_at_sixty_seconds_but_is_at_five_minutes()
    {
        Guid id = _changes.RecordAndWait([SearchKey], "search-index", TimeSpan.FromMinutes(5), "news published");

        await ReleaseAt(TimeSpan.FromMinutes(2));
        Assert.Empty(_ledger.PurgesOf(id));

        await ReleaseAt(TimeSpan.FromSeconds(299));
        Assert.Empty(_ledger.PurgesOf(id));

        await ReleaseAt(TimeSpan.FromMinutes(5));
        Assert.Equal([SearchKey], Assert.Single(_ledger.PurgesOf(id)).Keys);
    }

    [Fact]
    public async Task A_change_that_waits_long_is_sent_as_soon_as_every_server_reports_its_signal()
    {
        Guid id = _changes.RecordAndWait([SearchKey], "search-index", TimeSpan.FromMinutes(10), "news published");

        _time.UtcNow = Noon.AddSeconds(90);
        _changes.Applied("search-index");
        await _acks.ProcessAsync(CancellationToken.None);
        await _releaser.ReleaseAsync(CancellationToken.None);

        Assert.Equal([SearchKey], Assert.Single(_ledger.PurgesOf(id)).Keys);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(59)]
    [InlineData(15 * 60 + 1)]
    public void A_wait_under_sixty_seconds_or_past_fifteen_minutes_is_refused(int seconds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _changes.RecordAndWait([SearchKey], "search-index", TimeSpan.FromSeconds(seconds)));
        Assert.Empty(_ledger.Latest(10));
    }

    [Fact]
    public async Task A_wait_of_fifteen_minutes_is_allowed()
    {
        Guid id = _changes.RecordAndWait([SearchKey], "search-index", TimeSpan.FromMinutes(15));

        await ReleaseAt(TimeSpan.FromMinutes(14));
        Assert.Empty(_ledger.PurgesOf(id));

        await ReleaseAt(TimeSpan.FromMinutes(15));
        Assert.Single(_ledger.PurgesOf(id));
    }

    [Fact]
    public async Task A_report_made_just_before_a_change_that_waits_for_slow_data_does_not_count_for_it()
    {
        // The writer's queue was empty a moment before the editor published.
        _changes.Applied("search-index");
        _time.UtcNow = Noon.AddSeconds(1);
        Guid id = _changes.RecordAndWait([SearchKey], "search-index", TimeSpan.FromMinutes(5));
        await _acks.ProcessAsync(CancellationToken.None);

        await ReleaseAt(TimeSpan.FromSeconds(2));
        Assert.Empty(_ledger.PurgesOf(id));

        // Written, and reported, after the change.
        _time.UtcNow = Noon.AddSeconds(40);
        _changes.Applied("search-index");
        await _acks.ProcessAsync(CancellationToken.None);
        await _releaser.ReleaseAsync(CancellationToken.None);

        Assert.Single(_ledger.PurgesOf(id));
    }

    [Fact]
    public async Task Many_changes_waiting_minutes_for_their_signal_do_not_hold_back_a_newer_change_past_its_timeout()
    {
        for (var i = 0; i < Releaser.PageSize + 50; i++)
        {
            _changes.RecordAndWait([SearchKey], "search-index", TimeSpan.FromMinutes(10));
        }

        _time.UtcNow = Noon.AddSeconds(1);
        Guid newer = _changes.Record(["x-dictionary-da"], waitFor: "dictionary");

        await ReleaseAt(TimeSpan.FromMinutes(2));

        Assert.Single(_ledger.PurgesOf(newer));
    }

    [Fact]
    public async Task Many_changes_waiting_minutes_for_their_signal_do_not_hide_a_newer_change_from_its_report()
    {
        for (var i = 0; i < 600; i++)
        {
            _changes.RecordAndWait([SearchKey], "search-index", TimeSpan.FromMinutes(10));
        }

        _time.UtcNow = Noon.AddSeconds(1);
        Guid newer = _changes.Record(["x-dictionary-da"], waitFor: "dictionary");
        _time.UtcNow = Noon.AddSeconds(5);
        _changes.Applied("dictionary");
        await _acks.ProcessAsync(CancellationToken.None);

        await ReleaseAt(TimeSpan.FromSeconds(6));

        Assert.Single(_ledger.PurgesOf(newer));
    }

    [Fact]
    public void A_class_written_against_an_earlier_version_still_loads_and_refuses_only_the_new_method()
    {
        ICacheTagsChanges earlier = new EarlierChanges();

        Assert.Throws<NotSupportedException>(() => earlier.RecordAndWait([SearchKey], "search-index", TimeSpan.FromMinutes(5)));
    }

    private Task<int> ReleaseAt(TimeSpan afterNoon)
    {
        _time.UtcNow = Noon + afterNoon;
        return _releaser.ReleaseAsync(CancellationToken.None);
    }

    // Implements only what the interface had before RecordAndWait.
    private sealed class EarlierChanges : ICacheTagsChanges
    {
        public Guid Record(IEnumerable<string> keys, string? waitFor = null, string? reason = null) => Guid.Empty;

        public void Applied(string signal)
        {
        }
    }

    private sealed class NoTarget : IPurgeTarget
    {
        public string Type => "test";

        public Task<string?> SendAsync(PurgeRequest request, CacheTagsTargetOptions target, CancellationToken cancellationToken)
            => Task.FromResult<string?>(null);
    }
}
