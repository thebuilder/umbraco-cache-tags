using TheBuilder.CacheTags.Delivery;
using TheBuilder.CacheTags.Ledger;
using Umbraco.Cms.Core.Events;
using Umbraco.Cms.Core.Models;

namespace TheBuilder.CacheTags.Composition;

/// <summary>
///     Registers the handlers for library elements, which Umbraco has from 18 on. One .NET 10 build serves
///     17 and 18, so their types are looked up by name. On 17 there is nothing to register.
/// </summary>
internal static class LibraryElements
{
    public static void Register(IServiceCollection services)
    {
        if (Find("Models.IElement") is not { } element
            || Find("Notifications.ElementTreeChangeNotification") is not { } changed
            || Find("Notifications.ElementCacheRefresherNotification") is not { } refreshed)
        {
            return;
        }

        services.AddTransient(
            typeof(INotificationHandler<>).MakeGenericType(changed),
            typeof(LibraryElementChangeHandler<,>).MakeGenericType(element, changed));
        services.AddTransient(
            typeof(INotificationAsyncHandler<>).MakeGenericType(refreshed),
            typeof(LibraryElementRefreshHandler<>).MakeGenericType(refreshed));
    }

    private static Type? Find(string name) => typeof(IContent).Assembly.GetType("Umbraco.Cms.Core." + name);
}
