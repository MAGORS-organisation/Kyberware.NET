using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

using Kyberware.Control.Features.Jwks;
using Kyberware.Crypto;
using Kyberware.Domain.Crypto;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Npgsql;

namespace Kyberware.Control.Features.Webhooks;

/// <summary>
/// The key material behind the asymmetric slot of a webhook signature, and the source that
/// publishes it at <c>/.well-known/jwks.json</c>.
/// </summary>
/// <remarks>
/// <para>
/// Webhook keys are bound to the <see cref="SigningKeyPurposes.Webhook"/> purpose and are not the
/// token keys. That separation is deliberate, and it earns its keep in exactly one scenario: a key
/// that leaks from the signing path of an outbound HTTP client must not also be a key that mints
/// click tokens the edge will accept.
/// </para>
/// <para>
/// Three sources, and the first one that can sign does: a key from <c>Kyberware:Crypto:Keys</c>, which the
/// operator manages; a key of the <see cref="ISigningKeyStore"/>, which <see cref="WebhookKeyRotation"/>
/// fills; and a key derived from the master secret with HKDF under a label of its own. The derived key needs
/// no storage and is the same on every replica, so there is always a key to sign with.
/// </para>
/// <para>
/// Every key inside its window is published, also one that does not sign yet and one that does not sign
/// anymore. That is what makes a rotation invisible to a receiver: the new key appears before it signs, the
/// old one stays until nothing signed under it can still be in flight, and a verifier that refreshes on an
/// unrecognised <c>kid</c> never sees a gap.
/// </para>
/// </remarks>
public sealed partial class WebhookSigningKeys : IJwksContributor, IDisposable
{
    /// <summary>HKDF label of the derived webhook signing key. Part of the on-disk contract.</summary>
    private const string KeyLabel = "kyberware:webhook:ed25519:v1";

    /// <summary>HKDF label of the identifier of the derived key.</summary>
    private const string KeyIdLabel = "kyberware:webhook:kid:v1";

    /// <summary>Prefix of a webhook key identifier, so it is recognisable in a header.</summary>
    private const string KeyIdPrefix = "whk-";

    /// <summary>Bytes of entropy behind a key identifier.</summary>
    private const int KeyIdEntropyBytes = 9;

    /// <summary>How long the keys of one load are used before the store is asked again.</summary>
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(10);

    /// <summary>How long the store is left alone after it did not answer.</summary>
    internal static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(30);

    private readonly ISigningKeyStore _store;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<WebhookSigningKeys> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly SigningKeyMaterial _derived;
    private readonly SigningKeyMaterial[] _configured;
    private readonly TimeSpan _overlap;

    private KeySnapshot? _snapshot;
    private bool _disposed;

    private sealed record KeySnapshot(WebhookKeySet Keys, DateTimeOffset ReloadAt, DateTimeOffset CompleteUntil);

