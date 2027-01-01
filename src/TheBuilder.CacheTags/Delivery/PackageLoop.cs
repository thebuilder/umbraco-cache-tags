using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TheBuilder.CacheTags.Configuration;
using TheBuilder.CacheTags.Storage;

namespace TheBuilder.CacheTags.Delivery;

/// <summary>
///     A loop every server runs for the life of the site while the package is on and installed: a pass,
///     then a wait that is short while there is more to do. An error is logged and the next pass tries
///     again.
/// </summary>
internal abstract class PackageLoop(PackageDatabase database, IOptionsMonitor<CacheTagsOptions> options, ILogger logger) : BackgroundService
{
    /// <summary>How often an idle server looks for work it was not woken for (another server's purges, say).</summary>
    private static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(10);

    // How often a server looks again while it has changes to release or purges to send.
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    /// <summary>One pass. Returns whether there is more work to do soon.</summary>
    protected abstract Task<bool> RunOnceAsync(CancellationToken cancellationToken);

    /// <summary>Waits until there is work, or the time is up.</summary>
    protected abstract Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (stoppingToken.IsCancellationRequested is false)
        {
            TimeSpan wait = IdleInterval;
            try
            {
                if (options.CurrentValue.Enabled && database.IsInstalled() && await TryRunOnceAsync(stoppingToken))
                {
                    wait = PollInterval;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException || stoppingToken.IsCancellationRequested is false)
            {
                // A throw here would stop the host. Settings that fail validation, say, are logged and read again.
                logger.LogError(exception, "Cache tags delivery could not run; it is tried again shortly.");
            }

            await WaitAsync(wait, stoppingToken);
        }
    }

    private async Task<bool> TryRunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await RunOnceAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Cache tags delivery pass failed; it is tried again shortly.");
            return true;
        }
    }
}
