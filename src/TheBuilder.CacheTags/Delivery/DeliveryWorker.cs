using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TheBuilder.CacheTags.Configuration;
using TheBuilder.CacheTags.Ledger;
using TheBuilder.CacheTags.Storage;

namespace TheBuilder.CacheTags.Delivery;

/// <summary>
///     The loop every server runs: record the changes that failed to record before, acknowledge the
///     refreshes it applied, release the changes every server has applied, record which its Delivery
///     API index has and release their listings once every server's has, and look the key sets of
///     released changes up once more. A change moves on a stage on one server only (a conditional
///     update). <see cref="PurgeWorker" /> sends the purges this queues.
/// </summary>
internal sealed class DeliveryWorker(
    PackageDatabase database,
    ChangeRecorder recorder,
    AckProcessor acks,
    IndexStage indexing,
    Releaser releaser,
    DeliverySignal signal,
    IOptionsMonitor<CacheTagsOptions> options,
    ILogger<DeliveryWorker> logger) : PackageLoop(database, options, logger)
{
    protected override async Task<bool> RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            recorder.RecordUnrecorded();
            await acks.ProcessAsync(cancellationToken);
            var waiting = await releaser.ReleaseAsync(cancellationToken);
            var indexingWaiting = await indexing.ProcessAsync(cancellationToken);
            var rechecked = releaser.RecheckSets();
            return recorder.HasUnrecorded || acks.HasQueued || waiting > 0 || indexingWaiting > 0 || rechecked > 0;
        }
        finally
        {
            // Any stage may have queued purges, also when a later one failed.
            signal.WakePurges();
        }
    }

    protected override Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) => signal.WaitAsync(timeout, cancellationToken);
}
