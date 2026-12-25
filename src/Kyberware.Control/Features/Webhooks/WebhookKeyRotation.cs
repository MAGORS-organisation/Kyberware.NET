using Kyberware.Crypto;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kyberware.Control.Features.Webhooks;

/// <summary>What one pass of the rotation did.</summary>
/// <param name="KeyStored">Whether the pass stored a new key.</param>
/// <param name="Summary">A short description, for the log.</param>
internal sealed record KeyRotationResult(bool KeyStored, string Summary);

/// <summary>
/// Replaces the key behind the <c>v2</c> slot of a webhook signature every
/// <see cref="CryptoOptions.KeyRotationDays"/>.
/// </summary>
/// <remarks>
/// <para>
/// A pass changes the table and nothing else. Every replica reads the table (<see cref="WebhookSigningKeys"/>),
/// publishes a new key at once and signs with it when its window starts, so the replicas need no signal and
/// the worker does not have to run at the moment of the change.
/// </para>
/// <para>
/// The first pass writes a row for the key that the master secret gives. That key signs already; the row
/// starts its period, so an upgrade does not change the key.
/// </para>
/// <para>
/// A key from <c>Kyberware:Crypto:Keys</c> belongs to the operator. While one signs, the stored key ends
/// and no new one is made. When it has an end, a pass stores the key after it in time. When the operator
/// removes it without an end, the key that the master secret gives has to sign again, at least until a new key
/// has been published for a day.
/// </para>
/// </remarks>
internal sealed partial class WebhookKeyRotation
{
    /// <summary>How long a new key is published before it signs.</summary>
    /// <remarks>
    /// Longer than every copy of the key set can be old: ten minutes in a replica, five minutes in an HTTP
    /// cache, and the time that a receiver keeps it on top.
    /// </remarks>
    internal static readonly TimeSpan PublishedBeforeUse = TimeSpan.FromDays(1);

    /// <summary>How long before the end of a key of the operator the key after it is stored.</summary>
    /// <remarks>One day more than it has to be published, so that a pass that fails has many successors.</remarks>
    private static readonly TimeSpan StoredBeforeHandOver = PublishedBeforeUse + TimeSpan.FromDays(1);

    private readonly ISigningKeyStore _store;
    private readonly WebhookSigningKeys _keys;
    private readonly CryptoOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<WebhookKeyRotation> _logger;

