using TheBuilder.CacheTags.Keys;

namespace TheBuilder.CacheTags.Ledger;

/// <summary>What happened, on the server where it happened. The ledger stores the number, so new kinds go last.</summary>
internal enum ChangeKind
{
    Published,
    Unpublished,
    Moved,
    Trashed,
    Deleted,
    Sorted,
    MediaSaved,
    MediaMoved,
    MediaTrashed,
    MediaDeleted,
    TypesChanged,
    Everything,

    /// <summary>Keys a site or a person named (<c>ICacheTagsChanges</c>): custom output, or a manual purge.</summary>
    Custom,

    // Library elements, from Umbraco 18.
    ElementPublished,
    ElementUnpublished,
    ElementTrashed,
    ElementDeleted,
}

/// <summary>Where a recorded change is on its way to the frontends.</summary>
internal enum ChangeStage
{
    /// <summary>Waiting for every server to apply it (the ack barrier).</summary>
    Pending,

    /// <summary>Its purge is queued; its listing purge waits for every server's Delivery API index.</summary>
    Indexing,

    /// <summary>Every purge for it is queued.</summary>
    Released,
}

/// <summary>
///     One change to published output, recorded by the server that made it. Draft-only saves never
///     become a change.
/// </summary>
/// <param name="Id">The event id, also sent with the purge so a frontend can ignore a repeat.</param>
/// <param name="CreatedUtc">When it happened.</param>
/// <param name="Kind">What happened.</param>
/// <param name="Items">The documents, media or library elements affected.</param>
/// <param name="TypeAliases">For <see cref="ChangeKind.TypesChanged" />: the content and media types whose output changed.</param>
/// <param name="Cultures">The cultures that changed, or <c>null</c> for all.</param>
/// <param name="Reason">Why, for the log and the backoffice's Changes view (for example "language da-DK saved").</param>
/// <param name="Keys">For <see cref="ChangeKind.Custom" />: the keys to purge.</param>
/// <param name="WaitFor">
///     For <see cref="ChangeKind.Custom" />: the signal every server reports once it has applied the
///     change (<c>ICacheTagsChanges.Applied</c>), or <c>null</c> to purge at once.
/// </param>
/// <param name="RenamedAliases">
///     For <see cref="ChangeKind.TypesChanged" />: the content type aliases renamed away from. Listings
///     filtered by type come from the Delivery API index, so the change's listings are purged again
///     once no document there has one of them.
/// </param>
/// <param name="Sources">
///     For <see cref="ChangeKind.TypesChanged" /> and <see cref="ChangeKind.Everything" />: the cache
///     refreshes Umbraco sends for it (<c>language:5</c>, see <c>AckSignal.Source</c>), which are the
///     only ones that acknowledge it.
/// </param>
/// <param name="MaxWait">
///     For <see cref="ChangeKind.Custom" /> with <paramref name="WaitFor" />: how long it waits for every
///     server's signal before it is released anyway, or <c>null</c> for the ack timeout.
/// </param>
internal sealed record Change(
    Guid Id,
    DateTime CreatedUtc,
    ChangeKind Kind,
    IReadOnlyList<ChangedItem> Items,
    IReadOnlyList<string> TypeAliases,
    IReadOnlyList<string>? Cultures,
    string? Reason = null,
    IReadOnlyList<string>? Keys = null,
    string? WaitFor = null,
    IReadOnlyList<string>? RenamedAliases = null,
    IReadOnlyList<string>? Sources = null,
    TimeSpan? MaxWait = null);

/// <param name="Key">The document or media key.</param>
/// <param name="TypeAlias">Its content or media type alias.</param>
/// <param name="ParentKey">Its parent's key; <see cref="Guid.Empty" /> at the root.</param>
/// <param name="OldParentKey">For moves: the parent it left.</param>
/// <param name="RouteChanged">
///     Its route changed in a way its descendants' routes follow: a new URL segment, a move, an
///     unpublish.
/// </param>
/// <param name="Ancestors">Its ancestors' keys, root first: a refresh of an ancestor's branch also refreshes it.</param>
/// <param name="Roots">
///     For a document: the site roots it is under, and was under before a move (the top-level document
///     of its tree, itself at the top; none in the recycle bin). Its type and catch-all keys are planned
///     within each, and targets limited to other roots are not sent its change. <c>null</c> for media,
///     and for a change recorded before roots were.
/// </param>
internal sealed record ChangedItem(Guid Key, string TypeAlias, Guid ParentKey, Guid? OldParentKey = null, bool RouteChanged = false, IReadOnlyList<Guid>? Ancestors = null, IReadOnlyList<Guid>? Roots = null);

/// <summary>The keys a change purges. Every response carries the keys of what it shows, so these reach it.</summary>
/// <param name="Keys">Item keys (<c>content-</c>, <c>media-</c>, <c>element-</c>), selector keys (<c>type-</c>, <c>children-</c>, <c>search-</c>) and a site's own <c>x-</c> keys.</param>
/// <param name="Everything">Purge every response (<c>umbraco</c>), because the change is too wide to list.</param>
/// <param name="Roots">
///     The site roots the changed documents are under, or were before a move. A target limited to other
///     roots (<c>CacheTagsTargetOptions.Roots</c>) is not sent the change. <c>null</c> when the change
///     may concern any site: media, a site's own keys, type and site-wide changes, everything.
/// </param>
internal sealed record PurgePlan(IReadOnlyCollection<string> Keys, bool Everything, IReadOnlyCollection<Guid>? Roots = null)
{
    /// <summary>Whether a target limited to <paramref name="targetRoots" /> (none: every root) is sent this change.</summary>
    public bool Reaches(IReadOnlyCollection<Guid> targetRoots)
        => targetRoots.Count == 0 || Everything || Roots is null || Roots.Any(targetRoots.Contains);

    /// <summary>The keys sent to a target once every server has the change: <c>umbraco</c>, or the planned keys.</summary>
    public IReadOnlyList<string> Purged(string prefix)
        => Everything ? [CacheKeys.WithPrefix(prefix, CacheKeys.All)] : Prefixed(Keys, prefix);

    /// <summary>The keys sent again once every server's index has the change: the listing selectors.</summary>
    public IReadOnlyList<string> Listings(string prefix) => Prefixed(Selectors, prefix);

    /// <summary>The listing selectors among the planned keys.</summary>
    public IEnumerable<string> Selectors => Keys.Where(CacheKeys.IsSelector);

    private static List<string> Prefixed(IEnumerable<string> keys, string prefix)
        => keys.Distinct(StringComparer.Ordinal).Select(key => CacheKeys.WithPrefix(prefix, key)).ToList();
}
