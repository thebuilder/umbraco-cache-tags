namespace TheBuilder.CacheTags.Delivery;

/// <summary>
///     Wakes the delivery worker when there is work (a change was recorded, or a cache refresh
///     observed), and the purge worker when purges may have been queued.
/// </summary>
internal sealed class DeliverySignal
{
    private readonly SemaphoreSlim _delivery = new(0, 1);
    private readonly SemaphoreSlim _purges = new(0, 1);

    public void Wake() => Release(_delivery);

    public void WakePurges() => Release(_purges);

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) => _delivery.WaitAsync(timeout, cancellationToken);

    public Task<bool> WaitForPurgesAsync(TimeSpan timeout, CancellationToken cancellationToken) => _purges.WaitAsync(timeout, cancellationToken);

    private static void Release(SemaphoreSlim signal)
    {
        try
        {
            signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already woken.
        }
    }
}
