using NPoco;
using TheBuilder.CacheTags.Storage;

namespace TheBuilder.CacheTags.Delivery;

/// <summary>
///     How servers tell each other they are running and have applied a change: heartbeats and acks in
///     the Umbraco database, so every server needs write access to the package's tables. Called from
///     several threads at once.
/// </summary>
internal sealed class DatabaseAckTransport(PackageDatabase database)
{
    /// <summary>Records that <paramref name="server" /> is running, and since when.</summary>
    public Task HeartbeatAsync(string server, DateTime firstSeenUtc, DateTime nowUtc, CancellationToken cancellationToken = default)
        => Done(() => database.Write(db => AckSql.Heartbeat(db, server, firstSeenUtc, nowUtc)));

    /// <summary>Removes a server that is shutting down, so no change waits for it.</summary>
    public Task LeaveAsync(string server, CancellationToken cancellationToken = default)
        => Done(() => database.Write(db => db.Execute($"DELETE FROM {Constants.Tables.Servers} WHERE Server = @0", server)));

    /// <summary>Every server that has sent a heartbeat and not left.</summary>
    public Task<IReadOnlyCollection<ServerPresence>> GetServersAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(database.Read(AckSql.Servers));

    /// <summary>Records that <paramref name="server" /> has applied the given changes.</summary>
    public Task AckAsync(string server, IReadOnlyCollection<Guid> changeIds, DateTime ackedUtc, CancellationToken cancellationToken = default)
        => Done(() => database.Write(db => AckSql.Ack(db, server, changeIds, ackedUtc)));

    /// <summary>The acknowledgements of each of the given changes, with whether each server has indexed it.</summary>
    public Task<IReadOnlyDictionary<Guid, IReadOnlyList<ServerAck>>> GetAcksAsync(IReadOnlyCollection<Guid> changeIds, CancellationToken cancellationToken = default)
        => Task.FromResult(database.Read(db => AckSql.Acks(db, changeIds)));

    /// <summary>
    ///     Records that <paramref name="server" />'s Delivery API index has the given changes, which it
    ///     has acknowledged. A change's listings are purged once every server that acknowledged it has.
    /// </summary>
    public Task IndexedAsync(string server, IReadOnlyCollection<Guid> changeIds, DateTime indexedUtc, CancellationToken cancellationToken = default)
        => Done(() => database.Write(db => AckSql.Indexed(db, server, changeIds, indexedUtc)));

    /// <summary>Removes servers not seen since <paramref name="cutoffUtc" />, and acks recorded before it.</summary>
    public Task PruneAsync(DateTime cutoffUtc, CancellationToken cancellationToken = default)
        => Done(() => database.Write(db => AckSql.Prune(db, cutoffUtc)));

    private static Task Done(Action write)
    {
        write();
        return Task.CompletedTask;
    }
}

/// <summary>A server running the package, as its heartbeats report it.</summary>
/// <param name="Server">The server's identity for this process.</param>
/// <param name="FirstSeenUtc">When this process started.</param>
/// <param name="LastSeenUtc">Its latest heartbeat.</param>
internal sealed record ServerPresence(string Server, DateTime FirstSeenUtc, DateTime LastSeenUtc);

/// <summary>One server's acknowledgement of a change.</summary>
/// <param name="Server">The server.</param>
/// <param name="AckedUtc">When it applied the change.</param>
/// <param name="IndexedUtc">When its Delivery API index had the change, for a change whose listings wait for it.</param>
internal sealed record ServerAck(string Server, DateTime AckedUtc, DateTime? IndexedUtc);

/// <summary>Reading acknowledgements by change.</summary>
internal static class ServerAcks
{
    public static IReadOnlySet<string> AcknowledgedBy(this IReadOnlyDictionary<Guid, IReadOnlyList<ServerAck>> acks, Guid changeId)
        => (acks.GetValueOrDefault(changeId) ?? []).Select(ack => ack.Server).ToHashSet(StringComparer.Ordinal);

    public static IReadOnlySet<string> IndexedBy(this IReadOnlyDictionary<Guid, IReadOnlyList<ServerAck>> acks, Guid changeId)
        => (acks.GetValueOrDefault(changeId) ?? []).Where(ack => ack.IndexedUtc is not null).Select(ack => ack.Server).ToHashSet(StringComparer.Ordinal);
}

/// <summary>The ack transport's SQL, against any NPoco database.</summary>
internal static class AckSql
{
    public static void Heartbeat(IDatabase database, string server, DateTime firstSeenUtc, DateTime nowUtc)
    {
        var updated = database.Execute(
            $"UPDATE {Constants.Tables.Servers} SET LastSeenUtc = @0 WHERE Server = @1", nowUtc, server);
        if (updated == 0)
        {
            database.Insert(new ServerRow { Server = server, FirstSeenUtc = firstSeenUtc, LastSeenUtc = nowUtc });
        }
    }

    public static IReadOnlyCollection<ServerPresence> Servers(IDatabase database)
        => database.Fetch<ServerRow>($"SELECT * FROM {Constants.Tables.Servers}")
            .Select(row => new ServerPresence(row.Server, row.FirstSeenUtc, row.LastSeenUtc))
            .ToList();

    public static void Ack(IDatabase database, string server, IReadOnlyCollection<Guid> changeIds, DateTime ackedUtc)
    {
        foreach (Guid changeId in changeIds.Distinct())
        {
            var exists = database.ExecuteScalar<int>(
                $"SELECT COUNT(*) FROM {Constants.Tables.Acks} WHERE EventId = @0 AND Server = @1", changeId, server);
            if (exists == 0)
            {
                database.Insert(new AckRow { EventId = changeId, Server = server, AckedUtc = ackedUtc });
            }
        }
    }

    /// <summary>Marks a server's acks of the given changes indexed. A change it has not acknowledged is not marked.</summary>
    public static void Indexed(IDatabase database, string server, IReadOnlyCollection<Guid> changeIds, DateTime indexedUtc)
    {
        foreach (Guid[] chunk in changeIds.Distinct().Chunk(500))
        {
            database.Execute(new Sql(
                $"UPDATE {Constants.Tables.Acks} SET IndexedUtc = @indexed WHERE Server = @server AND IndexedUtc IS NULL AND EventId IN (@ids)",
                new { indexed = indexedUtc, server, ids = chunk }));
        }
    }

    public static IReadOnlyDictionary<Guid, IReadOnlyList<ServerAck>> Acks(IDatabase database, IReadOnlyCollection<Guid> changeIds)
    {
        var acks = new Dictionary<Guid, IReadOnlyList<ServerAck>>();
        foreach (Guid[] chunk in changeIds.Distinct().Chunk(500))
        {
            foreach (IGrouping<Guid, AckRow> group in database
                .Fetch<AckRow>(new Sql($"SELECT * FROM {Constants.Tables.Acks} WHERE EventId IN (@ids)", new { ids = chunk }))
                .GroupBy(row => row.EventId))
            {
                acks[group.Key] = group.Select(row => new ServerAck(row.Server, row.AckedUtc, row.IndexedUtc)).ToList();
            }
        }

        return acks;
    }

    public static void Prune(IDatabase database, DateTime cutoffUtc)
    {
        database.Execute($"DELETE FROM {Constants.Tables.Servers} WHERE LastSeenUtc < @0", cutoffUtc);
        database.Execute($"DELETE FROM {Constants.Tables.Acks} WHERE AckedUtc < @0", cutoffUtc);
    }
}
