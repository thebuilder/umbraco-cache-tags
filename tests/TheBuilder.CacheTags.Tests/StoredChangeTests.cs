using TheBuilder.CacheTags.Ledger;

namespace TheBuilder.CacheTags.Tests;

/// <summary>Changes an earlier release wrote to the ledger, read after an upgrade.</summary>
public sealed class StoredChangeTests : IDisposable
{
    private readonly TestDatabase _database = new();

    public void Dispose() => _database.Dispose();

    // The numbers 0.2.0 stored.
    [Theory]
    [InlineData(0, "Published")]
    [InlineData(1, "Unpublished")]
    [InlineData(2, "Moved")]
    [InlineData(3, "Trashed")]
    [InlineData(4, "Deleted")]
    [InlineData(5, "Sorted")]
    [InlineData(6, "MediaSaved")]
    [InlineData(7, "MediaMoved")]
    [InlineData(8, "MediaTrashed")]
    [InlineData(9, "MediaDeleted")]
    [InlineData(10, "TypesChanged")]
    [InlineData(11, "Everything")]
    [InlineData(12, "Custom")]
    public void A_change_stored_by_an_earlier_release_keeps_its_kind(int stored, string kind)
    {
        var json = $$"""{"id":"20000000-0000-0000-0000-000000000001","createdUtc":"2026-12-01T12:00:00Z","kind":{{stored}},"items":[],"typeAliases":[]}""";
        _database.Package.Write(db => db.Execute(
            "INSERT INTO theBuilderCacheTagsEvent (Id, CreatedUtc, Kind, Server, Change, Plan, Status) VALUES (@0, @1, @2, @3, @4, @5, @6)",
            new Guid("20000000-0000-0000-0000-000000000001"),
            new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc),
            kind,
            "web-1",
            json,
            """{"keys":[],"everything":false}""",
            "Released"));

        LedgerEntry entry = Assert.Single(new LedgerStore(_database.Package).Latest(10));

        Assert.Equal(kind, entry.Change.Kind.ToString());
    }
}
