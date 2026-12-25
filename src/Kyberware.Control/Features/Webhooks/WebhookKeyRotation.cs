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
/// and no new one is made. After it, the key that the master secret gives signs until a new key has been
/// published for a day.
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

        if (_keys.ConfigurationSigns(now))
        {
            if (current is null)
            {
                return new KeyRotationResult(false, "a key from the configuration signs.");
            }

            await _store.RetireAsync(current.Kid, now + overlap, cancellationToken);
            return new KeyRotationResult(false, "a key from the configuration signs; the stored key " + current.Kid + " ends.");
        }

        // A current key has no end. Somebody who writes one into the row, for example after a leak, ends the key.
        if (current is { NotAfter: null } && (current.PrivateKey.Length > 0 || _keys.IsDerived(current)))
        {
            DateTimeOffset due = (current.NotBefore ?? now) + TimeSpan.FromDays(_options.KeyRotationDays);

            if (due > now + PublishedBeforeUse)
            {
                return new KeyRotationResult(false, string.Create(
                    CultureInfo.InvariantCulture,
                    $"the key {current.Kid} signs until {due:O}."));
            }
        }
        else
        {
            if (current is { NotAfter: null })
            {
                LogUnreadable(_logger, current.Kid);
            }

            // No stored key can sign, so the derived key does. Its row says so, and ends with the next key.
            await _store.SaveAsync(_keys.DerivedKeyFrom(now), now + overlap, cancellationToken);

            if (!stored.Any(_keys.IsDerived))
            {
                return new KeyRotationResult(false, "the derived key signs and its period starts.");
            }

            // It had its period before. Now it signs only until a new key has been published for a day.
        }

        DateTimeOffset start = now + PublishedBeforeUse;
        SigningKeyMaterial next = WebhookSigningKeys.NewKey(start);

        await _store.SaveAsync(next, start + overlap, cancellationToken);
        LogStored(_logger, next.Kid, start, start + overlap);

        return new KeyRotationResult(true, string.Create(
            CultureInfo.InvariantCulture,
            $"the key {next.Kid} is published and signs from {start:O}."));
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
}
