using System.Buffers.Text;
using System.Security.Cryptography;

using CsCheck;

using Kyberware.Control.Features.Webhooks;
using Kyberware.Crypto;
using Kyberware.Domain.Crypto;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Npgsql;

using NSubstitute;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// The scheduled replacement of the webhook signing key, and what the replicas publish and sign with.
/// </summary>
/// <remarks>
/// A receiver holds nothing but a copy of the published key set. So one property carries the weight: a
/// signature of any replica verifies with the set that any other replica published, before, during and
/// after a replacement.
/// </remarks>
public sealed class WebhookKeyRotationTests
{
    private const string MasterSecret = "a-master-secret-of-more-than-32-characters";

    private static readonly DateTimeOffset Start = new(2026, 12, 25, 0, 0, 0, TimeSpan.Zero);

    private static readonly byte[] Payload = "1766620800.{}"u8.ToArray();

    [Fact]
    public async Task TheFirstPass_WritesARowForTheDerivedKey_AndDoesNotChangeTheKey()
    {
        Instance instance = new(new SharedStore());
        string before = await instance.SignerAsync();

        KeyRotationResult result = await instance.RotateAsync();

        Assert.False(result.KeyStored);
        SigningKeyMaterial row = Assert.Single(await instance.StoredAsync());
        Assert.Equal(before, row.Kid);
        Assert.Empty(row.PrivateKey);
        Assert.Equal(Start, row.NotBefore);

        instance.Clock.Now = Start.AddDays(88);
        Assert.False((await instance.RotateAsync()).KeyStored);
        Assert.Equal(before, await instance.SignerAsync());
    }

    [Fact]
    public async Task ANewKey_IsPublishedOneDayBeforeItSigns_AndTheOldOneStaysSevenDays()
    {
        Instance instance = new(new SharedStore());
        string old = await instance.SignerAsync();
        _ = await instance.RotateAsync();

        instance.Clock.Now = Start.AddDays(89);
        Assert.True((await instance.RotateAsync()).KeyStored);
        Assert.False((await instance.RotateAsync()).KeyStored);

        instance.Clock.Now = Start.AddDays(89).AddMinutes(10);
        JsonWebKey next = Assert.Single(await instance.PublishedAsync(), key => key.Kid != old);
        Assert.StartsWith("whk-", next.Kid, StringComparison.Ordinal);
        Assert.Equal(Start.AddDays(90), next.NotBefore);
        Assert.Equal(old, await instance.SignerAsync());

        instance.Clock.Now = Start.AddDays(90);
        Assert.Equal(next.Kid, await instance.SignerAsync());
        Assert.Equal(Start.AddDays(97), Assert.Single(await instance.PublishedAsync(), key => key.Kid == old).NotAfter);

        instance.Clock.Now = Start.AddDays(97).AddMinutes(10);
        Assert.Equal(next.Kid, Assert.Single(await instance.PublishedAsync()).Kid);
    }

    [Theory]
    [InlineData(90, 7, 280, 4)]
    [InlineData(1, 1, 10, 10)]
    [InlineData(30, 45, 100, 4)]
    public async Task OverManyPeriods_ASignatureOfOneReplica_VerifiesWithTheKeysOfTheOther(
        int rotationDays, int overlapDays, int days, int expectedKeys)
    {
        SharedStore store = new();
        ControlTestClock clock = new(Start);
        CryptoOptions options = Options(rotationDays, overlapDays);
        Instance[] replicas = [new(store, options, clock), new(store, options, clock)];
        HashSet<string> signers = [];
        HashSet<(int Replica, string Kid)> verified = [];
        Dictionary<string, DateTimeOffset> published = [];

        for (int pass = 0; pass < days * 2; pass++)
        {
            clock.Now = Start.AddHours(pass * 12);
            _ = await replicas[pass % 2].RotateAsync();

            // Read ten minutes later, when both replicas ask the store again.
            clock.Now = clock.Now.Add(WebhookSigningKeys.RefreshInterval);

            for (int i = 0; i < 2; i++)
            {
                foreach (JsonWebKey key in await replicas[i].PublishedAsync())
                {
                    _ = published.TryAdd(key.Kid, clock.Now);
                }

                ISigner signer = await replicas[i].Keys.GetSignerAsync(CancellationToken.None);
                JsonWebKey used = Assert.Single(await replicas[1 - i].PublishedAsync(), key => key.Kid == signer.KeyId);

                // Once for each key and replica: the same key verifies the same way at the next step.
                Assert.True(!verified.Add((i, signer.KeyId)) || Verifies(used, signer.Sign(Payload)));

                if (signers.Add(signer.KeyId) && signers.Count > 1)
                {
                    Assert.True(clock.Now - published[signer.KeyId] >= TimeSpan.FromHours(23));
                }
            }
        }

        Assert.Equal(expectedKeys, signers.Count);
    }