    /// <summary>
    /// Creates the key source, reads the configured keys and derives the bootstrap key.
    /// </summary>
    /// <param name="store">Durable home of the key material.</param>
    /// <param name="crypto">Crypto options, read for the master secret, the configured keys and the overlap.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public WebhookSigningKeys(
        ISigningKeyStore store,
        IOptions<CryptoOptions> crypto,
        TimeProvider timeProvider,
        ILogger<WebhookSigningKeys> logger)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(crypto);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _store = store;
        _timeProvider = timeProvider;
        _logger = logger;
        _derived = Derive(crypto.Value.MasterSecret);
        _configured = [.. crypto.Value.Keys
            .Where(static key => string.Equals(key.Purpose, SigningKeyPurposes.Webhook, StringComparison.Ordinal))
            .Select(SigningKeyFactory.FromOptions)];
        _overlap = TimeSpan.FromDays(crypto.Value.KeyOverlapDays);
    }

    /// <summary>
    /// The signer of the asymmetric slot, refreshing the key set when it is stale.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The current signer.</returns>
    public async ValueTask<ISigner> GetSignerAsync(CancellationToken cancellationToken) =>
        (await EnsureLoadedAsync(cancellationToken)).Signer;

    /// <inheritdoc />
    /// <remarks>
    /// Reads the store like the signer does. A replica that never signs would otherwise publish the keys it
    /// started with, and the receiver of a delivery that another replica signed would not find its key.
    /// </remarks>
    public async ValueTask<IReadOnlyList<JsonWebKey>> GetKeysAsync(
        DateTimeOffset asOf,
        CancellationToken cancellationToken)
    {
        WebhookKeySet keys = await EnsureLoadedAsync(cancellationToken);

        return [.. keys.PublicKeys.Where(key => key.NotAfter is null || key.NotAfter.Value >= asOf)];
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gate.Dispose();
    }

    /// <summary>Whether a key from the configuration signs at an instant.</summary>
    /// <param name="now">The instant.</param>
    /// <returns><see langword="true"/> when the operator manages the key.</returns>
    internal bool ConfigurationSigns(DateTimeOffset now) => WebhookKeySet.SignerOf(_configured, now) is not null;

    /// <summary>Whether a stored key is the one that the master secret gives.</summary>
    /// <param name="key">The stored key.</param>
    /// <returns><see langword="true"/> when it is.</returns>
    internal bool IsDerived(SigningKeyMaterial key) => string.Equals(key.Kid, _derived.Kid, StringComparison.Ordinal);

    /// <summary>The row of the derived key. It has no private half: the master secret gives it.</summary>
    /// <param name="notBefore">Start of its period.</param>
    /// <param name="notAfter">End of its window, when it is known already.</param>
    /// <returns>The key as it is stored.</returns>
    internal SigningKeyMaterial DerivedKeyFrom(DateTimeOffset notBefore, DateTimeOffset? notAfter = null) => new()
    {
        Kid = _derived.Kid,
        AlgorithmId = _derived.AlgorithmId,
        PublicKey = _derived.PublicKey,
        Purpose = SigningKeyPurposes.Webhook,
        NotBefore = notBefore,
        NotAfter = notAfter,
        IsCurrent = true,
    };

    /// <summary>Makes a random Ed25519 key.</summary>
    /// <param name="notBefore">Instant from which it signs.</param>
    /// <returns>The key, private half included.</returns>
    internal static SigningKeyMaterial NewKey(DateTimeOffset notBefore) =>
        SigningKeyFactory.FromOptions(new SigningKeyOptions
        {
            Kid = KeyIdPrefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(KeyIdEntropyBytes)),
            Algorithm = SignatureAlgorithms.Ed25519,
            PrivateKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(Ed25519Signer.PrivateKeySize)),
            Purpose = SigningKeyPurposes.Webhook,
            NotBefore = notBefore,
            IsCurrent = true,
        });

    /// <summary>Loads the stored keys when the last load is older than the refresh interval.</summary>
    /// <remarks>
    /// When the database does not answer, or answers slowly, the keys of the last load stay in use for a day. Each
    /// key is stored that long before it signs, so until then no key is missing. Later the failure goes to the
    /// caller, because nobody knows then which key signs.
    /// </remarks>
    private async ValueTask<WebhookKeySet> EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        KeySnapshot? last = LastLoad(now);

        if (last is null)
        {
            await _gate.WaitAsync(cancellationToken);
        }
        else if (now < last.ReloadAt || !await _gate.WaitAsync(TimeSpan.Zero, cancellationToken))
        {
            // Fresh, or another caller asks the store already.
            return last.Keys;
        }

        try
        {
            now = _timeProvider.GetUtcNow();
            last = LastLoad(now);

            if (last is not null && now < last.ReloadAt)
            {
                return last.Keys;
            }

            KeySnapshot next;

            try
            {
                IReadOnlyList<SigningKeyMaterial> stored =
                    await _store.LoadAsync(SigningKeyPurposes.Webhook, cancellationToken);

                next = new KeySnapshot(
                    WebhookKeySet.Of(_configured, stored, _derived, _overlap, now),
                    ReloadAt: now + RefreshInterval,
                    CompleteUntil: now + WebhookKeyRotation.PublishedBeforeUse);
            }
            catch (NpgsqlException exception) when (last is not null)
            {
                LogKeptKeys(_logger, exception);
                next = last with { ReloadAt = _timeProvider.GetUtcNow() + RetryInterval };
            }

            Volatile.Write(ref _snapshot, next);

            return next.Keys;
        }
        finally
        {
            _ = _gate.Release();
        }
    }

    /// <summary>The last load, unless a key that it does not have can sign already.</summary>
    /// <param name="now">The current instant.</param>
    /// <returns>The load, or <see langword="null"/>.</returns>
    private KeySnapshot? LastLoad(DateTimeOffset now) =>
        Volatile.Read(ref _snapshot) is { } last && now < last.CompleteUntil ? last : null;

    /// <summary>
    /// Derives the bootstrap Ed25519 key from the master secret.
    /// </summary>
    /// <param name="masterSecret">The configured master secret.</param>
    /// <returns>The derived material, public half included.</returns>
    /// <remarks>
    /// HKDF-SHA-256 under a webhook specific label, so this key and the token key are independent:
    /// recovering one tells an attacker nothing about the other, which is the property the purpose
    /// separation is trying to buy.
    /// </remarks>
    private static SigningKeyMaterial Derive(string masterSecret)
    {
        byte[] ikm = Encoding.UTF8.GetBytes(masterSecret);

        try
        {
            byte[] privateKey = HKDF.DeriveKey(
                HashAlgorithmName.SHA256,
                ikm,
                32,
                Salt,
                Encoding.UTF8.GetBytes(KeyLabel));

            byte[] identifier = HKDF.DeriveKey(
                HashAlgorithmName.SHA256,
                ikm,
                KeyIdEntropyBytes,
                Salt,
                Encoding.UTF8.GetBytes(KeyIdLabel));

            // FromOptions derives the public half, so the parsing of Ed25519 material happens in
            // exactly one place in the solution rather than being repeated here.
            return SigningKeyFactory.FromOptions(new SigningKeyOptions
            {
                Kid = KeyIdPrefix + Base64Url.EncodeToString(identifier),
                Algorithm = SignatureAlgorithms.Ed25519,
                PrivateKey = Convert.ToBase64String(privateKey),
                Purpose = SigningKeyPurposes.Webhook,
                IsCurrent = true,
            });
        }
        finally
        {
            CryptographicOperations.ZeroMemory(ikm);
        }
    }

    /// <summary>Fixed HKDF salt. A constant salt is sound; the entropy is in the secret.</summary>
    private static readonly byte[] Salt = "kyberware:webhook:hkdf:v1"u8.ToArray();

    [LoggerMessage(
        EventId = 5503,
        Level = LogLevel.Warning,
        Message = "The webhook signing keys could not be read again. The keys of the last load stay in use.")]
    private static partial void LogKeptKeys(ILogger logger, Exception exception);
}

