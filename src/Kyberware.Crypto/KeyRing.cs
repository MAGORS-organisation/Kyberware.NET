using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Kyberware.Crypto;

/// <summary>
/// Holds the token keys of a service.
/// </summary>
/// <remarks>
/// <para>
/// The keys come from configuration only: each key of <c>Kyberware:Crypto:Keys</c> with the purpose <c>token</c>, and a
/// key derived from the master secret when none of them can sign. No I/O happens, so a slow database cannot stop the
/// process from starting, and each replica has the same keys.
/// </para>
/// <para>
/// The ring does not rotate. Only the edge signs tokens: the consent token, which lives for ten minutes and which the
/// edge checks itself. That key is derived from the edge's own secret and changes with it. The scheduled rotation of the
/// control plane replaces the webhook keys, which are not in this ring.
/// </para>
/// </remarks>
public sealed class KeyRing : IKeyRing
{
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<KeyRing> _logger;
    private readonly CryptoOptions _options;
    private readonly MultiAlgorithmVerifier _verifier;
    private readonly JwksDocument _jwks;

    /// <summary>Creates the ring from configuration.</summary>
    /// <param name="options">The crypto options.</param>
    /// <param name="timeProvider">Clock. The machine clock is never read directly.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">No key is available for the configured
    /// algorithm and none can be derived from the master secret.</exception>
    public KeyRing(IOptions<CryptoOptions> options, TimeProvider timeProvider, ILogger<KeyRing> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _options = options.Value;
        _timeProvider = timeProvider;
        _logger = logger;

        DateTimeOffset now = timeProvider.GetUtcNow();
        List<SigningKeyMaterial> configured = [];

        foreach (SigningKeyOptions key in _options.Keys)
        {
            if (string.Equals(key.Purpose, SigningKeyPurposes.Token, StringComparison.Ordinal))
            {
                configured.Add(SigningKeyFactory.FromOptions(key));
            }
        }

        SigningKeyMaterial? configuredSigner = configured.Find(k =>
            string.Equals(k.AlgorithmId, _options.SigningAlgorithm, StringComparison.Ordinal) &&
            k.PrivateKey.Length > 0 &&
            k.IsValidAt(now));

        // The key is only derived when nothing configured can sign. Deriving it unconditionally
        // would put an unused secret in memory for no reason.
        SigningKeyMaterial fallback = configuredSigner ?? SigningKeyFactory.DeriveBootstrapKey(_options, now);

        if (configuredSigner is null)
        {
            configured.Add(fallback);
        }

        (CurrentSigner, _verifier, _jwks) = Build(configured, fallback, now);
    }

    /// <inheritdoc />
    public ISigner CurrentSigner { get; }

    /// <inheritdoc />
    public IVerifier Verifier => _verifier;

    /// <summary>Identifiers of every key the ring accepts.</summary>
    public IReadOnlyCollection<string> KeyIds => _verifier.KeyIds;

    /// <inheritdoc />
    public JwksDocument GetJwks() => _jwks;

    /// <summary>
    /// Assembles one signer, a verifier over every key still inside its window, and the JWKS built
    /// from the same set, so what is published is exactly what will be accepted.
    /// </summary>
    private (ISigner Signer, MultiAlgorithmVerifier Verifier, JwksDocument Jwks) Build(
        IReadOnlyList<SigningKeyMaterial> materials,
        SigningKeyMaterial fallback,
        DateTimeOffset now)
    {
        List<VerificationKey> verificationKeys = [];
        List<JsonWebKey> jwks = [];
        SigningKeyMaterial? signingKey = null;

        foreach (SigningKeyMaterial material in materials)
        {
            if (material.NotAfter is not null && material.NotAfter.Value < now)
            {
                continue;
            }

            VerificationKey verificationKey;

            try
            {
                verificationKey = SigningKeyFactory.CreateVerificationKey(material);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException)
            {
                // One unreadable key must not take the whole ring down: the other keys still
                // verify, and the operator gets a named diagnostic instead of a failed start.
                _logger.LogError(
                    e,
                    "Signing key {Kid} ({Algorithm}) could not be loaded and is excluded from the key ring.",
                    material.Kid,
                    material.AlgorithmId);
                continue;
            }

            verificationKeys.Add(verificationKey);

            JsonWebKey? jwk = verificationKey.ToJsonWebKey();

            if (jwk is not null)
            {
                jwks.Add(jwk);
            }

            bool canSign =
                material.PrivateKey.Length > 0 &&
                material.IsValidAt(now) &&
                string.Equals(material.AlgorithmId, _options.SigningAlgorithm, StringComparison.Ordinal);

            if (canSign && (signingKey is null || (material.IsCurrent && !signingKey.IsCurrent)))
            {
                signingKey = material;
            }
        }

        signingKey ??= fallback;

        HashSet<string> accepted = new(_options.AcceptedAlgorithms, StringComparer.Ordinal)
        {
            signingKey.AlgorithmId,
        };

        return (
            SigningKeyFactory.CreateSigner(signingKey),
            new MultiAlgorithmVerifier(accepted, verificationKeys, _timeProvider),
            new JwksDocument(jwks));
    }
}
