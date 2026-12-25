using System.Text;

using Kyberware.Crypto;
using Kyberware.Domain.Crypto;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Xunit;

namespace Kyberware.UnitTests.Crypto;

/// <summary>
/// Start-up validation of the crypto options, the configuration backed key store and the
/// process-local replay guard.
/// </summary>
/// <remarks>
/// The theme is failing at start rather than under load. A mistyped key, an algorithm with no
/// implementation, or a post-quantum algorithm switched on by accident are all mistakes that would
/// otherwise surface as an exception on the first request that needed to sign — long after the
/// deployment looked healthy.
/// </remarks>
public sealed class CryptoConfigurationTests
{
    private static readonly DateTimeOffset Now = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    private static CryptoOptions Valid() => new()
    {
        MasterSecret = CryptoTestKeys.MasterSecret,
        SigningAlgorithm = SignatureAlgorithms.Hs256,
    };

    private static CryptoOptionsValidator Validator => new();

    private static SigningKeyOptions KeyOptions(
        string kid,
        string algorithm = SignatureAlgorithms.Hs256,
        byte[]? privateKey = null) => new()
        {
            Kid = kid,
            Algorithm = algorithm,
            PrivateKey = Convert.ToBase64String(privateKey ?? CryptoTestKeys.Primary),
            Purpose = SigningKeyPurposes.Token,
        };

    // ------------------------------------------------------------------ options validation

    [Fact]
    public void Validate_DefaultOptions_Succeed()
    {
        Assert.True(Validator.Validate(null, Valid()).Succeeded);
    }

