using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TheBuilder.CacheTags.Configuration;
using TheBuilder.CacheTags.Storage;

namespace TheBuilder.CacheTags.Delivery;

/// <summary>
///     Sends the purges that are due. A loop of its own, so a target that is slow to answer does not
///     hold up the acknowledgements and evictions in <see cref="DeliveryWorker" />, which other servers
///     wait for. A lease makes sure one server sends each purge.
/// </summary>
internal sealed class PurgeWorker(
    PackageDatabase database,
    PurgeSender sender,
    DeliverySignal signal,
    IOptionsMonitor<CacheTagsOptions> options,
    ILogger<PurgeWorker> logger) : PackageLoop(database, options, logger)
{
    protected override async Task<bool> RunOnceAsync(CancellationToken cancellationToken)
        => await sender.SendAsync(cancellationToken) > 0;

    protected override Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) => signal.WaitForPurgesAsync(timeout, cancellationToken);
}
