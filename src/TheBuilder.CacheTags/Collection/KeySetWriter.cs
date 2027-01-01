using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using TheBuilder.CacheTags.Keys;
using TheBuilder.CacheTags.Storage;

namespace TheBuilder.CacheTags.Collection;

/// <summary>
///     Stores the set of items a response shows when they are too many for its header, so the
///     response can carry one <c>set-</c> key for them. Only a stored set may be carried: a change
///     finds the sets to purge in the database. Anything that keeps the set from being stored in time
///     (the database is slow or failing, the package is not installed yet, too many new sets this
///     minute) leaves the response to carry its items' types, as it would without sets.
/// </summary>
internal sealed class KeySetWriter(KeySetStore store, PackageDatabase database, TimeProvider time, ILogger<KeySetWriter> logger)
{
    /// <summary>How long a response waits for its set to be stored before it carries its items' types instead.</summary>
    public static readonly TimeSpan WriteBudget = TimeSpan.FromMilliseconds(200);

    /// <summary>The most sets a server stores a minute, so a flood of distinct requests cannot fill the table.</summary>
    public const int MaxNewSetsPerMinute = 100;

    /// <summary>
    ///     How long a server trusts a set it stored without storing it again. Storing it again marks it
    ///     seen, which keeps it from being pruned, so this is how often a server refreshes that.
    /// </summary>
    public static readonly TimeSpan RememberFor = TimeSpan.FromDays(1);

    // The most sets remembered; past it the memory starts over, which only costs a write each.
    private const int MaxRemembered = 10_000;

    private readonly ConcurrentDictionary<string, DateTime> _stored = new(StringComparer.Ordinal);
    private readonly Lock _window = new();
    private DateTime _windowStartUtc = DateTime.MinValue;
    private int _newSetsInWindow;
    private readonly OncePerMinute _capped = new();
    private readonly OncePerMinute _failed = new();
    private readonly OncePerMinute _late = new();

    /// <summary>
    ///     The <c>set-</c> key of these items once their set is stored, or <c>null</c> when it could not
    ///     be in time, and the response must carry their types.
    /// </summary>
    public async Task<string?> TryStoreAsync(IReadOnlyList<string> items)
    {
        var hash = KeySetStore.HashOf(items);
        var key = CacheKeys.SetPrefix + hash;
        DateTime now = time.GetUtcNow().UtcDateTime;
        if (_stored.TryGetValue(key, out DateTime storedUtc) && now - storedUtc < RememberFor)
        {
            return key;
        }

        if (database.IsInstalled() is false)
        {
            return null;
        }

        Task<bool> write;

        // Not in the request's ambient scope, if it has one: the write commits on its own, and keeps
        // running when the request stops waiting for it.
        using (ExecutionContext.SuppressFlow())
        {
            // Only a new set counts against the cap: marking a stored one seen, as every server does
            // after a restart, adds no rows.
            write = Task.Run(() => store.Add(hash, items, time, () => TakeNewSet(time.GetUtcNow().UtcDateTime)));
        }

        bool stored;
        try
        {
            stored = await write.WaitAsync(WriteBudget, time);
        }
        catch (TimeoutException)
        {
            // The write may still finish: a later response showing the same items finds it stored.
            if (_late.Count(now) is { } late)
            {
                logger.LogWarning(
                    "Cache tags: {Count} responses since {SinceUtc:u} carried their items' types because their key set was not stored within {Budget}. A purge of any item of that type then reaches them.",
                    late.Count,
                    late.SinceUtc,
                    WriteBudget);
            }
            _ = write.ContinueWith(
                finished => Remember(key, finished.IsCompletedSuccessfully && finished.Result, now),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return null;
        }
        catch (Exception exception)
        {
            if (_failed.Count(now) is not null)
            {
                logger.LogWarning(exception, "Cache tags: a key set could not be stored; until it can, responses showing too many items to list carry their items' types.");
            }

            return null;
        }

        Remember(key, stored, now);
        return stored ? key : null;
    }

    private void Remember(string key, bool stored, DateTime storedUtc)
    {
        if (stored is false)
        {
            return;
        }

        if (_stored.Count >= MaxRemembered)
        {
            _stored.Clear();
        }

        _stored[key] = storedUtc;
    }

    // Counts a new set against this minute's cap. Returns whether it may be stored.
    private bool TakeNewSet(DateTime now)
    {
        lock (_window)
        {
            if (now - _windowStartUtc >= TimeSpan.FromMinutes(1))
            {
                _windowStartUtc = now;
                _newSetsInWindow = 0;
            }

            if (_newSetsInWindow >= MaxNewSetsPerMinute)
            {
                if (_capped.Count(now) is not null)
                {
                    logger.LogWarning(
                        "Cache tags stored {Max} key sets on this server in the last minute; until the minute is up, responses showing too many items to list carry their items' types.",
                        MaxNewSetsPerMinute);
                }

                return false;
            }

            _newSetsInWindow++;
            return true;
        }
    }

    // Counts something that can happen on every response, so the log gets one line a minute of it.
    private sealed class OncePerMinute
    {
        private readonly Lock _lock = new();
        private int _count;
        private DateTime? _loggedUtc;

        /// <summary>Counts one more. At most once a minute, returns how many there were since the last time it did, which is when to log.</summary>
        public (int Count, DateTime SinceUtc)? Count(DateTime now)
        {
            lock (_lock)
            {
                _count++;
                if (now - _loggedUtc < TimeSpan.FromMinutes(1))
                {
                    return null;
                }

                (int, DateTime) counted = (_count, _loggedUtc ?? now);
                _count = 0;
                _loggedUtc = now;
                return counted;
            }
        }
    }
}