    [Fact]
    public async Task AKeyOfTheOperator_SignsAtOnce_AndEndsTheStoredKey()
    {
        SharedStore store = new();
        Instance before = new(store);
        string derived = await before.SignerAsync();
        _ = await before.RotateAsync();

        Instance own = new(store, Options(ownKey: "own-1"), before.Clock);
        Assert.Equal("own-1", await own.SignerAsync());
        Assert.Contains(await own.PublishedAsync(), key => key.Kid == derived);

        Assert.False((await own.RotateAsync()).KeyStored);
        Assert.False((await own.RotateAsync()).KeyStored);
        own.Clock.Now = Start.AddDays(7).AddMinutes(10);
        Assert.Equal("own-1", Assert.Single(await own.PublishedAsync()).Kid);
    }

    [Fact]
    public async Task AKeyOfTheOperatorWithAStart_IsPublishedAtOnce_AndSignsFromThenOn()
    {
        CryptoOptions options = Options(ownKey: "own-1");
        options.Keys[0].NotBefore = Start.AddHours(2);
        Instance instance = new(new SharedStore(), options, new ControlTestClock(Start));
        string derived = await instance.SignerAsync();

        Assert.Equal([derived, "own-1"], (await instance.PublishedAsync()).Select(static key => key.Kid));
        Assert.NotEqual("own-1", derived);
        _ = await instance.RotateAsync();

        instance.Clock.Now = Start.AddHours(2);
        Assert.Equal("own-1", await instance.SignerAsync());
        Assert.Contains(await instance.PublishedAsync(), key => key.Kid == derived);
    }

    [Fact]
    public async Task ASecondKeyOfTheOperator_SignsWhenItIsCurrent_AndTheFirstStaysPublished()
    {
        CryptoOptions options = Options(ownKey: "own-1");
        options.Keys.Add(Options(ownKey: "own-2").Keys[0]);
        options.Keys[1].IsCurrent = true;
        Instance instance = new(new SharedStore(), options, new ControlTestClock(Start));

        Assert.Equal("own-2", await instance.SignerAsync());
        Assert.Equal(["own-2", "own-1"], (await instance.PublishedAsync()).Select(static key => key.Kid));
    }

    [Fact]
    public async Task WhileTheReplicasStartAgainWithAKeyOfTheOperator_TheOthersSignWithAKeyThatAllPublish()
    {
        SharedStore store = new();
        Instance old = new(store);
        string derived = await old.SignerAsync();
        _ = await old.RotateAsync();
        old.Clock.Now = Start.AddDays(89);
        _ = await old.RotateAsync();
        old.Clock.Now = Start.AddDays(100);
        string stored = await old.SignerAsync();
        Assert.NotEqual(derived, stored);

        // One replica has the key already, and its first pass ends the stored key.
        Instance restarted = new(store, Options(ownKey: "own-1"), old.Clock);
        _ = await restarted.RotateAsync();
        old.Clock.Now = old.Clock.Now.Add(WebhookSigningKeys.RefreshInterval);

        Assert.Equal(stored, await old.SignerAsync());
        Assert.Contains(await restarted.PublishedAsync(), key => key.Kid == stored);

        // Not for longer: the window of the stored key goes on to its end.
        old.Clock.Now = old.Clock.Now.AddHours(1);
        Assert.Equal(derived, await old.SignerAsync());
    }

    [Fact]
    public async Task WithoutTheKeyOfTheOperator_TheDerivedKeySignsForADay_AndStaysPublishedForSevenMore()
    {
        SharedStore store = new();
        Instance own = new(store, Options(ownKey: "own-1"), new ControlTestClock(Start));
        Instance instance = new(store, Options(), own.Clock);
        string derived = await instance.SignerAsync();
        _ = await instance.RotateAsync();
        _ = await own.RotateAsync();

        // The operator removes the key long after the derived one left the published set.
        instance.Clock.Now = Start.AddDays(30);
        Assert.True((await instance.RotateAsync()).KeyStored);
        Assert.Equal(derived, await instance.SignerAsync());

        instance.Clock.Now = Start.AddDays(31);
        string next = await instance.SignerAsync();
        Assert.NotEqual(derived, next);
        Assert.Equal(Start.AddDays(38), Assert.Single(await instance.PublishedAsync(), key => key.Kid == derived).NotAfter);

        instance.Clock.Now = Start.AddDays(38).AddMinutes(10);
        Assert.Equal(next, Assert.Single(await instance.PublishedAsync()).Kid);
    }

