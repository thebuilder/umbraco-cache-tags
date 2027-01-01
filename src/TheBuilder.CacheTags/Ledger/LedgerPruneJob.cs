using TheBuilder.CacheTags.Delivery;
using TheBuilder.CacheTags.Storage;
using Umbraco.Cms.Core.Sync;
using Umbraco.Cms.Infrastructure.BackgroundJobs;

namespace TheBuilder.CacheTags.Ledger;

/// <summary>
///     Once a day, on one server: removes released changes and sent purges older than
///     <see cref="Retention" />, and key sets no server has rendered for <see cref="KeySetRetention" />.
/// </summary>
internal sealed class LedgerPruneJob(
    DatabaseAckTransport transport,
    LedgerStore ledger,
    KeySetStore keySets,
    ChangeRecorder recorder,
    PackageDatabase database,
    TimeProvider time) : IRecurringBackgroundJob
{
    /// <summary>How long released changes and sent purges are kept for the backoffice.</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(7);

    /// <summary>
    ///     How long a key set is kept after a server last rendered a response carrying it. A response
    ///     cached for longer still carries it, so a pruned set is purged as it goes: such a response
    ///     renders again, and stores its set again.
    /// </summary>
    public static readonly TimeSpan KeySetRetention = TimeSpan.FromDays(90);

    // The most key sets pruned in one run, and so purged in one change.
    private const int KeySetsPerRun = 5000;

    public TimeSpan Period => TimeSpan.FromDays(1);

    public TimeSpan Delay => TimeSpan.FromMinutes(5);

    // Umbraco's own default. Umbraco 19 dropped the interface's default members, so every job states them.
    public TimeSpan IgnoredDelay => TimeSpan.FromMinutes(1);

    public ServerRole[] ServerRoles => [ServerRole.Single, ServerRole.SchedulingPublisher];

#if NET11_0_OR_GREATER
    public event EventHandler? PeriodChanged { add { } remove { } }

    public event EventHandler? IgnoredDelayChanged { add { } remove { } }
#else
    public event EventHandler PeriodChanged { add { } remove { } }

    public event EventHandler IgnoredDelayChanged { add { } remove { } }

    // Umbraco 17 and 18 still declare the overload without a token, and Umbraco 19 removed it.
    public Task RunJobAsync() => RunJobAsync(CancellationToken.None);
#endif

    public async Task RunJobAsync(CancellationToken cancellationToken)
    {
        if (database.IsInstalled() is false)
        {
            return;
        }

        DateTime cutoff = time.GetUtcNow().UtcDateTime - Retention;
        await transport.PruneAsync(cutoff, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        ledger.Prune(cutoff);
        PruneKeySets(time.GetUtcNow().UtcDateTime);
    }

    /// <summary>Removes the key sets unseen for <see cref="KeySetRetention" />, and purges them. Returns the change that purges them, if any.</summary>
    public Guid? PruneKeySets(DateTime nowUtc)
    {
        // A pruned set is reached by nothing but its purge, so sets are kept while no change can be
        // recorded to purge them.
        if (recorder.Recording is false)
        {
            return null;
        }

        // The purge is recorded before the sets are removed, so a failure leaves them for the next
        // run rather than removed with no purge to reach the responses that carry them.
        DateTime cutoff = nowUtc - KeySetRetention;
        IReadOnlyList<string> unseen = keySets.Unseen(cutoff, KeySetsPerRun);
        if (unseen.Count == 0)
        {
            return null;
        }

        var change = new Change(Guid.CreateVersion7(), nowUtc, ChangeKind.Custom, [], [], null, $"{unseen.Count} unused key sets pruned", unseen);
        recorder.RecordNow(change);
        keySets.Remove(unseen, cutoff);
        return change.Id;
    }
}
