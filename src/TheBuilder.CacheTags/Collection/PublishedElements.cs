using Umbraco.Cms.Core.Models.PublishedContent;

namespace TheBuilder.CacheTags.Collection;

/// <summary>The published library elements, which Umbraco has from 18 on.</summary>
internal interface IPublishedElements
{
    /// <summary>The published element, or <c>null</c> when there is none, or no library on this Umbraco version.</summary>
    IPublishedElement? Get(Guid key);
}

/// <summary>
///     Reads them from Umbraco's <c>IPublishedElementCache</c>, by name: the .NET 10 build compiles
///     against Umbraco 17, which does not have it.
/// </summary>
internal sealed class PublishedElements(IServiceProvider services) : IPublishedElements
{
    private static readonly Type? CacheType = typeof(IPublishedElement).Assembly.GetType("Umbraco.Cms.Core.PublishedCache.IPublishedElementCache");

    private readonly Func<bool, Guid, IPublishedElement?>? _getById = CacheType is not null && services.GetService(CacheType) is { } cache
        ? CacheType.GetMethod("GetById", [typeof(bool), typeof(Guid)])?.CreateDelegate<Func<bool, Guid, IPublishedElement?>>(cache)
        : null;

    public IPublishedElement? Get(Guid key) => _getById?.Invoke(false, key);
}
