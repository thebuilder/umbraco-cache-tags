using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TheBuilder.CacheTags.Composition;
using TheBuilder.CacheTags.Configuration;
using TheBuilder.CacheTags.Delivery;
using TheBuilder.CacheTags.Ledger;
using TheBuilder.CacheTags.Storage;
using Umbraco.Cms.Core.Cache;
using Umbraco.Cms.Core.Configuration.Models;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.Services.Changes;
using Umbraco.Cms.Core.Strings;
using Umbraco.Cms.Core.Sync;

namespace TheBuilder.CacheTags.Tests;

/// <summary>
///     A change to a library element, from Umbraco's tree change to the change recorded, and back from the
///     cache refresh to this server's ack. Umbraco 17 has no library, so the handlers run over content's
///     tree change and refresh there, which have the same shape as the elements' own.
/// </summary>
public sealed class LibraryElementTests : IDisposable
{
    private static readonly IShortStringHelper Strings = new DefaultShortStringHelper(new DefaultShortStringHelperConfig().WithDefault(new RequestHandlerSettings()));
    private static readonly Guid Key = new("40000000-0000-0000-0000-000000000001");

    private readonly TestDatabase _database = new();
    private readonly ServerIdentity _identity = new(TimeProvider.System);
    private readonly LedgerStore _ledger;
    private readonly AckProcessor _acks;
    private readonly ChangeRecorder _recorder;
    private readonly LibraryElementChangeHandler<IContent, ContentTreeChangeNotification> _changes;
    private readonly LibraryElementRefreshHandler<ContentCacheRefresherNotification> _refreshes;
    private readonly Content _element = new("Author", -1, new ContentType(Strings, -1) { Id = 1050, Alias = "author" }) { Id = 1061, Key = Key, Path = "-1,1061" };

    public LibraryElementTests()
    {
        var options = new TestOptions(new CacheTagsOptions());
        _ledger = new LedgerStore(_database.Package);
        _acks = new AckProcessor(
            _ledger,
            new KeySetStore(_database.Package),
            new OutputCacheEviction(Fake.Of<IServiceProvider>()),
            new DatabaseAckTransport(_database.Package),
            _identity,
            new DeliverySignal(),
            options,
            TimeProvider.System,
            NullLogger<AckProcessor>.Instance);
        _recorder = new ChangeRecorder(new PurgePlanner(new PurgePlannerTests.Tree()), _database.Package, _ledger, _identity, new DeliverySignal(), options, NullLogger<ChangeRecorder>.Instance);
        _changes = new(_recorder, TimeProvider.System, NullLogger<SourceChangeHandlers>.Instance);
        _refreshes = new(_acks, NullLogger<RefresherHandlers>.Instance);
    }

    public void Dispose() => _database.Dispose();

    private void Raise(TreeChangeTypes types, string[]? published = null, string[]? unpublished = null)
        => _changes.Handle(new ContentTreeChangeNotification(_element, types, published, unpublished, new EventMessages()));

    private async Task<IReadOnlyList<string>> AcknowledgedAfterAsync(TreeChangeTypes types, string[]? published = null, string[]? unpublished = null)
    {
        LedgerEntry recorded = Assert.Single(_ledger.InStage(ChangeStage.Pending, 10));
        var payload = new ContentCacheRefresher.JsonPayload { Id = 1061, Key = Key, ChangeTypes = types, PublishedCultures = published, UnpublishedCultures = unpublished };
        await _refreshes.HandleAsync(new ContentCacheRefresherNotification(new[] { payload }, MessageType.RefreshByPayload), CancellationToken.None);
        await _acks.ProcessAsync(CancellationToken.None);
        return _database.Sql.Fetch<string>("SELECT Server FROM theBuilderCacheTagsAck WHERE EventId = @0", recorded.Id);
    }

    [Fact]
    public async Task A_publish_purges_the_pages_showing_the_element_and_waits_for_its_own_refresh()
    {
        Raise(TreeChangeTypes.RefreshNode, published: ["*"]);

        LedgerEntry recorded = Assert.Single(_ledger.Latest(10));
        Assert.Equal(["element-40000000-0000-0000-0000-000000000001", "search-elements"], recorded.Plan.Keys.Order(StringComparer.Ordinal));
        Assert.False(recorded.Plan.Everything);
        Assert.Null(recorded.Plan.Roots);
        Assert.False(IndexCheck.WaitsFor(recorded.Change, recorded.Plan));

        Assert.Empty(await AcknowledgedAfterAsync(TreeChangeTypes.RefreshNode));
        Assert.Equal([_identity.Name], await AcknowledgedAfterAsync(TreeChangeTypes.RefreshNode, published: ["*"]));
    }

