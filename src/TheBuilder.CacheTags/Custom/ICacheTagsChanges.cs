using TheBuilder.CacheTags.Delivery;
using TheBuilder.CacheTags.Keys;
using TheBuilder.CacheTags.Ledger;

namespace TheBuilder.CacheTags;

/// <summary>
///     Records changes to output the package does not see change on its own: responses of a site's own
///     API (tagged with <see cref="CacheTaggedAttribute" />), or anything a person purges by hand. A
///     change goes the way the package's own changes go: into the ledger, past the ack barrier when it
///     waits for one, and out to every purge target.
/// </summary>
public interface ICacheTagsChanges
{
    /// <summary>
    ///     Records a change that purges <paramref name="keys" />: custom keys (<c>x-</c> and lowercase
    ///     letters, digits and hyphens), <c>content-</c>, <c>media-</c> or <c>element-</c> keys of items, <c>set-</c> keys
    ///     of stored sets as responses carry them, or <c>umbraco</c> for everything.
    /// </summary>
    /// <param name="keys">The keys to purge.</param>
    /// <param name="waitFor">
    ///     A signal every server reports with <see cref="Applied" /> once it serves the change, such
    ///     as from the handler of the cache refresher that updates the data on each server. The purge
    ///     waits for every server's report (or the ack timeout). <c>null</c> purges at once, for output
    ///     read straight from the database.
    /// </param>
    /// <param name="reason">Why, for the log and the backoffice's Changes view.</param>
    /// <returns>The change's id.</returns>
    /// <exception cref="ArgumentException">A key or the signal is not one a site may name.</exception>
    Guid Record(IEnumerable<string> keys, string? waitFor = null, string? reason = null);

    /// <summary>
    ///     Records a change that purges <paramref name="keys" /> once every server has reported
    ///     <paramref name="waitFor" />, waiting up to <paramref name="maxWait" /> instead of the ack
    ///     timeout. For data that takes a while to reach every server, such as an external search index
    ///     that is written after the content is published.
    /// </summary>
    /// <param name="keys">The keys to purge, as for <see cref="Record" />.</param>
    /// <param name="waitFor">The signal every server reports with <see cref="Applied" />.</param>
    /// <param name="maxWait">
    ///     How long to wait for every server's report before the purge is sent anyway: at least the
    ///     60 second ack timeout, and at most <see cref="MaxWaitLimit" />. Only reports made after the
    ///     change count for it.
    /// </param>
    /// <param name="reason">Why, for the log and the backoffice's Changes view.</param>
    /// <returns>The change's id.</returns>
    /// <exception cref="ArgumentException">A key or the signal is not one a site may name.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxWait" /> is shorter than 60 seconds or longer than <see cref="MaxWaitLimit" />.</exception>
    Guid RecordAndWait(IEnumerable<string> keys, string waitFor, TimeSpan maxWait, string? reason = null)
        // A body, so a class that implements this interface against an earlier version still loads.
        => throw new NotSupportedException($"{GetType().Name} does not implement {nameof(RecordAndWait)}.");

    /// <summary>The longest a change may wait for its signal: 15 minutes.</summary>
    public static readonly TimeSpan MaxWaitLimit = TimeSpan.FromMinutes(15);

    /// <summary>
    ///     Reports that this server serves the changes recorded with <paramref name="signal" />. Call it
    ///     on every server, from where the data is refreshed there.
    /// </summary>
    /// <exception cref="ArgumentException">The signal is not lowercase letters, digits, dots and hyphens.</exception>
    void Applied(string signal);
}

internal sealed class CacheTagsChanges(ChangeRecorder recorder, AckProcessor acks, TimeProvider time) : ICacheTagsChanges
{
    private const int MaxSignalLength = 100;

    public Guid Record(IEnumerable<string> keys, string? waitFor = null, string? reason = null)
        => RecordChange(keys, waitFor, null, reason);

    public Guid RecordAndWait(IEnumerable<string> keys, string waitFor, TimeSpan maxWait, string? reason = null)
    {
        ArgumentNullException.ThrowIfNull(waitFor);
        if (maxWait < Releaser.AckTimeout || maxWait > ICacheTagsChanges.MaxWaitLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(maxWait), maxWait, $"A change waits at least {Releaser.AckTimeout.TotalSeconds} seconds and at most {ICacheTagsChanges.MaxWaitLimit.TotalMinutes} minutes for its signal.");
        }

        return RecordChange(keys, waitFor, maxWait, reason);
    }

    private Guid RecordChange(IEnumerable<string> keys, string? waitFor, TimeSpan? maxWait, string? reason)
    {
        var named = keys.ToList();
        if (named.Count == 0)
        {
            throw new ArgumentException("A change needs at least one key.", nameof(keys));
        }

        if (named.FirstOrDefault(key => CacheKeys.IsPurgeable(key) is false) is { } invalid)
        {
            throw new ArgumentException(
                $"\"{invalid}\" is not a key that can be purged: use x- and lowercase letters, digits and hyphens (at most {CacheKeys.MaxCustomKeyLength} characters), an item's content-, media- or element- key, a set- key from a response, or umbraco.",
                nameof(keys));
        }

        if (waitFor is not null)
        {
            ValidateSignal(waitFor, nameof(waitFor));
        }

        var change = new Change(
            Guid.CreateVersion7(),
            time.GetUtcNow().UtcDateTime,
            ChangeKind.Custom,
            [],
            [],
            null,
            reason,
            named,
            waitFor,
            MaxWait: maxWait);
        recorder.Record(change);
        return change.Id;
    }

    public void Applied(string signal)
    {
        ValidateSignal(signal, nameof(signal));
        acks.Observe([new ObservedRefresh(AckSignal.CustomPrefix + signal, null)]);
    }

    /// <summary>Whether a signal name is lowercase letters, digits, dots and hyphens, and not too long.</summary>
    public static bool IsSignal(string signal)
        => signal.Length is > 0 and <= MaxSignalLength && signal.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '.');

    private static void ValidateSignal(string signal, string parameter)
    {
        if (IsSignal(signal) is false)
        {
            throw new ArgumentException($"\"{signal}\" is not a signal: use lowercase letters, digits, dots and hyphens (at most {MaxSignalLength} characters).", parameter);
        }
    }
}