    /// <summary>
    /// The promise to a receiver, whatever the operator does with a key of their own: a key stays published for
    /// the whole overlap after its last signature.
    /// </summary>
    [Fact]
    public Task HoweverOftenAKeyOfTheOperatorComesAndGoes_AKeyStaysPublished_ForTheWholeOverlap() =>
        Gen.Int[1, 79].Array[0, 8].SampleAsync(
            async changes =>
            {
                CryptoOptions without = Options(rotationDays: 3, overlapDays: 2);
                CryptoOptions with = Options(rotationDays: 3, overlapDays: 2, ownKey: "own-1");
                SharedStore store = new();
                ControlTestClock clock = new(Start);
                Instance[] replicas = [new(store, without, clock), new(store, without, clock)];
                bool configured = false;
                Dictionary<string, DateTimeOffset> lastSignature = [];

                // Twenty days in steps of six hours.
                for (int step = 0; step < 80; step++)
                {
                    clock.Now = Start.AddHours(step * 6);

                    if (changes.Contains(step))
                    {
                        // A changed configuration starts the replicas again. They sign before the first pass.
                        configured = !configured;
                        replicas = [new(store, configured ? with : without, clock), new(store, configured ? with : without, clock)];
                        lastSignature[await replicas[0].SignerAsync()] = clock.Now;
                    }

                    _ = await replicas[step % 2].RotateAsync();
                    clock.Now = clock.Now.Add(WebhookSigningKeys.RefreshInterval);

                    foreach (Instance replica in replicas)
                    {
                        lastSignature[await replica.SignerAsync()] = clock.Now;
                        HashSet<string> published = [.. (await replica.PublishedAsync()).Select(static key => key.Kid)];

                        foreach ((string kid, DateTimeOffset signedAt) in lastSignature)
                        {
                            Assert.True(
                                kid == "own-1" || signedAt.AddDays(2) <= clock.Now || published.Contains(kid),
                                $"step {step}: {kid} signed at {signedAt:O} and is not published at {clock.Now:O}");
                        }
                    }
                }
            },
            iter: 100);

    [Fact]
    public async Task AStoredKeyWithoutItsPrivateHalf_IsNeitherUsedNorPublished_AndIsReplaced()
    {
        // A changed master secret, or a row that somebody else wrote.
        SharedStore store = new();
        SigningKeyMaterial foreign = WebhookSigningKeys.NewKey(Start.AddDays(-1));
        await store.SaveAsync(
            new SigningKeyMaterial
            {
                Kid = foreign.Kid,
                AlgorithmId = foreign.AlgorithmId,
                PublicKey = foreign.PublicKey,
                Purpose = foreign.Purpose,
                NotBefore = foreign.NotBefore,
                IsCurrent = true,
            },
            Start,
            CancellationToken.None);

        Instance instance = new(store);
        string signer = await instance.SignerAsync();

        Assert.NotEqual(foreign.Kid, signer);
        Assert.Equal(signer, Assert.Single(await instance.PublishedAsync()).Kid);

        _ = await instance.RotateAsync();
        Assert.Equal(signer, Assert.Single(await instance.StoredAsync(), key => key.IsCurrent).Kid);
    }

    [Fact]
    public async Task ACurrentKeyThatSomebodyEndedByHand_DoesNotSign_AndIsReplaced()
    {
        // An UPDATE that sets the end and forgets is_current.
        SharedStore store = new();
        SigningKeyMaterial key = WebhookSigningKeys.NewKey(Start.AddDays(-30));
        await store.SaveAsync(
            new SigningKeyMaterial
            {
                Kid = key.Kid,
                AlgorithmId = key.AlgorithmId,
                PublicKey = key.PublicKey,
                PrivateKey = key.PrivateKey,
                Purpose = key.Purpose,
                NotBefore = key.NotBefore,
                NotAfter = Start.AddSeconds(-1),
                IsCurrent = true,
            },
            Start,
            CancellationToken.None);

        Instance instance = new(store);
        string signer = await instance.SignerAsync();
        Assert.Equal(signer, Assert.Single(await instance.PublishedAsync()).Kid);
        Assert.NotEqual(key.Kid, signer);

        _ = await instance.RotateAsync();
        Assert.Equal(signer, Assert.Single(await instance.StoredAsync(), stored => stored.IsCurrent).Kid);
    }

