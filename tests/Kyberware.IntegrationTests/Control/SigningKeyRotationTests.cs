using System.Diagnostics.CodeAnalysis;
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
    public async Task AfterAKeyOfTheOperator_TheDerivedKeySignsForADay_AndItsRowStartsAgain()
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

    /// <summary>The steps of README.md, "If a signing key leaks", with the statement that it names.</summary>
    [RequiresDockerFact]
    public async Task AfterALeak_TheStepsOfTheReadme_RemoveTheLeakedKeyFromThePublishedSet()
    {
        // The statement takes the time from PostgreSQL, so the days of this test start now.
        DateTimeOffset start = DateTimeOffset.UtcNow;
        MovableClock clock = new(start);
        KyberwareTestHost<KyberwareControlOptions> before = StartControl(clock);
        _ = await Rotation(before).RunAsync(Ct);
        clock.Now = start.AddDays(89);
        _ = await Rotation(before).RunAsync(Ct);
        clock.Now = start.AddDays(91);
        string leaked = await SignerAsync(before);

        KyberwareTestHost<KyberwareControlOptions> after = StartControl(clock, WithOwnKey);
        using HttpClient client = after.CreateDirectClient();
        _ = await Rotation(after).RunAsync(Ct);
        Assert.Equal("own-1", await SignerAsync(after));
        Assert.Contains(leaked, await WebhookKeysAsync(client));

        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE signing_keys SET is_current = false, not_after = now() WHERE purpose = 'webhook'",
            cancellationToken: Ct);

        clock.Now = clock.Now.AddMinutes(10);
        Assert.Empty(await WebhookKeysAsync(client));
        Assert.Equal("own-1", await SignerAsync(after));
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
        settings["Kyberware:Crypto:Keys:0:PrivateKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        settings["Kyberware:Crypto:Keys:0:Purpose"] = "webhook";
    }

    private static ISigningKeyStore Store(KyberwareTestHost<KyberwareControlOptions> host) =>
        host.Services.GetRequiredService<ISigningKeyStore>();

    private static WebhookKeyRotation Rotation(KyberwareTestHost<KyberwareControlOptions> host) =>
        host.Services.GetRequiredService<WebhookKeyRotation>();

    private static async Task<string> SignerAsync(KyberwareTestHost<KyberwareControlOptions> host) =>
        (await host.Services.GetRequiredService<WebhookSigningKeys>().GetSignerAsync(Ct)).KeyId;

    /// <summary>The published webhook keys, as a receiver reads them.</summary>
    private static async Task<IReadOnlyList<string>> WebhookKeysAsync(HttpClient client)
    {
        using JsonDocument jwks = JsonDocument.Parse(await client.GetStringAsync("/.well-known/jwks.json", Ct));

        return [.. jwks.RootElement.GetProperty("keys").EnumerateArray()
            .Select(key => key.GetProperty("kid").GetString()!)
            .Where(kid => kid.StartsWith("whk-", StringComparison.Ordinal))];
    }

    private KyberwareTestHost<KyberwareControlOptions> StartControl(
        MovableClock clock,
        Action<Dictionary<string, string?>>? configure = null) =>
        StartControl(configure, replaceServices: services => services.AddSingleton<TimeProvider>(clock));
}
