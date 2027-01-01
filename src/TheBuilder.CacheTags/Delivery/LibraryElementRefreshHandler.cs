using Microsoft.Extensions.Logging;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Notifications;
using Umbraco.Cms.Core.Services.Changes;
using Umbraco.Cms.Core.Sync;

namespace TheBuilder.CacheTags.Delivery;

/// <summary>
///     Turns this server's library element refreshes (Umbraco 18 and later) into acknowledgements, as
///     <see cref="RefresherHandlers" /> does for content. Generic, and reads the payload by name, because
///     the .NET 10 build compiles against Umbraco 17, which has neither type.
/// </summary>
internal sealed class LibraryElementRefreshHandler<TNotification>(AckProcessor processor, ILogger<RefresherHandlers> logger) : INotificationAsyncHandler<TNotification>
    where TNotification : CacheRefresherNotification
{
    public Task HandleAsync(TNotification notification, CancellationToken cancellationToken)
    {
        try
        {
            processor.Observe(notification.MessageType == MessageType.RefreshByPayload && notification.MessageObject is object[] payloads
                ? payloads.Select(Read).ToList()
                : [new ObservedRefresh(AckSignal.Element, null)]);
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Cache tags could not acknowledge a {Refresher}; changes it completes are sent after the ack timeout.", notification.GetType().Name);
        }

        return Task.CompletedTask;
    }

    // Umbraco's ElementCacheRefresher.JsonPayload, which has the shape of the content one.
    private static ObservedRefresh Read(object payload)
    {
        dynamic refresh = payload;
        TreeChangeTypes changeTypes = refresh.ChangeTypes;
        Guid key = refresh.Key;
        string[]? published = refresh.PublishedCultures;
        string[]? unpublished = refresh.UnpublishedCultures;
        return new ObservedRefresh(
            AckSignal.Element,
            changeTypes.HasFlag(TreeChangeTypes.RefreshAll) ? null : key,
            changeTypes,
            published is { Length: > 0 },
            unpublished is { Length: > 0 });
    }
}