    [Fact]
    public async Task AKeyOfTheOperator_IsPublishedBeforeTheFirstSignature()
    {
        Instance own = new(new SharedStore(), Options(ownKey: "own-1"), new ControlTestClock(Start));

        Assert.Equal("own-1", Assert.Single(await own.PublishedAsync()).Kid);
    }

    [Fact]
    public async Task WhenTheDatabaseStopsAnswering_TheKnownKeysStayInUse_AndItIsAskedAgainAfterThirtySeconds()
    {
        SharedStore store = new();
        Instance instance = new(store);
        string signer = await instance.SignerAsync();

        store.Failure = new NpgsqlException("The database does not answer.");
        int loads = store.Loads;
        instance.Clock.Now = Start.Add(WebhookSigningKeys.RefreshInterval);

        for (int second = 0; second < 29; second++)
        {
            Assert.Equal(signer, await instance.SignerAsync());
            Assert.Single(await instance.PublishedAsync());
            instance.Clock.Now = instance.Clock.Now.AddSeconds(1);
        }

        Assert.Equal(loads + 1, store.Loads);

        instance.Clock.Now = instance.Clock.Now.AddSeconds(1);
        Assert.Equal(signer, await instance.SignerAsync());
        Assert.Equal(loads + 2, store.Loads);
    }

    [Fact]
    public async Task WhileTheDatabaseIsSlow_OneCallerWaitsForIt_AndTheOthersUseTheKnownKeys()
    {
        SharedStore store = new();
        Instance instance = new(store);
        string signer = await instance.SignerAsync();

        TaskCompletionSource answer = new();
        store.Answer = answer.Task;
        instance.Clock.Now = Start.Add(WebhookSigningKeys.RefreshInterval);
        Task<string> waiting = instance.SignerAsync();

        Assert.Equal(signer, await instance.SignerAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
        Assert.False(waiting.IsCompleted);

        answer.SetResult();
        Assert.Equal(signer, await waiting);
    }

    [Fact]
    public async Task WhenTheDatabaseNeverAnswered_TheFailureIsReported_AndNoPartialSetIsPublished()
    {
        Instance instance = new(new SharedStore { Failure = new NpgsqlException("The database does not answer.") });

        _ = await Assert.ThrowsAsync<NpgsqlException>(async () => await instance.PublishedAsync());
    }

    /// <summary>
    /// Nobody asks a quiet installation for weeks. In the meantime a key that this replica does not know can have
    /// started, so its last load is no answer, neither during an outage nor while another caller asks the store.
    /// </summary>
    [Fact]
    public async Task AfterAQuietTime_KeysThatCanBeOutOfDate_AreNotPublished()
    {
        SharedStore store = new();
        Instance quiet = new(store);
        Instance other = new(store, Options(), quiet.Clock);
        _ = await quiet.PublishedAsync();
        _ = await other.RotateAsync();
        quiet.Clock.Now = Start.AddDays(89);
        _ = await other.RotateAsync();
        quiet.Clock.Now = Start.AddDays(90);
        string signer = await other.SignerAsync();

        store.Failure = new NpgsqlException("The database does not answer.");
        _ = await Assert.ThrowsAsync<NpgsqlException>(async () => await quiet.PublishedAsync());

        store.Failure = null;
        TaskCompletionSource answer = new();
        store.Answer = answer.Task;
        Task<IReadOnlyList<JsonWebKey>>[] callers = [quiet.PublishedAsync().AsTask(), quiet.PublishedAsync().AsTask()];
        answer.SetResult();

        Assert.All(await Task.WhenAll(callers), published => Assert.Contains(published, key => key.Kid == signer));
    }

    /// <summary>
    /// The worker gives up a delivery that nobody can send. A key that cannot be read now is not such a case, also
    /// when the failure is an <see cref="InvalidOperationException"/>, as from a data source that is closed.
    /// </summary>
    [Fact]
    public async Task WhenTheKeysCannotBeRead_ADeliveryIsNotGivenUp()
    {
        Instance instance = new(new SharedStore { Failure = new ObjectDisposedException("NpgsqlDataSource") });
        WebhookSecretProtector secrets = new(Microsoft.Extensions.Options.Options.Create(Options()));
        using WebhookMetrics metrics = new(meterFactory: null);
        IOptionsMonitor<WebhookOptions> webhooks = Substitute.For<IOptionsMonitor<WebhookOptions>>();
        webhooks.CurrentValue.Returns(new WebhookOptions());
        WebhookDispatcher dispatcher = new(
            Substitute.For<IHttpClientFactory>(), instance.Keys, secrets, metrics, instance.Clock, webhooks);

        _ = await Assert.ThrowsAsync<ObjectDisposedException>(() => dispatcher.SendAsync(
            "https://example.com/hook",
            secrets.Protect(WebhookSecretProtector.NewSecret()),
            WebhookEventTypes.Test,
            "{}",
            TestContext.Current.CancellationToken));
    }

    private static CryptoOptions Options(int rotationDays = 90, int overlapDays = 7, string? ownKey = null)
    {
        CryptoOptions options = new()
        {
            MasterSecret = MasterSecret,
            KeyRotationDays = rotationDays,
            KeyOverlapDays = overlapDays,
        };

        if (ownKey is not null)
        {
            options.Keys.Add(new SigningKeyOptions
            {
                Kid = ownKey,
                Algorithm = SignatureAlgorithms.Ed25519,
                PrivateKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(Ed25519Signer.PrivateKeySize)),
                Purpose = SigningKeyPurposes.Webhook,
            });
        }

        return options;
    }

