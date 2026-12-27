using System.Text.Json;

using Kyberware.Crypto;
using Kyberware.Domain.Crypto;
using Kyberware.Domain.Serialization;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Xunit;

namespace Kyberware.UnitTests.Crypto;

/// <summary>
/// The ring of the token keys. It comes from configuration only, and each replica builds the same one.
/// </summary>
public sealed class KeyRingTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private static CryptoOptions OptionsFor(string algorithm = SignatureAlgorithms.Hs256)
    {
        CryptoOptions options = new()
        {
            MasterSecret = CryptoTestKeys.MasterSecret,
            SigningAlgorithm = algorithm,
            KeyRotationDays = 90,
            KeyOverlapDays = 7,
        };

        return options;
    }

    private static KeyRing Create(CryptoOptions options, CryptoTestClock clock) =>
        new(Options.Create(options), clock, NullLogger<KeyRing>.Instance);

    /// <summary>A key as the operator writes it.</summary>
    private static SigningKeyOptions Configured(string kid, byte[] privateKey, DateTimeOffset? notAfter = null) => new()
    {
        Kid = kid,
        Algorithm = SignatureAlgorithms.Hs256,
        PrivateKey = Convert.ToBase64String(privateKey),
        NotBefore = Now.AddDays(-40),
        NotAfter = notAfter,
    };

    // ------------------------------------------------------------------ the derived key

    [Fact]
    public void Construction_WithOnlyAMasterSecret_ProducesASigner() =>
        Assert.False(string.IsNullOrEmpty(Create(OptionsFor(), new CryptoTestClock(Now)).CurrentSigner.KeyId));

    [Fact]
    public void Construction_DerivedBootstrapKey_IsIdenticalAcrossInstances()
    {
        // Two replicas share nothing but the master secret and must still verify each other's
        // signatures, so the derived key has to be a pure function of the configuration.
        KeyRing first = Create(OptionsFor(), new CryptoTestClock(Now));
        KeyRing second = Create(OptionsFor(), new CryptoTestClock(Now));

        Assert.Equal(first.CurrentSigner.KeyId, second.CurrentSigner.KeyId);

        byte[] payload = "replica-agreement"u8.ToArray();
        byte[] signature = first.CurrentSigner.Sign(payload);

        Assert.True(second.Verifier.Verify(
            second.CurrentSigner.AlgorithmId,
            first.CurrentSigner.KeyId,
            payload,
            signature));
    }

    [Fact]
    public void CurrentSigner_SignsSomethingItsOwnVerifierAccepts()
    {
        KeyRing ring = Create(OptionsFor(), new CryptoTestClock(Now));

        byte[] payload = "round-trip"u8.ToArray();
        byte[] signature = ring.CurrentSigner.Sign(payload);

        Assert.True(ring.Verifier.Verify(
            ring.CurrentSigner.AlgorithmId,
            ring.CurrentSigner.KeyId,
            payload,
            signature));
    }

    [Fact]
    public void Verifier_TamperedPayload_IsRefused()
    {
        KeyRing ring = Create(OptionsFor(), new CryptoTestClock(Now));

        byte[] signature = ring.CurrentSigner.Sign("original"u8.ToArray());

        Assert.False(ring.Verifier.Verify(
            ring.CurrentSigner.AlgorithmId,
            ring.CurrentSigner.KeyId,
            "tampered"u8.ToArray(),
            signature));
    }

    // ------------------------------------------------------------------ JWKS publication

    [Fact]
    public void GetJwks_SymmetricSigningKey_PublishesNothing()
    {
        // An HS256 key is the same secret on both sides. Publishing it would hand out the
        // signing key, so the ring must answer with an empty document rather than a key.
        KeyRing ring = Create(OptionsFor(SignatureAlgorithms.Hs256), new CryptoTestClock(Now));

        JwksDocument jwks = ring.GetJwks();

        Assert.NotNull(jwks);
        Assert.Empty(jwks.Keys);
    }

    [Fact]
    public void GetJwks_AsymmetricKey_PublishesThePublicHalfOnly()
    {
        CryptoOptions options = OptionsFor(SignatureAlgorithms.Ed25519);
        SigningKeyOptions own = Configured("own-1", CryptoTestKeys.Primary);
        own.Algorithm = SignatureAlgorithms.Ed25519;
        options.Keys.Add(own);

        JsonWebKey published = Assert.Single(Create(options, new CryptoTestClock(Now)).GetJwks().Keys);

        Assert.Equal("own-1", published.Kid);

        // Whatever the JWK carries, it must not be the private half.
        Assert.DoesNotContain(own.PrivateKey!, JsonSerializer.Serialize(published), StringComparison.Ordinal);
    }

    [Fact]
    public void GetJwks_AKeyWithAnOffsetInItsTimes_IsPublishedInUtc()
    {
        CryptoOptions options = OptionsFor();
        options.Keys.Add(new SigningKeyOptions
        {
            Kid = "own-1",
            Algorithm = SignatureAlgorithms.Ed25519,
            PrivateKey = Convert.ToBase64String(CryptoTestKeys.Primary),
            NotBefore = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.FromHours(1)),
            NotAfter = new DateTimeOffset(2026, 3, 31, 12, 0, 0, TimeSpan.FromHours(-5)),
        });
        KeyRing ring = Create(options, new CryptoTestClock(Now));

        string document = JsonSerializer.Serialize(ring.GetJwks(), KyberwareDomainJsonContext.Default.JwksDocument);

        Assert.Contains("\"not_before\":\"2026-03-01T11:00:00+00:00\"", document, StringComparison.Ordinal);
        Assert.Contains("\"not_after\":\"2026-03-31T17:00:00+00:00\"", document, StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ keys of the operator

    [Fact]
    public void AConfiguredKeyThatCannotSign_DoesNotReplaceTheDerivedKey()
    {
        CryptoOptions options = OptionsFor();
        options.Keys.Add(Configured("expired", CryptoTestKeys.Primary, notAfter: Now.AddDays(-1)));

        KeyRing ring = Create(options, new CryptoTestClock(Now));

        Assert.DoesNotContain("expired", ring.KeyIds);
        Assert.Equal(ring.CurrentSigner.KeyId, Assert.Single(ring.KeyIds));
    }

    [Fact]
    public void AKeyOfAnotherPurpose_IsNotInTheTokenRing()
    {
        CryptoOptions options = OptionsFor();
        SigningKeyOptions webhook = Configured("webhook-key", CryptoTestKeys.Primary);
        webhook.Purpose = SigningKeyPurposes.Webhook;
        options.Keys.Add(webhook);

        Assert.DoesNotContain("webhook-key", Create(options, new CryptoTestClock(Now)).KeyIds);
    }

    /// <summary>The other keys still work, and the service starts.</summary>
    [Fact]
    public void AKeyWhosePublicHalfCannotBeRead_IsLeftOut()
    {
        CryptoOptions options = OptionsFor();
        SigningKeyOptions malformed = Configured("malformed", CryptoTestKeys.Primary);
        malformed.Algorithm = SignatureAlgorithms.Ed25519;
        malformed.PublicKey = Convert.ToBase64String([1, 2, 3]);
        options.Keys.Add(malformed);

        KeyRing ring = Create(options, new CryptoTestClock(Now));

        Assert.Equal(ring.CurrentSigner.KeyId, Assert.Single(ring.KeyIds));
        Assert.Empty(ring.GetJwks().Keys);
    }

    [Fact]
    public void AKeyPastItsWindow_StopsBeingAccepted()
    {
        CryptoOptions options = OptionsFor();
        options.Keys.Add(Configured("own-1", CryptoTestKeys.Primary, notAfter: Now.AddDays(7)));
        CryptoTestClock clock = new(Now);
        KeyRing ring = Create(options, clock);
        byte[] payload = "signed-in-time"u8.ToArray();
        byte[] signature = ring.CurrentSigner.Sign(payload);

        Assert.Equal("own-1", ring.CurrentSigner.KeyId);
        Assert.True(ring.Verifier.Verify(ring.CurrentSigner.AlgorithmId, "own-1", payload, signature));

        clock.Now = Now.AddDays(8);

        Assert.False(ring.Verifier.Verify(ring.CurrentSigner.AlgorithmId, "own-1", payload, signature));
    }

    // ------------------------------------------------------------------ guards

    [Fact]
    public void Construction_NullArgument_Throws()
    {
        CryptoTestClock clock = new(Now);
        IOptions<CryptoOptions> options = Options.Create(OptionsFor());

        Assert.Throws<ArgumentNullException>(() => new KeyRing(null!, clock, NullLogger<KeyRing>.Instance));
        Assert.Throws<ArgumentNullException>(() => new KeyRing(options, null!, NullLogger<KeyRing>.Instance));
        Assert.Throws<ArgumentNullException>(() => new KeyRing(options, clock, null!));
    }
}
