using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Webhooks;
using Kyberware.Crypto;
using Kyberware.Domain.Crypto;

using Microsoft.Extensions.DependencyInjection;

using Npgsql;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The webhook signing keys in the <c>signing_keys</c> table: what a row holds, what a replacement does to
/// it, and what two control planes over one database publish and sign with.
/// </summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The hosts are disposed with the test by KyberwareIntegrationTest.")]
public sealed class SigningKeyRotationTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    /// <summary>Whole seconds, because PostgreSQL keeps microseconds and .NET counts in tenths of one.</summary>
    private static readonly DateTimeOffset Start = new(2026, 12, 25, 0, 0, 0, TimeSpan.Zero);

    /// <summary>The private key of the operator, the same in each host that has it.</summary>
    private static readonly string OwnPrivateKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    [RequiresDockerFact]
    public async Task AStoredKey_IsEncrypted_AndComesBackWithItsPrivateHalf()
    {
        ISigningKeyStore store = Store(StartControl());
        SigningKeyMaterial key = WebhookSigningKeys.NewKey(Start);

        await store.SaveAsync(key, Start, Ct);

        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM signing_keys WHERE position($1 in private_key_encrypted) > 0",
                [key.PrivateKey],
                Ct));

        SigningKeyMaterial loaded = Assert.Single(await store.LoadAsync(SigningKeyPurposes.Webhook, Ct));
        Assert.Equal(key.Kid, loaded.Kid);
        Assert.Equal(key.PrivateKey, loaded.PrivateKey);
        Assert.Equal(key.PublicKey, loaded.PublicKey);
        Assert.Equal(Start, loaded.NotBefore);
        Assert.True(loaded.IsCurrent);
    }

    [RequiresDockerFact]
    public async Task ANewKey_EndsTheKeyBefore_AndARefusedOneLeavesItAlone()
    {
        ISigningKeyStore store = Store(StartControl());
        SigningKeyMaterial first = WebhookSigningKeys.NewKey(Start);
        await store.SaveAsync(first, Start, Ct);

        await using (await WriteFault.RefuseInsertsAsync(Database.DataSource, "signing_keys", "true", Ct))
        {
            _ = await Assert.ThrowsAsync<PostgresException>(
                async () => await store.SaveAsync(WebhookSigningKeys.NewKey(Start.AddDays(90)), Start.AddDays(97), Ct));
        }

        SigningKeyMaterial untouched = Assert.Single(await store.LoadAsync(SigningKeyPurposes.Webhook, Ct));
        Assert.True(untouched.IsCurrent);
        Assert.Null(untouched.NotAfter);

        SigningKeyMaterial second = WebhookSigningKeys.NewKey(Start.AddDays(90));
        await store.SaveAsync(second, Start.AddDays(97), Ct);

        IReadOnlyList<SigningKeyMaterial> keys = await store.LoadAsync(SigningKeyPurposes.Webhook, Ct);
        Assert.Equal(second.Kid, Assert.Single(keys, key => key.IsCurrent).Kid);
        Assert.Equal(Start.AddDays(97), Assert.Single(keys, key => key.Kid == first.Kid).NotAfter);
    }

    [RequiresDockerFact]
    public async Task ThePrivateHalfOfAKeyThatEnded_IsRemovedWithTheNextKey()
    {
        MovableClock clock = new(Start);
        ISigningKeyStore store = Store(StartControl(clock));
        SigningKeyMaterial first = WebhookSigningKeys.NewKey(Start);

        await store.SaveAsync(first, Start, Ct);
        await store.SaveAsync(WebhookSigningKeys.NewKey(Start.AddDays(90)), Start.AddDays(97), Ct);
        Assert.All(await store.LoadAsync(SigningKeyPurposes.Webhook, Ct), key => Assert.NotEmpty(key.PrivateKey));

        clock.Now = Start.AddDays(179);
        await store.SaveAsync(WebhookSigningKeys.NewKey(Start.AddDays(180)), Start.AddDays(187), Ct);

        IReadOnlyList<SigningKeyMaterial> keys = await store.LoadAsync(SigningKeyPurposes.Webhook, Ct);
        Assert.Equal(3, keys.Count);
        Assert.Equal(first.Kid, Assert.Single(keys, key => key.PrivateKey.Length == 0).Kid);
    }

    [RequiresDockerFact]
    public async Task ASymmetricKey_IsRefused_BecauseItsRowWouldHoldTheSecret()
    {
        SigningKeyMaterial symmetric = SigningKeyFactory.Generate(
            SignatureAlgorithms.Hs256, SigningKeyPurposes.Token, Start, notAfter: null);

        _ = await Assert.ThrowsAsync<ArgumentException>(
            async () => await Store(StartControl()).SaveAsync(symmetric, Start, Ct));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM signing_keys", cancellationToken: Ct));
    }

    [RequiresDockerTheory]
    [InlineData(0)]
    [InlineData(89)]
    public async Task PassesAtTheSameTime_LeaveOneCurrentKey(int day)
    {
        MovableClock clock = new(Start);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(clock);

        if (day > 0)
        {
            _ = await Rotation(host).RunAsync(Ct);
            clock.Now = Start.AddDays(day);
        }

        // The leader lock keeps this from happening. The unique indexes answer for the case that its connection broke.
        await Task.WhenAll(Enumerable.Range(0, 8).Select(async pass =>
        {
            try
            {
                _ = await Rotation(host).RunAsync(Ct);
            }
            catch (PostgresException refused) when (refused.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                Assert.StartsWith("uq_signing_keys_", refused.ConstraintName, StringComparison.Ordinal);
            }
        }));

        IReadOnlyList<SigningKeyMaterial> keys = await Store(host).LoadAsync(SigningKeyPurposes.Webhook, Ct);
        _ = Assert.Single(keys, key => key.IsCurrent);
        Assert.All(keys.Where(key => !key.IsCurrent), key => Assert.NotNull(key.NotAfter));
    }

    [RequiresDockerFact]
    public async Task AReplicaThatNeverSigns_PublishesANewKey_BeforeAnotherOneSignsWithIt()
    {
        MovableClock clock = new(Start);
        KyberwareTestHost<KyberwareControlOptions> signing = StartControl(clock);
        KyberwareTestHost<KyberwareControlOptions> publishing = StartControl(clock);
        using HttpClient client = publishing.CreateDirectClient();

        _ = await Rotation(signing).RunAsync(Ct);
        string first = await SignerAsync(signing);
        Assert.Equal([first], await WebhookKeysAsync(client));

        clock.Now = Start.AddDays(89);
        Assert.True((await Rotation(signing).RunAsync(Ct)).KeyStored);

        clock.Now = clock.Now.AddMinutes(10);
        string next = Assert.Single(await WebhookKeysAsync(client), kid => kid != first);
        Assert.Equal(first, await SignerAsync(signing));

        clock.Now = Start.AddDays(90);
        Assert.Equal(next, await SignerAsync(signing));
        Assert.Contains(first, await WebhookKeysAsync(client));

        clock.Now = Start.AddDays(97).AddMinutes(10);
        Assert.Equal([next], await WebhookKeysAsync(client));
    }

    [RequiresDockerFact]
    public async Task AfterAKeyOfTheOperator_TheDerivedKeySignsForADay_AlsoWhenThePassBeforeStoppedHalfway()
    {
        MovableClock clock = new(Start);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(clock);
        KyberwareTestHost<KyberwareControlOptions> withOwnKey = StartControl(clock, WithOwnKey);

        _ = await Rotation(host).RunAsync(Ct);
        string derived = await SignerAsync(host);
        _ = await Rotation(withOwnKey).RunAsync(Ct);
        Assert.Equal("own-1", await SignerAsync(withOwnKey));
        SigningKeyMaterial ended = Assert.Single(await Store(host).LoadAsync(SigningKeyPurposes.Webhook, Ct));
        Assert.Equal((derived, Start.AddDays(7), false), (ended.Kid, ended.NotAfter, ended.IsCurrent));

        clock.Now = Start.AddDays(30).AddHours(-1);

        await using (await WriteFault.RefuseInsertsAsync(
            Database.DataSource, "signing_keys", "NEW.private_key_encrypted IS NOT NULL", Ct))
        {
            _ = await Assert.ThrowsAsync<PostgresException>(async () => await Rotation(host).RunAsync(Ct));
        }

        clock.Now = Start.AddDays(30);
        Assert.True((await Rotation(host).RunAsync(Ct)).KeyStored);

        using HttpClient client = host.CreateDirectClient();
        string next = Assert.Single(await WebhookKeysAsync(client), kid => kid != derived);
        Assert.Equal(derived, await SignerAsync(host));

        clock.Now = Start.AddDays(31);
        Assert.Equal(next, await SignerAsync(host));
        Assert.Contains(derived, await WebhookKeysAsync(client));

        clock.Now = Start.AddDays(38).AddMinutes(10);
        Assert.Equal([next], await WebhookKeysAsync(client));
    }

    /// <summary>
    /// The way back to the rotation in README.md: the operator gives their key an end. While the replicas start
    /// again one after the other, only one of them knows this end.
    /// </summary>
    [RequiresDockerFact]
    public async Task AKeyOfTheOperatorWithAnEnd_IsFollowedByAStoredKey_ThatEachReplicaPublishesBefore()
    {
        MovableClock clock = new(Start);
        KyberwareTestHost<KyberwareControlOptions> before = StartControl(clock, WithOwnKey);
        KyberwareTestHost<KyberwareControlOptions> first = StartControl(clock, WithAnEnd);
        using HttpClient beforeClient = before.CreateDirectClient();
        using HttpClient firstClient = first.CreateDirectClient();

        Assert.Equal(("own-1", "own-1"), (await SignerAsync(before), await SignerAsync(first)));
        Assert.Equal(["own-1"], await WebhookKeysAsync(beforeClient));
        Assert.Equal(["own-1"], await WebhookKeysAsync(firstClient));

        KyberwareTestHost<KyberwareControlOptions> second = StartControl(clock, WithAnEnd);
        using HttpClient secondClient = second.CreateDirectClient();

        clock.Now = Start.AddDays(28).AddHours(1);
        Assert.True((await Rotation(first).RunAsync(Ct)).KeyStored);
        Assert.False((await Rotation(second).RunAsync(Ct)).KeyStored);
        string next = Assert.Single(await WebhookKeysAsync(secondClient), kid => kid != "own-1");
        Assert.Equal("own-1", await SignerAsync(first));

        clock.Now = Start.AddDays(30).AddMinutes(1);
        Assert.Equal(next, await SignerAsync(first));
        Assert.Contains("own-1", await WebhookKeysAsync(secondClient));

        clock.Now = Start.AddDays(37).AddMinutes(-1);
        Assert.Contains("own-1", await WebhookKeysAsync(secondClient));

        clock.Now = Start.AddDays(37).AddMinutes(1);
        Assert.Equal([next], await WebhookKeysAsync(secondClient));

        static void WithAnEnd(Dictionary<string, string?> settings)
        {
            WithOwnKey(settings);
            settings["Kyberware:Crypto:Keys:0:NotAfter"] = "2027-01-24T00:00:00Z";
        }
    }

    /// <summary>
    /// The steps of README.md, "If a signing key leaks", with the statement that it names. The first key of an
    /// installation is the derived one. README.md says not to set a start for the key that replaces it, but an
    /// operator who does so must not get the leaked key back.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData(1, 0)]
    [InlineData(1, 20)]
    [InlineData(91, 0)]
    public async Task AfterALeak_TheStepsOfTheReadme_RemoveTheLeakedKeyFromThePublishedSet(int day, int minutesToTheStart)
    {
        // The statement takes the time from PostgreSQL, so the days of this test start now.
        DateTimeOffset start = DateTimeOffset.UtcNow;
        MovableClock clock = new(start);
        KyberwareTestHost<KyberwareControlOptions> before = StartControl(clock);
        _ = await Rotation(before).RunAsync(Ct);

        if (day > 89)
        {
            clock.Now = start.AddDays(89);
            _ = await Rotation(before).RunAsync(Ct);
        }

        clock.Now = start.AddDays(day);
        string leaked = await SignerAsync(before);
        DateTimeOffset ownStart = clock.Now.AddMinutes(minutesToTheStart);

        KyberwareTestHost<KyberwareControlOptions> after = StartControl(clock, settings =>
        {
            WithOwnKey(settings);

            if (minutesToTheStart > 0)
            {
                settings["Kyberware:Crypto:Keys:0:NotBefore"] = ownStart.ToString("O", CultureInfo.InvariantCulture);
            }
        });
        using HttpClient client = after.CreateDirectClient();
        _ = await Rotation(after).RunAsync(Ct);
        Assert.Contains(leaked, await WebhookKeysAsync(client));

        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE signing_keys SET is_current = false, not_after = now() WHERE purpose = 'webhook'",
            cancellationToken: Ct);

        // The next replica starts, and its first pass runs after the statement.
        clock.Now = clock.Now.AddMinutes(1);
        _ = await Rotation(after).RunAsync(Ct);

        clock.Now = ownStart.AddMinutes(11);
        Assert.Equal(["own-1"], await WebhookKeysAsync(client));
        Assert.Equal("own-1", await SignerAsync(after));

        _ = await Rotation(after).RunAsync(Ct);
        clock.Now = clock.Now.AddMinutes(11);
        Assert.Equal(["own-1"], await WebhookKeysAsync(client));
    }

    [RequiresDockerFact]
    public async Task AKeyThatDoesNotOpenWithTheMasterSecret_IsNotPublished_AndThePassReplacesIt()
    {
        // Somebody can write to the table, but does not have the master secret.
        SigningKeyMaterial forged = WebhookSigningKeys.NewKey(Start);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            INSERT INTO signing_keys (kid, algorithm, public_key, private_key_encrypted, purpose, not_before, is_current)
            VALUES ($1, 'Ed25519', $2, $3, 'webhook', now() - interval '1 day', true)
            """,
            [forged.Kid, forged.PublicKey, (byte[])[1, .. new byte[60]]],
            Ct);

        // The master secret of the installation was another one before.
        SigningKeyMaterial before = WebhookSigningKeys.NewKey(DateTimeOffset.UtcNow.AddDays(-1));
        await Store(StartControl(settings => settings["Kyberware:Crypto:MasterSecret"] = "the-master-secret-of-the-time-before-0123456789"))
            .SaveAsync(before, DateTimeOffset.UtcNow.AddDays(7), Ct);

        KyberwareTestHost<KyberwareControlOptions> host = StartControl();
        using HttpClient client = host.CreateDirectClient();
        string signer = await SignerAsync(host);

        Assert.Equal([signer], await WebhookKeysAsync(client));
        Assert.DoesNotContain(signer, (string[])[forged.Kid, before.Kid]);

        _ = await Rotation(host).RunAsync(Ct);
        IReadOnlyList<SigningKeyMaterial> keys = await Store(host).LoadAsync(SigningKeyPurposes.Webhook, Ct);
        Assert.Equal(signer, Assert.Single(keys, key => key.IsCurrent).Kid);
        Assert.All(keys, key => Assert.Empty(key.PrivateKey));
    }

    /// <summary>
    /// With another public key in the row, a signature of somebody else would verify under a real <c>kid</c>.
    /// </summary>
    [RequiresDockerFact]
    public async Task APublicKeyThatSomebodyWroteIntoARow_IsNotPublished()
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartControl();
        SigningKeyMaterial key = WebhookSigningKeys.NewKey(DateTimeOffset.UtcNow.AddDays(-1));
        await Store(host).SaveAsync(key, DateTimeOffset.UtcNow, Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE signing_keys SET public_key = $1",
            [WebhookSigningKeys.NewKey(DateTimeOffset.UtcNow).PublicKey],
            Ct);

        using HttpClient client = host.CreateDirectClient();
        using JsonDocument jwks = JsonDocument.Parse(await client.GetStringAsync("/.well-known/jwks.json", Ct));
        JsonElement published = Assert.Single(
            jwks.RootElement.GetProperty("keys").EnumerateArray(),
            published => published.GetProperty("kid").GetString() == key.Kid);

        Assert.Equal(Base64Url.EncodeToString(key.PublicKey), published.GetProperty("x").GetString());
    }

    [RequiresDockerFact]
    public async Task ARowThatNamesAnotherAlgorithm_IsNotPublished_AndTheOthersStay()
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartControl();
        SigningKeyMaterial key = WebhookSigningKeys.NewKey(DateTimeOffset.UtcNow.AddDays(-1));
        await Store(host).SaveAsync(key, DateTimeOffset.UtcNow, Ct);
        SigningKeyMaterial changed = WebhookSigningKeys.NewKey(DateTimeOffset.UtcNow.AddDays(-1));
        await Store(host).SaveAsync(changed, DateTimeOffset.UtcNow.AddDays(7), Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE signing_keys SET algorithm = 'Ed25519+MLDSA65' WHERE kid = $1",
            [changed.Kid],
            Ct);

        using HttpClient client = host.CreateDirectClient();
        IReadOnlyList<string> published = await WebhookKeysAsync(client);

        Assert.Contains(key.Kid, published);
        Assert.DoesNotContain(changed.Kid, published);
    }

    /// <summary>No code writes such a row today. The keys of this store belong to the instance.</summary>
    [RequiresDockerFact]
    public async Task AKeyOfATenant_IsNotLoaded()
    {
        ISigningKeyStore store = Store(StartControl());
        await store.SaveAsync(WebhookSigningKeys.NewKey(Start), Start, Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource, "UPDATE signing_keys SET tenant_id = gen_random_uuid()", cancellationToken: Ct);

        Assert.Empty(await store.LoadAsync(SigningKeyPurposes.Webhook, Ct));
    }

    /// <summary>
    /// A statement that sets the end and forgets <c>is_current</c>. The next pass changes this row, and the end must
    /// stay as it is.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AKeyThatTheOperatorEndedByHand_IsNotPublishedAgain(bool withOwnKey)
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(withOwnKey ? WithOwnKey : null);
        SigningKeyMaterial ended = WebhookSigningKeys.NewKey(DateTimeOffset.UtcNow.AddDays(-1));
        await Store(host).SaveAsync(ended, DateTimeOffset.UtcNow, Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE signing_keys SET not_after = now() - interval '1 second'",
            cancellationToken: Ct);

        _ = await Rotation(host).RunAsync(Ct);

        SigningKeyMaterial row = Assert.Single(
            await Store(host).LoadAsync(SigningKeyPurposes.Webhook, Ct), key => key.Kid == ended.Kid);
        Assert.False(row.IsCurrent);
        Assert.True(row.NotAfter < DateTimeOffset.UtcNow);

        using HttpClient client = host.CreateDirectClient();
        Assert.DoesNotContain(ended.Kid, await WebhookKeysAsync(client));
    }

    [RequiresDockerFact]
    public async Task TheWorker_WritesTheRowOfTheDerivedKey_SoonAfterTheStart()
    {
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(settings =>
            KyberwareTestSettings.RunOnly(settings, "KeyRotation"));
        string signer = await SignerAsync(host);

        await Eventually.TrueAsync(
            async () => await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM signing_keys WHERE kid = $1 AND is_current AND private_key_encrypted IS NULL",
                [signer],
                Ct) == 1,
            "the key rotation worker to write the row of the derived key",
            Ct);
    }

    /// <summary>The variables that README.md names for a key of the operator.</summary>
    private static void WithOwnKey(Dictionary<string, string?> settings)
    {
        settings["Kyberware:Crypto:Keys:0:Kid"] = "own-1";
        settings["Kyberware:Crypto:Keys:0:Algorithm"] = "Ed25519";
        settings["Kyberware:Crypto:Keys:0:PrivateKey"] = OwnPrivateKey;
        settings["Kyberware:Crypto:Keys:0:Purpose"] = "webhook";
    }

    private static ISigningKeyStore Store(KyberwareTestHost<KyberwareControlOptions> host) =>
        host.Services.GetRequiredService<ISigningKeyStore>();

    private static WebhookKeyRotation Rotation(KyberwareTestHost<KyberwareControlOptions> host) =>
        host.Services.GetRequiredService<WebhookKeyRotation>();

    private static async Task<string> SignerAsync(KyberwareTestHost<KyberwareControlOptions> host) =>
        (await host.Services.GetRequiredService<WebhookSigningKeys>().GetSignerAsync(Ct)).KeyId;

    /// <summary>The published webhook keys, as a receiver reads them: those of Kyberware and the operator's own.</summary>
    private static async Task<IReadOnlyList<string>> WebhookKeysAsync(HttpClient client)
    {
        using JsonDocument jwks = JsonDocument.Parse(await client.GetStringAsync("/.well-known/jwks.json", Ct));

        return [.. jwks.RootElement.GetProperty("keys").EnumerateArray()
            .Select(key => key.GetProperty("kid").GetString()!)
            .Where(kid => kid.StartsWith("whk-", StringComparison.Ordinal) || kid == "own-1")];
    }

    private KyberwareTestHost<KyberwareControlOptions> StartControl(
        MovableClock clock,
        Action<Dictionary<string, string?>>? configure = null) =>
        StartControl(configure, replaceServices: services => services.AddSingleton<TimeProvider>(clock));
}