    /// <summary>Checks a signature with nothing but the published key, as a receiver does.</summary>
    private static bool Verifies(JsonWebKey key, byte[] signature) =>
        SigningKeyFactory.CreateVerificationKey(new SigningKeyMaterial
        {
            Kid = key.Kid,
            AlgorithmId = key.Alg,
            PublicKey = Base64Url.DecodeFromChars(key.X!),
        }).Verify(Payload, signature);

    /// <summary>One control plane process over a store that it can share with others.</summary>
    private sealed class Instance(SharedStore store, CryptoOptions options, ControlTestClock clock)
    {
        internal Instance(SharedStore store)
            : this(store, Options(), new ControlTestClock(Start))
        {
        }

        internal ControlTestClock Clock { get; } = clock;

        internal WebhookSigningKeys Keys { get; } = new(
            store,
            Microsoft.Extensions.Options.Options.Create(options),
            clock,
            NullLogger<WebhookSigningKeys>.Instance);

        internal Task<KeyRotationResult> RotateAsync() => new WebhookKeyRotation(
            store,
            Keys,
            Microsoft.Extensions.Options.Options.Create(options),
            Clock,
            NullLogger<WebhookKeyRotation>.Instance).RunAsync(CancellationToken.None);

        internal async Task<string> SignerAsync() => (await Keys.GetSignerAsync(CancellationToken.None)).KeyId;

        internal ValueTask<IReadOnlyList<JsonWebKey>> PublishedAsync() =>
            Keys.GetKeysAsync(Clock.Now, CancellationToken.None);

        internal ValueTask<IReadOnlyList<SigningKeyMaterial>> StoredAsync() =>
            store.LoadAsync(SigningKeyPurposes.Webhook, CancellationToken.None);
    }

    /// <summary>The in-memory store of the product, with an outage.</summary>
    private sealed class SharedStore : ISigningKeyStore
    {
        private readonly ConfigurationSigningKeyStore _keys = new(
            Microsoft.Extensions.Options.Options.Create(new CryptoOptions()),
            NullLogger<ConfigurationSigningKeyStore>.Instance);

        internal Exception? Failure { get; set; }

        /// <summary>Completes when the database answers.</summary>
        internal Task Answer { get; set; } = Task.CompletedTask;

        internal int Loads { get; private set; }

        public async ValueTask<IReadOnlyList<SigningKeyMaterial>> LoadAsync(string purpose, CancellationToken ct)
        {
            Loads++;
            await Answer;

            return Failure is null ? await _keys.LoadAsync(purpose, ct) : throw Failure;
        }

        public ValueTask SaveAsync(SigningKeyMaterial material, DateTimeOffset replacedNotAfter, CancellationToken ct) =>
            _keys.SaveAsync(material, replacedNotAfter, ct);

        public ValueTask RetireAsync(string kid, DateTimeOffset notAfter, CancellationToken ct) =>
            _keys.RetireAsync(kid, notAfter, ct);
    }
}
