using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.Services.Changes;

namespace TheBuilder.CacheTags.Ledger;

/// <summary>
///     Turns edits to library elements (Umbraco 18 and later) into <see cref="Change" />s on the server
///     that makes them. Generic because the .NET 10 build compiles against Umbraco 17, which has neither
///     the element model nor its notification: <c>LibraryElements</c> closes it over both where they exist.
/// </summary>
/// <remarks>
///     One notification covers them all. Umbraco raises the tree change for every operation, and it is the
///     only one raised for each element of a folder that is trashed. It also says what happened: a draft
///     save, a copy and a move between folders carry no cultures, and change nothing that is published.
/// </remarks>
internal sealed class LibraryElementChangeHandler<TElement, TNotification>(ChangeRecorder recorder, TimeProvider time, ILogger<SourceChangeHandlers> logger)
    : INotificationHandler<TNotification>
    where TElement : class, IContentBase
    where TNotification : TreeChangeNotification<TElement>
{
    public void Handle(TNotification notification)
    {
        // Never throws, for the reason SourceChangeHandlers gives.
        try
        {
            DateTime at = time.GetUtcNow().UtcDateTime;
            foreach (var group in notification.Changes.Select(change => (Kind: KindOf(change), change.Item)).Where(change => change.Kind is not null).GroupBy(change => change.Kind!.Value))
            {
                var items = group.Select(change => new ChangedItem(change.Item.Key, change.Item.ContentType.Alias, Guid.Empty)).ToList();
                recorder.Record(new Change(Guid.CreateVersion7(), at, group.Key, items, [], null));
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Cache tags could not record a change to a library element; its purge is not planned.");
        }
    }

    // One deleted from the recycle bin was purged when it was trashed.
    private static ChangeKind? KindOf(TreeChange<TElement> change)
        => change.ChangeTypes.HasFlag(TreeChangeTypes.Remove) ? (change.Item.Trashed ? null : ChangeKind.ElementDeleted)
            : change.Item.Trashed ? ChangeKind.ElementTrashed
            // Unpublishing one culture of several is a publish of the rest.
            : change.PublishedCultures?.Any() is true ? ChangeKind.ElementPublished
            : change.UnpublishedCultures?.Any() is true ? ChangeKind.ElementUnpublished
            : null;
}