/// <summary>
/// A resolved set of webhook keys: one that signs, and every one that is published.
/// </summary>
/// <param name="Signer">The signer of the asymmetric slot.</param>
/// <param name="PublicKeys">Every key to publish, retired ones included.</param>
internal sealed record WebhookKeySet(ISigner Signer, IReadOnlyList<JsonWebKey> PublicKeys)
{
    /// <summary>
    /// How long a stored key still signs after a key of the operator ended it: until every replica has started
    /// again with that key.
    /// </summary>
    private static readonly TimeSpan RolloutTime = TimeSpan.FromHours(1);

    /// <summary>
    /// Builds the set from its three sources.
    /// </summary>
    /// <param name="configured">Keys of the operator. One that can sign comes before all others. The end of its
    /// window is its last signature, so it stays published for the overlap after that.</param>
    /// <param name="stored">Keys of the store.</param>
    /// <param name="derived">The key that the master secret gives.</param>
    /// <param name="overlap">How long a key stays published after its last signature.</param>
    /// <param name="now">The current instant.</param>
    /// <returns>The set.</returns>
    internal static WebhookKeySet Of(
        IReadOnlyList<SigningKeyMaterial> configured,
        IReadOnlyList<SigningKeyMaterial> stored,
        SigningKeyMaterial derived,
        TimeSpan overlap,
        DateTimeOffset now)
    {
        // The row of the derived key has no private half, because the master secret gives it. It says when the key
        // ends, not when it began: the key signed before its row was written. Any other row without a private half
        // is not a key of this instance: somebody else wrote it, or the master secret was another one. It is
        // neither used nor published.
        SigningKeyMaterial[] own = [.. stored
            .Select(key => !string.Equals(key.Kid, derived.Kid, StringComparison.Ordinal) ? key
                : key.NotAfter is { } end ? derived.Retire(end)
                : derived)
            .Where(static key => key.PrivateKey.Length > 0)];

        SigningKeyMaterial signing = SignerOf(configured, now) ?? StoredSignerOf(own, overlap, now) ?? derived;
        IEnumerable<SigningKeyMaterial> published = [signing, .. configured, .. own];

        return new WebhookKeySet(
            SigningKeyFactory.CreateSigner(signing),
            [.. published
                .DistinctBy(static key => key.Kid, StringComparer.Ordinal)
                .Select(key => Publish(key, after: configured.Contains(key) ? overlap : TimeSpan.Zero))
                .OfType<JsonWebKey>()]);
    }

