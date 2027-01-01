using System.Reflection;
using Umbraco.Cms.Core.Models;
using Umbraco.Cms.Core.Models.PublishedContent;
using Umbraco.Cms.Core.Services;

namespace TheBuilder.CacheTags;

/// <summary>
///     Members Umbraco 18 moved to a base interface (<c>IContent.Published</c> to
///     <c>IPublishableContentBase</c>, for one). The same source compiles against both, but a build names
///     the interface it was compiled against, and the .NET 10 build is compiled against Umbraco 17 and runs
///     on 18 too, where calling them directly throws a <see cref="MissingMethodException" />. So they are
///     looked up on whichever interface has them.
/// </summary>
/// <remarks>
///     The unit tests cannot catch a direct call: CI compiles the package against the Umbraco version it
///     tests. The end to end run on Umbraco 18 does, as it runs the build that ships.
/// </remarks>
internal static class MovedMembers
{
    private static readonly Func<IContent, bool> Published = Getter<IContent, bool>("Published");
    private static readonly Func<IContent, int> PublishedVersionId = Getter<IContent, int>("PublishedVersionId");
    private static readonly Func<IContent, IEnumerable<string>> PublishedCultures = Getter<IContent, IEnumerable<string>>("PublishedCultures");
    private static readonly Func<IPublishedContent, PublishedItemType> ItemType = Getter<IPublishedContent, PublishedItemType>("ItemType");
    private static readonly Func<IContentService, Guid, IContent?> GetById = Declared<IContentService, MethodInfo>(type => type.GetMethod("GetById", [typeof(Guid)]), "GetById")
        .CreateDelegate<Func<IContentService, Guid, IContent?>>();

    public static bool IsPublished(this IContent content) => Published(content);

    public static int GetPublishedVersionId(this IContent content) => PublishedVersionId(content);

    public static IEnumerable<string> GetPublishedCultures(this IContent content) => PublishedCultures(content);

    public static PublishedItemType GetItemType(this IPublishedContent content) => ItemType(content);

    public static IContent? GetByKey(this IContentService contentService, Guid key) => GetById(contentService, key);

    private static Func<TOwner, TValue> Getter<TOwner, TValue>(string property)
        => Declared<TOwner, MethodInfo>(type => type.GetProperty(property)?.GetMethod, property).CreateDelegate<Func<TOwner, TValue>>();

    private static TMember Declared<TOwner, TMember>(Func<Type, TMember?> find, string name)
        where TMember : class
        => typeof(TOwner).GetInterfaces().Prepend(typeof(TOwner)).Select(find).FirstOrDefault(member => member is not null)
            ?? throw new MissingMethodException(typeof(TOwner).FullName, name);
}