    [Fact]
    public void Validate_UnimplementedSigningAlgorithm_IsRefusedAndNamesTheSupportedSet()
    {
        CryptoOptions options = Valid();
        options.SigningAlgorithm = "RS256";

        ValidateOptionsResult result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("RS256", StringComparison.Ordinal));
        Assert.Contains(result.Failures!, f => f.Contains(SignatureAlgorithms.Hs256, StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_PostQuantumSigningAlgorithmWithoutTheFlag_IsRefused()
    {
        // The post-quantum algorithms stay off unless their flag is set; turning one on by editing the
        // algorithm alone must not quietly work.
        CryptoOptions options = Valid();
        options.SigningAlgorithm = SignatureAlgorithms.MlDsa65;
        options.HybridPqEnabled = false;

        ValidateOptionsResult result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("HybridPqEnabled", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_PostQuantumSigningAlgorithmWithTheFlag_IsAccepted()
    {
        CryptoOptions options = Valid();
        options.SigningAlgorithm = SignatureAlgorithms.MlDsa65;
        options.HybridPqEnabled = true;

        Assert.True(Validator.Validate(null, options).Succeeded);
    }

    [Fact]
    public void Validate_SlhDsaWithoutAConfiguredKey_IsRefusedBecauseItCannotBeDerived()
    {
        CryptoOptions options = Valid();
        options.SigningAlgorithm = SignatureAlgorithms.SlhDsa128s;
        options.HybridPqEnabled = true;

        ValidateOptionsResult result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("Kyberware:Crypto:Keys", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_UnimplementedAcceptedAlgorithm_IsRefused()
    {
        CryptoOptions options = Valid();
        options.AcceptedAlgorithms.Add("RS256");

        ValidateOptionsResult result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("AcceptedAlgorithms", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_PostQuantumAcceptedAlgorithmWithoutTheFlag_IsRefused()
    {
        CryptoOptions options = Valid();
        options.AcceptedAlgorithms.Add(SignatureAlgorithms.MlDsa65);

        ValidateOptionsResult result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("HybridPqEnabled", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_Argon2BelowTheOwaspFloor_IsRefused()
    {
        CryptoOptions options = Valid();
        options.Argon2.MemoryKib = 16;

        ValidateOptionsResult result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("Argon2", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_DuplicateKid_IsRefused()
    {
        CryptoOptions options = Valid();
        options.Keys.Add(KeyOptions("shared"));
        options.Keys.Add(KeyOptions("shared", privateKey: CryptoTestKeys.Secondary));

        ValidateOptionsResult result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("more than one key", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_KidContainingADot_IsRefusedBecauseItWouldSplitTheToken()
    {
        // The token format is kybt.<alg>.<kid>.<payload>.<signature>; a dot inside the kid would
        // make the segments ambiguous.
        CryptoOptions options = Valid();
        options.Keys.Add(KeyOptions("has.dot"));

        Assert.True(Validator.Validate(null, options).Failed);
    }

    [Fact]
    public void Validate_KeyWithAnUnimplementedAlgorithm_IsRefused()
    {
        CryptoOptions options = Valid();
        options.Keys.Add(KeyOptions("k1", algorithm: "RS256"));

        ValidateOptionsResult result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("RS256", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_KeyWindowEndingBeforeItStarts_IsRefused()
    {
        CryptoOptions options = Valid();
        SigningKeyOptions key = KeyOptions("k1");
        key.NotBefore = Now;
        key.NotAfter = Now.AddDays(-1);
        options.Keys.Add(key);

        ValidateOptionsResult result = Validator.Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("NotAfter", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_KeyThatIsNotBase64_IsRefusedAtStartRatherThanAtFirstUse()
    {
        CryptoOptions options = Valid();
        SigningKeyOptions key = KeyOptions("k1");
        key.PrivateKey = "not base64 at all!!";
        options.Keys.Add(key);

        Assert.True(Validator.Validate(null, options).Failed);
    }

    [Fact]
    public void Validate_ValidConfiguredKey_IsAccepted()
    {
        CryptoOptions options = Valid();
        options.Keys.Add(KeyOptions("k1"));

        Assert.True(Validator.Validate(null, options).Succeeded);
    }

    [Fact]
    public void Validate_NullOptions_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => Validator.Validate(null, null!));
    }

    // ------------------------------------------------------------------ configuration key store

    [Fact]
    public async Task ConfigurationStore_LoadsOnlyTheRequestedPurpose()
    {
        CryptoOptions options = Valid();
        options.Keys.Add(KeyOptions("token-key"));

        SigningKeyOptions webhook = KeyOptions("webhook-key", privateKey: CryptoTestKeys.Secondary);
        webhook.Purpose = SigningKeyPurposes.Webhook;
        options.Keys.Add(webhook);

        ConfigurationSigningKeyStore store = new(
            Options.Create(options),
            NullLogger<ConfigurationSigningKeyStore>.Instance);

        IReadOnlyList<SigningKeyMaterial> tokens = await store.LoadAsync(SigningKeyPurposes.Token, CancellationToken.None);

        Assert.Equal("token-key", Assert.Single(tokens).Kid);
    }

    [Fact]
    public async Task ConfigurationStore_SaveThenLoad_ReturnsTheSavedKey()
    {
        ConfigurationSigningKeyStore store = new(
            Options.Create(Valid()),
            NullLogger<ConfigurationSigningKeyStore>.Instance);

        SigningKeyMaterial minted = SigningKeyFactory.Generate(
            SignatureAlgorithms.Hs256,
            SigningKeyPurposes.Token,
            notBefore: Now,
            notAfter: Now.AddDays(30));

        await store.SaveAsync(minted, Now.AddDays(7), CancellationToken.None);

        IReadOnlyList<SigningKeyMaterial> loaded = await store.LoadAsync(SigningKeyPurposes.Token, CancellationToken.None);

        Assert.Equal(minted.Kid, Assert.Single(loaded).Kid);
    }

    [Fact]
    public async Task ConfigurationStore_SaveASecondKey_EndsTheFirst()
    {
        ConfigurationSigningKeyStore store = new(
            Options.Create(Valid()),
            NullLogger<ConfigurationSigningKeyStore>.Instance);

        SigningKeyMaterial first = SigningKeyFactory.Generate(SignatureAlgorithms.Hs256, SigningKeyPurposes.Token, Now, null);
        SigningKeyMaterial second = SigningKeyFactory.Generate(SignatureAlgorithms.Hs256, SigningKeyPurposes.Token, Now, null);

        await store.SaveAsync(first, Now.AddDays(7), CancellationToken.None);
        await store.SaveAsync(second, Now.AddDays(7), CancellationToken.None);

        IReadOnlyList<SigningKeyMaterial> loaded = await store.LoadAsync(SigningKeyPurposes.Token, CancellationToken.None);

        Assert.Equal(second.Kid, Assert.Single(loaded, key => key.IsCurrent).Kid);
        Assert.Equal(Now.AddDays(7), Assert.Single(loaded, key => !key.IsCurrent).NotAfter);

        // The first key signs again: one entry, without an end.
        await store.SaveAsync(first, Now.AddDays(8), CancellationToken.None);
        loaded = await store.LoadAsync(SigningKeyPurposes.Token, CancellationToken.None);

        Assert.Null(Assert.Single(loaded, key => key.IsCurrent && key.Kid == first.Kid).NotAfter);
        Assert.Equal(Now.AddDays(8), Assert.Single(loaded, key => key.Kid == second.Kid).NotAfter);
        Assert.Equal(2, loaded.Count);
    }

    [Fact]
    public async Task AWebhookKeyOfTheOperator_IsReadFromTheVariablesThatTheReadmeNames()
    {
        CryptoOptions options = await StartAsync(OwnKey(("NotBefore", "2027-01-15T12:00:00Z"), ("IsCurrent", "true")));
        SigningKeyOptions key = Assert.Single(options.Keys);

        Assert.Equal("own-2", key.Kid);
        Assert.Equal(SigningKeyPurposes.Webhook, key.Purpose);
        Assert.Equal(new DateTimeOffset(2027, 1, 15, 12, 0, 0, TimeSpan.Zero), key.NotBefore);
        Assert.True(key.IsCurrent);
    }

    /// <summary>
    /// The configuration binder leaves a key out, without an error, when it cannot convert one of its values. The key
    /// that the operator replaced signs again then, and nothing says so.
    /// </summary>
    /// <param name="setting">The setting of the key.</param>
    /// <param name="value">Its value. Docker Compose makes the first one of a time without quotation marks.</param>
    [Theory]
    [InlineData("NotBefore", "2027-01-15 12:00:00 +0000 UTC")]
    [InlineData("NotAfter", "2027-01-15 12:00:00 +0000 UTC")]
    [InlineData("NotAfter", "2027-13-15T12:00:00Z")]
    [InlineData("IsCurrent", "yes")]
    [InlineData("IsCurrent", "")]
    public async Task AConfiguredKeyWithAValueThatCannotBeRead_StopsTheStart(string setting, string value)
    {
        OptionsValidationException refused =
            await Assert.ThrowsAsync<OptionsValidationException>(() => StartAsync(OwnKey((setting, value))));

        Assert.Contains("'own-2'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("'Kyberware:Crypto:Keys:1:" + setting + "'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("in quotation marks", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("NotBefore", "2027-01-15T12:00:00+01:00")]
    [InlineData("NotBefore", "")]
    [InlineData("NotAfter", "2027-01-15T12:00:00Z")]
    [InlineData("IsCurrent", "False")]
    public async Task AConfiguredKeyWithReadableValues_IsAccepted(string setting, string value) =>
        Assert.Equal("own-2", Assert.Single((await StartAsync(OwnKey((setting, value)))).Keys).Kid);

    /// <summary>A key without its index, and a key or the whole list as JSON in one variable.</summary>
    [Theory]
    [InlineData("Kyberware__Crypto__Keys__PrivateKey", "Kyberware:Crypto:Keys:PrivateKey")]
    [InlineData("Kyberware__Crypto__Keys__0", "Kyberware:Crypto:Keys:0")]
    [InlineData("Kyberware__Crypto__Keys", "Kyberware:Crypto:Keys")]
    public async Task ATextInThePlaceOfAConfiguredKey_StopsTheStart_AndStaysOutOfTheMessage(string variable, string named)
    {
        OptionsValidationException refused = await Assert.ThrowsAsync<OptionsValidationException>(() => StartAsync(
            new Dictionary<string, string?>
            {
                ["Kyberware__Crypto__MasterSecret"] = CryptoTestKeys.MasterSecret,
                [variable] = "a-private-key",
            }));

        Assert.Contains("'" + named + "'", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("a-private-key", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{ "Keys": [] }""")]
    [InlineData("""{ "Keys": null }""")]
    [InlineData("""{ "Keys": "" }""")]
    public async Task NoConfiguredKey_IsAccepted(string section)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddJsonStream(new MemoryStream(Encoding.UTF8.GetBytes("{ \"Kyberware\": { \"Crypto\": " + section + " } }")))
            .AddInMemoryCollection([new("Kyberware:Crypto:MasterSecret", CryptoTestKeys.MasterSecret)])
            .Build();

        Assert.Empty((await StartAsync(configuration)).Keys);
    }

    [Theory]
    [InlineData(SignatureAlgorithms.Hs256, false)]
    [InlineData(SignatureAlgorithms.SlhDsa128s, false)]
    [InlineData(SignatureAlgorithms.Ed25519, true)]
    [InlineData(SignatureAlgorithms.MlDsa65, true)]
    [InlineData(SignatureAlgorithms.Ed25519MlDsa65, true)]
    public void Validate_AWebhookKey_MustBeOneThatAReceiverCanCheck(string algorithm, bool accepted)
    {
        CryptoOptions options = Valid();
        options.HybridPqEnabled = true;
        SigningKeyOptions key = KeyOptions(
            "own-1",
            algorithm,
            SigningKeyFactory.Generate(algorithm, SigningKeyPurposes.Webhook, Now, null).PrivateKey);
        key.Purpose = SigningKeyPurposes.Webhook;
        options.Keys.Add(key);

        ValidateOptionsResult result = Validator.Validate(null, options);

        Assert.Equal(accepted, result.Succeeded);

        // Two of the algorithms that the message proposes also stop the start while this setting is off.
        Assert.All(result.Failures ?? [], f => Assert.Contains("HybridPqEnabled", f, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Webhook")]
    [InlineData("webhooks")]
    public void Validate_AKeyWithAnUnknownPurpose_IsRefusedAndNamesThePurpose(string purpose)
    {
        // Nothing would sign with this key and nothing would publish it.
        CryptoOptions options = Valid();
        SigningKeyOptions key = KeyOptions("own-1");
        key.Purpose = purpose;
        options.Keys.Add(key);

        ValidateOptionsResult result = Validator.Validate(null, options);

        string failure = Assert.Single(result.Failures ?? []);
        Assert.Contains("'own-1'", failure, StringComparison.Ordinal);
        Assert.Contains("'" + purpose + "'", failure, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConfigurationStore_Retire_ClosesTheWindowWithoutRemovingTheKey()
    {
        // Retiring is not deleting: the key has to keep verifying until its window closes.
        CryptoOptions options = Valid();
        options.Keys.Add(KeyOptions("k1"));

        ConfigurationSigningKeyStore store = new(
            Options.Create(options),
            NullLogger<ConfigurationSigningKeyStore>.Instance);

        await store.RetireAsync("k1", Now.AddDays(7), CancellationToken.None);

        SigningKeyMaterial retired = Assert.Single(
            await store.LoadAsync(SigningKeyPurposes.Token, CancellationToken.None));

        Assert.Equal(Now.AddDays(7), retired.NotAfter);
        Assert.False(retired.IsCurrent);
    }

    [Fact]
    public async Task ConfigurationStore_RetireAnUnknownKid_IsANoOp()
    {
        ConfigurationSigningKeyStore store = new(
            Options.Create(Valid()),
            NullLogger<ConfigurationSigningKeyStore>.Instance);

        await store.RetireAsync("never-seen", Now.AddDays(7), CancellationToken.None);

        Assert.Empty(await store.LoadAsync(SigningKeyPurposes.Token, CancellationToken.None));
    }

    [Fact]
    public async Task ConfigurationStore_CancelledToken_Throws()
    {
        ConfigurationSigningKeyStore store = new(
            Options.Create(Valid()),
            NullLogger<ConfigurationSigningKeyStore>.Instance);

        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(
            async () => await store.LoadAsync(SigningKeyPurposes.Token, cts.Token));
    }

    // ------------------------------------------------------------------ replay guard

    [Fact]
    public async Task ReplayGuard_FirstUseOfAnIdentifier_IsAccepted()
    {
        CryptoTestClock clock = new(Now);
        InMemoryTokenReplayGuard guard = new(1024, clock, NullLogger<InMemoryTokenReplayGuard>.Instance);

        Assert.True(await guard.TryConsumeAsync("jti-1", Now.AddMinutes(5), CancellationToken.None));
    }

    [Fact]
    public async Task ReplayGuard_SecondUseOfTheSameIdentifier_IsRefused()
    {
        CryptoTestClock clock = new(Now);
        InMemoryTokenReplayGuard guard = new(1024, clock, NullLogger<InMemoryTokenReplayGuard>.Instance);

        Assert.True(await guard.TryConsumeAsync("jti-1", Now.AddMinutes(5), CancellationToken.None));
        Assert.False(await guard.TryConsumeAsync("jti-1", Now.AddMinutes(5), CancellationToken.None));
    }

    [Fact]
    public async Task ReplayGuard_AlreadyExpiredToken_IsRefusedAndNotRemembered()
    {
        CryptoTestClock clock = new(Now);
        InMemoryTokenReplayGuard guard = new(1024, clock, NullLogger<InMemoryTokenReplayGuard>.Instance);

        Assert.False(await guard.TryConsumeAsync("stale", Now.AddSeconds(-1), CancellationToken.None));
        Assert.Equal(0, guard.Count);
    }

    [Fact]
    public async Task ReplayGuard_AtCapacity_PrunesExpiredEntriesRatherThanRefusing()
    {
        CryptoTestClock clock = new(Now);
        InMemoryTokenReplayGuard guard = new(2, clock, NullLogger<InMemoryTokenReplayGuard>.Instance);

        Assert.True(await guard.TryConsumeAsync("a", Now.AddMinutes(1), CancellationToken.None));
        Assert.True(await guard.TryConsumeAsync("b", Now.AddMinutes(1), CancellationToken.None));

        clock.Now = Now.AddMinutes(2);

        Assert.True(await guard.TryConsumeAsync("c", clock.Now.AddMinutes(1), CancellationToken.None));
        Assert.Equal(1, guard.Count);
    }

    [Fact]
    public async Task ReplayGuard_FullOfLiveEntries_RefusesRatherThanForgetting()
    {
        // The default is deny. Forgetting an identifier it promised to
        // remember would turn a full guard into a replay window.
        CryptoTestClock clock = new(Now);
        InMemoryTokenReplayGuard guard = new(2, clock, NullLogger<InMemoryTokenReplayGuard>.Instance);

        Assert.True(await guard.TryConsumeAsync("a", Now.AddMinutes(10), CancellationToken.None));
        Assert.True(await guard.TryConsumeAsync("b", Now.AddMinutes(10), CancellationToken.None));

        Assert.False(await guard.TryConsumeAsync("c", Now.AddMinutes(10), CancellationToken.None));
        Assert.Equal(2, guard.Count);
    }

    [Fact]
    public void ReplayGuard_NonPositiveCapacity_Throws()
    {
        CryptoTestClock clock = new(Now);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => new InMemoryTokenReplayGuard(0, clock, NullLogger<InMemoryTokenReplayGuard>.Instance));
    }

    [Fact]
    public async Task ReplayGuard_EmptyIdentifier_Throws()
    {
        CryptoTestClock clock = new(Now);
        InMemoryTokenReplayGuard guard = new(16, clock, NullLogger<InMemoryTokenReplayGuard>.Instance);

        await Assert.ThrowsAsync<ArgumentException>(
            async () => await guard.TryConsumeAsync("", Now.AddMinutes(1), CancellationToken.None));
    }

    // ------------------------------------------------------------------ key material

    [Fact]
    public void IsValidAt_UnboundedWindow_AcceptsEveryInstant()
    {
        SigningKeyMaterial material = new()
        {
            Kid = "k",
            AlgorithmId = SignatureAlgorithms.Hs256,
            PublicKey = CryptoTestKeys.Primary,
        };

        Assert.True(material.IsValidAt(DateTimeOffset.MinValue));
        Assert.True(material.IsValidAt(Now));
        Assert.True(material.IsValidAt(DateTimeOffset.MaxValue));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(5, true)]
    [InlineData(10, true)]
    [InlineData(11, false)]
    public void IsValidAt_BoundedWindow_IsInclusiveAtBothEnds(int offsetDays, bool expected)
    {
        SigningKeyMaterial material = new()
        {
            Kid = "k",
            AlgorithmId = SignatureAlgorithms.Hs256,
            PublicKey = CryptoTestKeys.Primary,
            NotBefore = Now,
            NotAfter = Now.AddDays(10),
        };

        Assert.Equal(expected, material.IsValidAt(Now.AddDays(offsetDays)));
    }

    [Fact]
    public void Retire_UnboundedKey_GainsTheGivenEndAndStopsBeingCurrent()
    {
        SigningKeyMaterial material = new()
        {
            Kid = "k",
            AlgorithmId = SignatureAlgorithms.Hs256,
            PublicKey = CryptoTestKeys.Primary,
            IsCurrent = true,
        };

        SigningKeyMaterial retired = material.Retire(Now.AddDays(7));

        Assert.Equal(Now.AddDays(7), retired.NotAfter);
        Assert.False(retired.IsCurrent);
        Assert.Equal(material.Kid, retired.Kid);
    }

    [Fact]
    public void Retire_KeyThatAlreadyEndsEarlier_KeepsTheEarlierEnd()
    {
        // Retiring must never extend a window that was already closing.
        SigningKeyMaterial material = new()
        {
            Kid = "k",
            AlgorithmId = SignatureAlgorithms.Hs256,
            PublicKey = CryptoTestKeys.Primary,
            NotAfter = Now.AddDays(2),
        };

        Assert.Equal(Now.AddDays(2), material.Retire(Now.AddDays(7)).NotAfter);
    }

    /// <summary>
    /// The variables of a webhook key as <c>README.md</c> names them. The key with the index 0 was replaced and removed.
    /// </summary>
    private static Dictionary<string, string?> OwnKey(params (string Setting, string Value)[] more)
    {
        Dictionary<string, string?> variables = new(StringComparer.Ordinal)
        {
            ["Kyberware__Crypto__MasterSecret"] = CryptoTestKeys.MasterSecret,
            ["Kyberware__Crypto__Keys__1__Kid"] = "own-2",
            ["Kyberware__Crypto__Keys__1__Algorithm"] = "Ed25519",
            ["Kyberware__Crypto__Keys__1__PrivateKey"] = Convert.ToBase64String(CryptoTestKeys.Primary),
            ["Kyberware__Crypto__Keys__1__Purpose"] = "webhook",
        };

        foreach ((string setting, string value) in more)
        {
            variables["Kyberware__Crypto__Keys__1__" + setting] = value;
        }

        return variables;
    }

    /// <summary>Starts the module as a service does, with real environment variables.</summary>
    private static async Task<CryptoOptions> StartAsync(Dictionary<string, string?> variables)
    {
        // The environment belongs to the whole process, and other tests run at the same time.
        string prefix = "KYB_" + Guid.NewGuid().ToString("N") + "_";

        try
        {
            foreach ((string name, string? value) in variables)
            {
                Environment.SetEnvironmentVariable(prefix + name, value);
            }

            return await StartAsync(new ConfigurationBuilder().AddEnvironmentVariables(prefix).Build());
        }
        finally
        {
            foreach (string name in variables.Keys)
            {
                Environment.SetEnvironmentVariable(prefix + name, null);
            }
        }
    }

    private static async Task<CryptoOptions> StartAsync(IConfiguration configuration)
    {
        await using ServiceProvider services = new ServiceCollection().AddKyberwareCrypto(configuration).BuildServiceProvider();

        // The host calls this before it listens.
        await services.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(TestContext.Current.CancellationToken);

        return services.GetRequiredService<IOptions<CryptoOptions>>().Value;
    }
}