    /// <summary>Creates the rotation.</summary>
    /// <param name="store">Durable home of the keys.</param>
    /// <param name="keys">The keys that sign without the store: the configured ones and the derived one.</param>
    /// <param name="crypto">Crypto options, read for the period and the overlap.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public WebhookKeyRotation(
        ISigningKeyStore store,
        WebhookSigningKeys keys,
        IOptions<CryptoOptions> crypto,
        TimeProvider timeProvider,
        ILogger<WebhookKeyRotation> logger)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(crypto);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _store = store;
        _keys = keys;
        _options = crypto.Value;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>Makes the one change that is due, if any.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What was done.</returns>
    public async Task<KeyRotationResult> RunAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        TimeSpan overlap = TimeSpan.FromDays(_options.KeyOverlapDays);

        IReadOnlyList<SigningKeyMaterial> stored = await _store.LoadAsync(SigningKeyPurposes.Webhook, cancellationToken);
        SigningKeyMaterial? current = stored.FirstOrDefault(static key => key.IsCurrent);

        bool operatorSigns = _keys.ConfigurationSigns(now);
        bool operatorSignsLater = _keys.ConfigurationSigns(now + StoredBeforeHandOver);

        if (operatorSigns && operatorSignsLater)
        {
            if (current is null)
            {
                return new KeyRotationResult(false, "a key from the configuration signs.");
            }

            await _store.RetireAsync(current.Kid, now + overlap, cancellationToken);
            return new KeyRotationResult(false, "a key from the configuration signs; the stored key " + current.Kid + " ends.");
        }

        DateTimeOffset start = now + PublishedBeforeUse;

        // A current key has no end. Somebody who writes one into the row, for example after a leak, ends the key.
        if (current is { NotAfter: null } && (current.PrivateKey.Length > 0 || _keys.IsDerived(current)))
        {
            DateTimeOffset due = (current.NotBefore ?? now) + TimeSpan.FromDays(_options.KeyRotationDays);

            return due > start
                ? new KeyRotationResult(false, string.Create(
                    CultureInfo.InvariantCulture,
                    $"the period of the key {current.Kid} ends at {due:O}."))
                : await StoreAsync(start, overlap, cancellationToken);
        }

        if (current is { NotAfter: null })
        {
            LogUnreadable(_logger, current.Kid);
        }

        if (operatorSigns)
        {
            return await HandOverAsync(now, overlap, cancellationToken);
        }

        // Neither a stored key nor one of the operator can sign, so the derived key does.
        if (!stored.Any(_keys.IsDerived))
        {
            await _store.SaveAsync(_keys.DerivedKeyFrom(now), now + overlap, cancellationToken);
            return new KeyRotationResult(false, "the derived key signs and its period starts.");
        }

        if (operatorSignsLater)
        {
            // The derived key ended before, perhaps by hand after a leak. A new window would publish it for days
            // after the key of the operator has started.
            return new KeyRotationResult(false, "a key from the configuration starts soon.");
        }

        // The derived key had its period before. Now it signs only until a new key has been published for a day.
        // Its row says so at once: when the pass stops before the new key is stored, the next pass does both again.
        await _store.SaveAsync(_keys.DerivedKeyFrom(now, start + overlap), now + overlap, cancellationToken);

        return await StoreAsync(start, overlap, cancellationToken);
    }

    /// <summary>Stores a new key, which is published from now on. The key before it signs until it starts.</summary>
    private async Task<KeyRotationResult> StoreAsync(
        DateTimeOffset start,
        TimeSpan overlap,
        CancellationToken cancellationToken)
    {
        SigningKeyMaterial next = WebhookSigningKeys.NewKey(start);

        await _store.SaveAsync(next, start + overlap, cancellationToken);
        LogStored(_logger, next.Kid, start, start + overlap);

        return new KeyRotationResult(true, string.Create(
            CultureInfo.InvariantCulture,
            $"the key {next.Kid} is published and signs from {start:O}."));
    }

    /// <summary>Stores the key that signs after a key of the operator.</summary>
    /// <remarks>
    /// Its window is open at once. The key of the operator signs before every stored key, so the replicas publish
    /// the new key until that one ends. When the operator removes their key earlier, the new key is ready.
    /// </remarks>
    private async Task<KeyRotationResult> HandOverAsync(
        DateTimeOffset now,
        TimeSpan overlap,
        CancellationToken cancellationToken)
    {
        SigningKeyMaterial next = WebhookSigningKeys.NewKey(now);

        await _store.SaveAsync(next, now + overlap, cancellationToken);
        LogHandOver(_logger, next.Kid);

        return new KeyRotationResult(
            true,
            "the key " + next.Kid + " is published and signs when the key from the configuration ends.");
    }

    [LoggerMessage(
        EventId = 5671,
        Level = LogLevel.Information,
        Message = "The new webhook signing key {Kid} is published and signs from {Start:O}. "
            + "The key before it stays published until {End:O}.")]
    private static partial void LogStored(ILogger logger, string kid, DateTimeOffset start, DateTimeOffset end);

    [LoggerMessage(
        EventId = 5672,
        Level = LogLevel.Warning,
        Message = "The webhook signing key {Kid} does not open with the current master secret and is not used. "
            + "This is normal once after a change of the master secret. If it repeats, the replicas have "
            + "different master secrets.")]
    private static partial void LogUnreadable(ILogger logger, string kid);

    [LoggerMessage(
        EventId = 5673,
        Level = LogLevel.Information,
        Message = "The new webhook signing key {Kid} is published and signs when the key from the configuration ends.")]
    private static partial void LogHandOver(ILogger logger, string kid);
}