    /// <summary>The public half of a key, as receivers get it.</summary>
    /// <param name="key">The key.</param>
    /// <param name="after">How long it stays published after the end of its window.</param>
    /// <returns>The published key, or <see langword="null"/> for a symmetric one.</returns>
    private static JsonWebKey? Publish(SigningKeyMaterial key, TimeSpan after)
    {
        JsonWebKey? published = SigningKeyFactory.CreateVerificationKey(key).ToJsonWebKey();

        // An end in the year 9999 means "never", and there is no time after it.
        return published?.NotAfter is { } end && end < DateTimeOffset.MaxValue - after
            ? published with { NotAfter = end.ToUniversalTime() + after }
            : published;
    }

    /// <summary>
    /// The configured key that signs at an instant: the one marked current, otherwise the first in the list.
    /// </summary>
    /// <param name="configured">Keys of the operator.</param>
    /// <param name="now">The instant.</param>
    /// <returns>The key, or <see langword="null"/> when none has an open window.</returns>
    internal static SigningKeyMaterial? SignerOf(IReadOnlyList<SigningKeyMaterial> configured, DateTimeOffset now) =>
        configured
            .Where(key => key.IsValidAt(now))
            .OrderByDescending(static key => key.IsCurrent)
            .FirstOrDefault();

    /// <summary>
    /// The stored key that signs at an instant: the current one, and until it starts, the one before it.
    /// </summary>
    /// <param name="own">The stored keys of this instance.</param>
    /// <param name="overlap">How long a key stays published after its last signature.</param>
    /// <param name="now">The instant.</param>
    /// <returns>The key, or <see langword="null"/> when none may sign.</returns>
    /// <remarks>
    /// The key before the current one is the one that ends last, so it stays published for the whole overlap
    /// after its last signature. When no key is current, a key of the operator ended the last one. That key signs
    /// only for as long as the replicas need to start again: later, too little of its window is left.
    /// </remarks>
    private static SigningKeyMaterial? StoredSignerOf(SigningKeyMaterial[] own, TimeSpan overlap, DateTimeOffset now)
    {
        SigningKeyMaterial? last = own
            .Where(key => key.IsValidAt(now))
            .MaxBy(static key => key.NotAfter ?? DateTimeOffset.MaxValue);

        bool maySign = Array.Exists(own, static key => key.IsCurrent)
            || last?.NotAfter > now + overlap - RolloutTime;

        return maySign ? last : null;
    }
}