    [Fact]
    public async Task An_unpublish_waits_for_the_refresh_that_takes_the_element_down()
    {
        Raise(TreeChangeTypes.RefreshNode, unpublished: ["*"]);

        Assert.Equal(ChangeKind.ElementUnpublished, Assert.Single(_ledger.Latest(10)).Change.Kind);
        Assert.Empty(await AcknowledgedAfterAsync(TreeChangeTypes.RefreshNode));
        Assert.Equal([_identity.Name], await AcknowledgedAfterAsync(TreeChangeTypes.RefreshNode, unpublished: ["*"]));
    }

    [Fact]
    public async Task An_element_trashed_with_its_folder_is_purged_though_its_refresh_names_no_culture()
    {
        ((IContentBase)_element).GetType().GetProperty(nameof(IContentBase.Trashed))!.SetValue(_element, true);

        Raise(TreeChangeTypes.RefreshNode);

        Assert.Equal(ChangeKind.ElementTrashed, Assert.Single(_ledger.Latest(10)).Change.Kind);
        Assert.Equal([_identity.Name], await AcknowledgedAfterAsync(TreeChangeTypes.RefreshNode));
    }

    [Fact]
    public async Task A_delete_is_purged_once_the_element_is_removed()
    {
        Raise(TreeChangeTypes.Remove);

        Assert.Equal(ChangeKind.ElementDeleted, Assert.Single(_ledger.Latest(10)).Change.Kind);
        Assert.Equal([_identity.Name], await AcknowledgedAfterAsync(TreeChangeTypes.Remove));
    }

    [Theory]
    [InlineData(TreeChangeTypes.RefreshNode)] // a draft save
    [InlineData(TreeChangeTypes.RefreshBranch)] // a move to another folder, or a copy
    public void A_change_that_publishes_nothing_is_not_recorded(TreeChangeTypes types)
    {
        Raise(types);

        Assert.Empty(_ledger.Latest(10));
    }

    /// <summary>Umbraco's own element types, where this Umbraco version has them, through the handlers the composer registers.</summary>
    [Fact]
    public async Task Umbracos_own_element_notifications_reach_the_handlers_from_18_on()
    {
        Assembly core = typeof(IContent).Assembly;
        var services = new ServiceCollection();
        services.AddSingleton(_recorder).AddSingleton(_acks).AddSingleton(TimeProvider.System).AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance).AddLogging();

        LibraryElements.Register(services);

        if (core.GetName().Version!.Major < 18)
        {
            Assert.DoesNotContain(services, service => service.ServiceType.IsGenericType && service.ServiceType.Name.StartsWith("INotification", StringComparison.Ordinal));
            return;
        }

        await using ServiceProvider provider = services.BuildServiceProvider();
        Type elementType = core.GetType("Umbraco.Cms.Core.Models.IElement", throwOnError: true)!;
        object element = Activator.CreateInstance(
            core.GetType("Umbraco.Cms.Core.Models.Element", throwOnError: true)!,
            "Author",
            new ContentType(Strings, -1) { Id = 1050, Alias = "author", IsElement = true },
            null)!;
        ((IContentBase)element).Key = Key;
        Type changed = core.GetType("Umbraco.Cms.Core.Notifications.ElementTreeChangeNotification", throwOnError: true)!;
        object change = Activator.CreateInstance(typeof(TreeChange<>).MakeGenericType(elementType), element, TreeChangeTypes.RefreshNode, new[] { "*" }, null)!;
        dynamic handler = provider.GetRequiredService(typeof(INotificationHandler<>).MakeGenericType(changed));
        handler.GetType().GetMethod("Handle").Invoke(handler, new[] { Activator.CreateInstance(changed, change, new EventMessages()) });

        LedgerEntry recorded = Assert.Single(_ledger.InStage(ChangeStage.Pending, 10));
        Assert.Contains("element-40000000-0000-0000-0000-000000000001", recorded.Plan.Keys);

        Type payloadType = core.GetType("Umbraco.Cms.Core.Cache.ElementCacheRefresher+JsonPayload", throwOnError: true)!;
        object payload = Activator.CreateInstance(payloadType, 1061, Key, TreeChangeTypes.RefreshNode)!;
        payloadType.GetProperty("PublishedCultures")!.SetValue(payload, new[] { "*" });
        Array payloads = Array.CreateInstance(payloadType, 1);
        payloads.SetValue(payload, 0);
        Type refreshed = core.GetType("Umbraco.Cms.Core.Notifications.ElementCacheRefresherNotification", throwOnError: true)!;
        dynamic refresher = provider.GetRequiredService(typeof(INotificationAsyncHandler<>).MakeGenericType(refreshed));
        await (Task)refresher.GetType().GetMethod("HandleAsync", new[] { refreshed, typeof(CancellationToken) }).Invoke(refresher, new[] { Activator.CreateInstance(refreshed, payloads, MessageType.RefreshByPayload), CancellationToken.None });
        await _acks.ProcessAsync(CancellationToken.None);

        Assert.Equal([_identity.Name], _database.Sql.Fetch<string>("SELECT Server FROM theBuilderCacheTagsAck WHERE EventId = @0", recorded.Id));
    }
}
