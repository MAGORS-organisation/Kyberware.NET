using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net;
using System.Text.Json;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Attribution;
using Kyberware.Control.Identity;
using Kyberware.Domain.Attribution;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Crypto;
using Kyberware.Domain.Entities;
using Kyberware.Persistence.Repositories;

using Microsoft.Extensions.DependencyInjection;

using Npgsql;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// Issuing a claim code through <c>POST /api/v1/claim-codes</c>, and redeeming it through <c>POST /v1/resolve</c>, against a
/// real PostgreSQL.
/// </summary>
/// <remarks>
/// <para>
/// A claim code is single use, so spending it is a state change, and it belongs to the transaction of
/// the decision it was presented for: the attribution it buys, or the refusal when the click is
/// already credited. Spent on its own, the code would be lost to a failure between the two writes, and
/// the user would be told that a code which bought nothing has already been redeemed.
/// </para>
/// <para>
/// The races are made, not hoped for: a second connection holds the competing row in an open
/// transaction, the test waits until the server reports the request as blocked on it, and only then
/// commits.
/// </para>
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at "
                    + "the end of the test.")]
public sealed class ClaimCodeRedemptionTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const string ClaimCodesPath = "/api/v1/claim-codes";

    private const string ConsentGranted =
        "\"consent\": { \"analytics\": true, \"attribution\": true, \"ts\": \"2026-09-01T10:00:00Z\" }";

    /// <summary>The route stores a code, so a key that may only read is not enough.</summary>
    [RequiresDockerTheory]
    [InlineData(KyberwareRoles.Viewer, new string[0], HttpStatusCode.Forbidden)]
    [InlineData(KyberwareRoles.Editor, new string[0], HttpStatusCode.Created)]
    [InlineData(KyberwareRoles.Owner, new[] { KyberwareScopes.LinksRead }, HttpStatusCode.Forbidden)]
    [InlineData(KyberwareRoles.Owner, new[] { KyberwareScopes.LinksWrite }, HttpStatusCode.Created)]
    public async Task Issue_NeedsTheRightToWriteLinks(string role, string[] scopes, HttpStatusCode expected)
    {
        Fixture fixture = await SeedAsync();
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, fixture.TenantId, role, Ct);
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE api_keys SET scopes = $1 WHERE role = $2", [scopes, role], Ct);

        using HttpResponseMessage response = await key.PostRawAsync(
            fixture.Client, ClaimCodesPath, $$"""{"click_id": "{{await MintClickAsync(fixture)}}"}""", Ct);

        Assert.Equal(expected, response.StatusCode);
        Assert.Equal(expected == HttpStatusCode.Created ? 1L : 0L, await ClaimCodesAsync());
    }

    [RequiresDockerFact]
    public async Task Issue_WithAnSdkKey_IsRefused()
    {
        // Each person can read the SDK key of an app. With it, somebody could make codes for the clicks of other people.
        Fixture fixture = await SeedAsync();
        string body = $$"""{"click_id": "{{await MintClickAsync(fixture)}}"}""";

        using HttpResponseMessage response = await fixture.SdkKey.PostRawAsync(fixture.Client, ClaimCodesPath, body, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0L, await ClaimCodesAsync());
    }

    /// <summary>The body follows the rules of the management API, and not the ones of the SDK routes.</summary>
    [RequiresDockerTheory]
    [InlineData("""{"click_id": "click-1", "link": "1"}""", "link")]
    [InlineData("""{"click_id": "click-1", "click_id": "click-2"}""", "click_id")]
    [InlineData("""{"click_id": "click-1", "link_id": 1}""", "link_id")]
    [InlineData("""{"click_id": "click-1", "link_id": "campaign"}""", "link_id")]
    [InlineData("""{"click_id": "click-1", "link_id": " +1 "}""", "link_id")]
    [InlineData("""{"click_id": " "}""", "click_id")]
    [InlineData("""{"click_id": "click-1"}""", "click_id")]
    [InlineData("""{"click_id": "click-1", "link_id": "1"}""", "click_id")]
    [InlineData("""{"link_id": "1"}""", "click_id")]
    public async Task Issue_WithAWrongBody_NamesTheMember(string body, string member)
    {
        Fixture fixture = await SeedAsync();

        using HttpResponseMessage response = await fixture.ServerKey.PostRawAsync(fixture.Client, ClaimCodesPath, body, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.ValidationFailed, problem.RootElement.GetProperty("type").GetString());
        Assert.Equal(member, Assert.Single(problem.RootElement.GetProperty("errors").EnumerateObject()).Name);
        Assert.Equal(0L, await ClaimCodesAsync());
    }

    [RequiresDockerFact]
    public async Task Issue_HasALimitOfItsOwn_ForAllKeysOfATenant()
    {
        Fixture fixture = await SeedAsync(settings =>
        {
            settings["Kyberware:RateLimits:ClaimCodeIssuePermitLimit"] = "2";
            settings["Kyberware:RateLimits:ClaimCodeIssueWindowSeconds"] = "3600";
        });
        ControlCredentials second = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, fixture.TenantId, KyberwareRoles.Owner, Ct);
        Guid otherTenant = await TestSeed.TenantAsync(Database, "claim-codes-other", "full", Ct);
        ControlCredentials other = await ControlCredentials.IssueApiKeyAsync(fixture.Host, Database, otherTenant, KyberwareRoles.Editor, Ct);
        string clickOfNobody = fixture.Host.Services.GetRequiredService<IClickIdCodec>().New(DateTimeOffset.UtcNow);

        _ = await IssueCodeAsync(fixture, await MintClickAsync(fixture));
        _ = await IssueCodeAsync(fixture, await MintClickAsync(fixture));
        using HttpResponseMessage refused = await second.PostRawAsync(
            fixture.Client, ClaimCodesPath, $$"""{"click_id": "{{await MintClickAsync(fixture)}}"}""", Ct);
        using HttpResponseMessage permitted = await other.PostRawAsync(
            fixture.Client, ClaimCodesPath, $$"""{"click_id": "{{clickOfNobody}}"}""", Ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.True(refused.Headers.RetryAfter?.Delta > TimeSpan.Zero);
        using JsonDocument problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.RateLimited, problem.RootElement.GetProperty("type").GetString());
        Assert.Equal(HttpStatusCode.Created, permitted.StatusCode);
        Assert.Equal(3L, await ClaimCodesAsync());
    }

    [RequiresDockerFact]
    public async Task Redeem_AValidCode_CreditsTheClickAndSpendsTheCode()
    {
        Fixture fixture = await SeedAsync();
        string clickId = await MintClickAsync(fixture);
        string code = await IssueCodeAsync(fixture, clickId);

        Answer answer = await RedeemAsync(fixture, "install-1", code);

        Assert.Equal(new Answer(Matched: true, MatchTypeNames.ClaimCode, clickId), answer);
        Assert.Equal(MatchTypeNames.ClaimCode + "|" + clickId, await DecisionAsync("install-1"));
        Assert.True(await IsSpentAsync());
        Assert.Equal(1L, await AnnouncementsAsync(fixture));

        // Single use: the next installation is told so, instead of a silent "none".
        using HttpResponseMessage again = await PostRedemptionAsync(fixture, "install-2", code);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        using JsonDocument problem = JsonDocument.Parse(await again.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.ClaimCodeInvalid, problem.RootElement.GetProperty("type").GetString());
        Assert.Equal("consumed", problem.RootElement.GetProperty("reason").GetString());
    }

    [RequiresDockerFact]
    public async Task Redeem_AValidCode_IsCountedAsRedeemedOnce()
    {
        Fixture fixture = await SeedAsync();
        string code = await IssueCodeAsync(fixture, await MintClickAsync(fixture));

        using ClaimCodeOutcomes outcomes = new(fixture.Host.Services);
        _ = await RedeemAsync(fixture, "install-1", code);

        Assert.Equal(["redeemed"], outcomes.Seen);
    }

    [RequiresDockerFact]
    public async Task Redeem_WhenTheEventCannotBeStored_LeavesTheCodeUnspent()
    {
        Fixture fixture = await SeedAsync();
        string clickId = await MintClickAsync(fixture);
        string code = await IssueCodeAsync(fixture, clickId);

        await using (await OutboxRefusal.BeginAsync(Database.DataSource, fixture.SubscriptionId, Ct))
        {
            using HttpResponseMessage failed = await PostRedemptionAsync(fixture, "install-1", code);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        }

        Assert.Null(await DecisionAsync("install-1"));
        Assert.False(await IsSpentAsync());

        // Nothing was lost, so the same code still works once the database does.
        Assert.Equal(
            new Answer(Matched: true, MatchTypeNames.ClaimCode, clickId),
            await RedeemAsync(fixture, "install-1", code));
    }

    [RequiresDockerFact]
    public async Task Redeem_ForAClickAlreadyCredited_SpendsTheCodeAndRecordsTheRefusal()
    {
        Fixture fixture = await SeedAsync();
        string clickId = await MintClickAsync(fixture);
        string code = await IssueCodeAsync(fixture, clickId);
        await CreditAsync(fixture, clickId, "install-1");

        Answer answer = await RedeemAsync(fixture, "install-2", code);

        Assert.Equal(new Answer(Matched: false, MatchTypeNames.None, ClickId: null), answer);
        Assert.Equal(AttributionReasons.ClickAlreadyClaimed, await ReasonAsync("install-2"));

        // Spent although it bought nothing: left open it could only still be guessed.
        Assert.True(await IsSpentAsync());
    }

    [RequiresDockerFact]
    public async Task Redeem_WhenTheRefusalCannotBeStored_LeavesTheCodeUnspent()
    {
        Fixture fixture = await SeedAsync();
        string clickId = await MintClickAsync(fixture);
        string code = await IssueCodeAsync(fixture, clickId);
        await CreditAsync(fixture, clickId, "install-1");

        await using (await WriteFault.RefuseInsertsAsync(Database.DataSource, "attributions", "NEW.match_type = 'none'", Ct))
        {
            using HttpResponseMessage failed = await PostRedemptionAsync(fixture, "install-2", code);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        }

        // The refusal and the spend are one decision. Without its record the code stays as it was,
        // and the retry is answered with the refusal instead of "already redeemed".
        Assert.False(await IsSpentAsync());
        Assert.Equal(
            new Answer(Matched: false, MatchTypeNames.None, ClickId: null),
            await RedeemAsync(fixture, "install-2", code));
        Assert.True(await IsSpentAsync());
    }

    [RequiresDockerFact]
    public async Task Redeem_ForAClickCreditedMeanwhile_SpendsTheCodeAndRecordsTheRefusal()
    {
        Fixture fixture = await SeedAsync();
        string clickId = await MintClickAsync(fixture);
        string code = await IssueCodeAsync(fixture, clickId);
        Guid winner = await TestSeed.InstallAsync(Database, fixture.TenantId, fixture.AppId, "install-1", cancellationToken: Ct);

        // The check finds the click free; only the unique index sees the row that is not committed yet.
        Answer answer = await RedeemWhileAsync(
            fixture,
            "install-2",
            code,
            "INSERT INTO attributions (tenant_id, install_id, click_id, link_id, match_type, confidence, matched_at) "
                + "VALUES ($1, $2, $3, $4, 'install_referrer', 1.00, now())",
            [fixture.TenantId, winner, clickId, fixture.LinkId]);

        Assert.Equal(new Answer(Matched: false, MatchTypeNames.None, ClickId: null), answer);
        Assert.Equal(AttributionReasons.ClickAlreadyClaimed, await ReasonAsync("install-2"));
        Assert.True(await IsSpentAsync());
        Assert.Equal(0L, await AnnouncementsAsync(fixture));
    }

    [RequiresDockerFact]
    public async Task Redeem_ACodeSpentMeanwhile_RecordsTheRefusalAndIsCountedAsConsumed()
    {
        Fixture fixture = await SeedAsync();
        string code = await IssueCodeAsync(fixture, await MintClickAsync(fixture));

        using ClaimCodeOutcomes outcomes = new(fixture.Host.Services);
        Answer answer = await RedeemWhileAsync(
            fixture,
            "install-1",
            code,
            "UPDATE claim_codes SET consumed_at = now() WHERE tenant_id = $1",
            [fixture.TenantId]);

        Assert.Equal(new Answer(Matched: false, MatchTypeNames.None, ClickId: null), answer);
        Assert.Equal(AttributionReasons.ClickAlreadyClaimed, await ReasonAsync("install-1"));
        Assert.Equal(["consumed"], outcomes.Seen);
    }

    [RequiresDockerFact]
    public async Task Redeem_TwiceAtOnceForOneInstallation_AnswersTheSecondCallWithTheMatch()
    {
        Fixture fixture = await SeedAsync();
        string clickId = await MintClickAsync(fixture);
        string code = await IssueCodeAsync(fixture, clickId);
        Guid installRowId = await TestSeed.InstallAsync(Database, fixture.TenantId, fixture.AppId, "install-1", cancellationToken: Ct);

        // An SDK that timed out sends the same request again while the first one is still running.
        Answer answer = await RedeemWhileAsync(
            fixture,
            "install-1",
            code,
            "WITH spent AS (UPDATE claim_codes SET consumed_at = now() WHERE tenant_id = $1) "
                + "INSERT INTO attributions (tenant_id, install_id, click_id, link_id, match_type, confidence, matched_at) "
                + "VALUES ($1, $2, $3, $4, 'claim_code', 1.00, now())",
            [fixture.TenantId, installRowId, clickId, fixture.LinkId]);

        Assert.Equal(new Answer(Matched: true, MatchTypeNames.ClaimCode, clickId), answer);
    }

    [RequiresDockerTheory]
    [InlineData(PostgresErrorCodes.DeadlockDetected)]
    [InlineData(PostgresErrorCodes.ConnectionFailure)]
    public async Task Redeem_ReplayedAfterATransientFailure_AnnouncesTheMatchOnce(string sqlState)
    {
        Fixture fixture = await SeedAsync();
        string clickId = await MintClickAsync(fixture);
        string code = await IssueCodeAsync(fixture, clickId);

        await using WriteFault fault = await WriteFault.FailFirstInsertAsync(
            Database.DataSource,
            "webhook_deliveries",
            OutboxRefusal.RowsOf(fixture.SubscriptionId),
            sqlState,
            Ct);

        Assert.Equal(
            new Answer(Matched: true, MatchTypeNames.ClaimCode, clickId),
            await RedeemAsync(fixture, "install-1", code));

        Assert.Equal(MatchTypeNames.ClaimCode + "|" + clickId, await DecisionAsync("install-1"));
        Assert.True(await IsSpentAsync());
        Assert.Equal(1L, await AnnouncementsAsync(fixture));
    }

    [RequiresDockerFact]
    public async Task Redeem_AfterAnOrganicDecision_ReplacesItAndSpendsTheCode()
    {
        Fixture fixture = await SeedAsync();
        string clickId = await MintClickAsync(fixture);
        string code = await IssueCodeAsync(fixture, clickId);
        await DecideOrganicAsync(fixture, "install-1");

        Answer answer = await RedeemAsync(fixture, "install-1", code);

        Assert.Equal(new Answer(Matched: true, MatchTypeNames.ClaimCode, clickId), answer);
        Assert.Equal(MatchTypeNames.ClaimCode + "|" + clickId, await DecisionAsync("install-1"));
        Assert.True(await IsSpentAsync());
        Assert.Equal(1L, await AnnouncementsAsync(fixture));
    }

    [RequiresDockerFact]
    public async Task Redeem_AfterAnOrganicDecision_WhenTheEventCannotBeStored_LeavesTheCodeUnspent()
    {
        Fixture fixture = await SeedAsync();
        string code = await IssueCodeAsync(fixture, await MintClickAsync(fixture));
        await DecideOrganicAsync(fixture, "install-1");

        await using (await OutboxRefusal.BeginAsync(Database.DataSource, fixture.SubscriptionId, Ct))
        {
            using HttpResponseMessage failed = await PostRedemptionAsync(fixture, "install-1", code);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        }

        Assert.Equal(MatchTypeNames.None + "|-", await DecisionAsync("install-1"));
        Assert.False(await IsSpentAsync());
    }

    [RequiresDockerFact]
    public async Task Redeem_AfterAnOrganicDecision_ForAClickAlreadyCredited_SpendsTheCode()
    {
        Fixture fixture = await SeedAsync();
        string clickId = await MintClickAsync(fixture);
        string code = await IssueCodeAsync(fixture, clickId);
        await DecideOrganicAsync(fixture, "install-2");
        await CreditAsync(fixture, clickId, "install-1");

        Answer answer = await RedeemAsync(fixture, "install-2", code);

        Assert.Equal(new Answer(Matched: false, MatchTypeNames.None, ClickId: null), answer);
        Assert.Equal(MatchTypeNames.None + "|-", await DecisionAsync("install-2"));
        Assert.True(await IsSpentAsync());
    }

    [RequiresDockerFact]
    public async Task Redeem_AfterAnOrganicDecision_ForAClickCreditedMeanwhile_SpendsTheCode()
    {
        Fixture fixture = await SeedAsync();
        string clickId = await MintClickAsync(fixture);
        string code = await IssueCodeAsync(fixture, clickId);
        await DecideOrganicAsync(fixture, "install-2");
        Guid winner = await TestSeed.InstallAsync(Database, fixture.TenantId, fixture.AppId, "install-1", cancellationToken: Ct);

        Answer answer = await RedeemWhileAsync(
            fixture,
            "install-2",
            code,
            "INSERT INTO attributions (tenant_id, install_id, click_id, link_id, match_type, confidence, matched_at) "
                + "VALUES ($1, $2, $3, $4, 'install_referrer', 1.00, now())",
            [fixture.TenantId, winner, clickId, fixture.LinkId]);

        Assert.Equal(new Answer(Matched: false, MatchTypeNames.None, ClickId: null), answer);
        Assert.Equal(MatchTypeNames.None + "|-", await DecisionAsync("install-2"));
        Assert.True(await IsSpentAsync());
        Assert.Equal(0L, await AnnouncementsAsync(fixture));
    }

    [RequiresDockerTheory]
    [InlineData(PostgresErrorCodes.DeadlockDetected)]
    [InlineData(PostgresErrorCodes.ConnectionFailure)]
    public async Task Redeem_AfterAnOrganicDecision_ReplayedAfterATransientFailure_StoresTheMatch(string sqlState)
    {
        Fixture fixture = await SeedAsync();
        string clickId = await MintClickAsync(fixture);
        string code = await IssueCodeAsync(fixture, clickId);
        await DecideOrganicAsync(fixture, "install-1");

        await using WriteFault fault = await WriteFault.FailFirstInsertAsync(
            Database.DataSource,
            "webhook_deliveries",
            OutboxRefusal.RowsOf(fixture.SubscriptionId),
            sqlState,
            Ct);

        Assert.Equal(
            new Answer(Matched: true, MatchTypeNames.ClaimCode, clickId),
            await RedeemAsync(fixture, "install-1", code));

        // The answer has to be what the database says, not what the failed attempt left in memory.
        Assert.Equal(MatchTypeNames.ClaimCode + "|" + clickId, await DecisionAsync("install-1"));
        Assert.True(await IsSpentAsync());
        Assert.Equal(1L, await AnnouncementsAsync(fixture));
    }

    [RequiresDockerFact]
    public async Task Redeem_AfterAnOrganicDecision_TwiceAtOnce_AnswersTheSecondCallWithTheMatch()
    {
        Fixture fixture = await SeedAsync();
        string clickId = await MintClickAsync(fixture);
        string code = await IssueCodeAsync(fixture, clickId);
        await DecideOrganicAsync(fixture, "install-1");

        Answer answer = await RedeemWhileAsync(
            fixture,
            "install-1",
            code,
            "WITH spent AS (UPDATE claim_codes SET consumed_at = now() WHERE tenant_id = $1) "
                + "UPDATE attributions SET match_type = 'claim_code', confidence = 1.00, click_id = $2, link_id = $3 "
                + "WHERE tenant_id = $1",
            [fixture.TenantId, clickId, fixture.LinkId]);

        // The code is spent, but by this installation: the answer is its match, not a "none" the SDK
        // would keep for good.
        Assert.Equal(new Answer(Matched: true, MatchTypeNames.ClaimCode, clickId), answer);
    }

    [RequiresDockerFact]
    public async Task Redeem_AfterAnOrganicDecision_ReplacedMeanwhile_KeepsTheFirstMatch()
    {
        Fixture fixture = await SeedAsync();
        string firstClick = await MintClickAsync(fixture);
        string code = await IssueCodeAsync(fixture, await MintClickAsync(fixture));
        await DecideOrganicAsync(fixture, "install-1");

        // Another call for the same installation replaces the "none" first, with other evidence.
        Answer answer = await RedeemWhileAsync(
            fixture,
            "install-1",
            code,
            "UPDATE attributions SET match_type = 'install_referrer', confidence = 1.00, click_id = $1, link_id = $2",
            [firstClick, fixture.LinkId]);

        Assert.Equal(new Answer(Matched: true, MatchTypeNames.InstallReferrer, firstClick), answer);
        Assert.Equal(MatchTypeNames.InstallReferrer + "|" + firstClick, await DecisionAsync("install-1"));
        Assert.Equal(0L, await AnnouncementsAsync(fixture));
    }

    /// <summary>
    /// Redeems a code while another transaction holds a competing write, and commits that write only
    /// once the server reports the redemption as waiting for it.
    /// </summary>
    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification = "The competing writes are literals of this class; every value is a parameter.")]
    private async Task<Answer> RedeemWhileAsync(
        Fixture fixture,
        string installId,
        string code,
        string competingWrite,
        object[] parameters)
    {
        await using NpgsqlConnection competitor = await Database.DataSource.OpenConnectionAsync(Ct);
        await using NpgsqlTransaction transaction = await competitor.BeginTransactionAsync(Ct);

        await using (NpgsqlCommand command = new(competingWrite, competitor, transaction))
        {
            foreach (object parameter in parameters)
            {
                command.Parameters.Add(new NpgsqlParameter { Value = parameter });
            }

            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        Task<Answer> redemption = RedeemAsync(fixture, installId, code);

        await Eventually.TrueAsync(
            async () => await Sql.ScalarAsync<bool>(
                Database.DataSource,
                "SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock')",
                cancellationToken: Ct),
            "the redemption to wait for the competing transaction",
            Ct);

        await transaction.CommitAsync(Ct);

        return await redemption;
    }

    /// <summary>Redeems a code and reads the answer the SDK is given.</summary>
    private static async Task<Answer> RedeemAsync(Fixture fixture, string installId, string code)
    {
        using HttpResponseMessage response = await PostRedemptionAsync(fixture, installId, code);

        return await AnswerOfAsync(response);
    }

    private static async Task<HttpResponseMessage> PostRedemptionAsync(Fixture fixture, string installId, string code) =>
        await fixture.SdkKey.PostRawAsync(
            fixture.Client,
            "/v1/resolve",
            $$"""{"install_id": "{{installId}}", "platform": "ios", {{ConsentGranted}}, "claim_code": "{{code}}"}""",
            Ct);

    /// <summary>Stores a "none" for an installation that arrived without any evidence.</summary>
    private static async Task DecideOrganicAsync(Fixture fixture, string installId)
    {
        using HttpResponseMessage response = await fixture.SdkKey.PostRawAsync(
            fixture.Client,
            "/v1/resolve",
            $$"""{"install_id": "{{installId}}", "platform": "ios", {{ConsentGranted}}}""",
            Ct);

        Assert.Equal(new Answer(Matched: false, MatchTypeNames.None, ClickId: null), await AnswerOfAsync(response));
    }

    private static async Task<Answer> AnswerOfAsync(HttpResponseMessage response)
    {
        string body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        using JsonDocument document = JsonDocument.Parse(body);
        JsonElement root = document.RootElement;

        return new Answer(
            root.GetProperty("matched").GetBoolean(),
            root.GetProperty("match_type").GetString()!,
            root.TryGetProperty("click_id", out JsonElement clickId) ? clickId.GetString() : null);
    }

    /// <summary>Issues a code the way a server of the tenant does.</summary>
    private static async Task<string> IssueCodeAsync(Fixture fixture, string clickId)
    {
        using HttpResponseMessage response = await fixture.ServerKey.PostRawAsync(
            fixture.Client,
            ClaimCodesPath,
            string.Create(CultureInfo.InvariantCulture, $$"""{"click_id": "{{clickId}}", "link_id": "{{fixture.LinkId}}"}"""),
            Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

        return document.RootElement.GetProperty("code").GetString()!;
    }

    /// <summary>Credits a click to another installation, outside the path under test.</summary>
    private async Task CreditAsync(Fixture fixture, string clickId, string installId)
    {
        Guid installRowId = await TestSeed.InstallAsync(Database, fixture.TenantId, fixture.AppId, installId, cancellationToken: Ct);
        _ = await TestSeed.AttributionAsync(Database, fixture.TenantId, installRowId, clickId, fixture.LinkId, cancellationToken: Ct);
    }

    private async Task<string> MintClickAsync(Fixture fixture)
    {
        IClickIdCodec codec = fixture.Host.Services.GetRequiredService<IClickIdCodec>();
        string clickId = codec.New(DateTimeOffset.UtcNow);
        Assert.True(codec.TryDecode(clickId, out DateTimeOffset occurredAt, out _));
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, fixture.LinkId, clickId, occurredAt, cancellationToken: Ct);

        return clickId;
    }

    /// <summary>The stored decision of an installation as <c>match_type|click_id</c>, or null.</summary>
    private Task<string?> DecisionAsync(string installId) =>
        Sql.ScalarAsync<string>(
            Database.DataSource,
            """
            SELECT a.match_type || '|' || coalesce(a.click_id, '-')
            FROM attributions a
            JOIN installs i ON i.id = a.install_id
            WHERE i.install_id = $1
            """,
            [installId],
            Ct);

    private Task<string?> ReasonAsync(string installId) =>
        Sql.ScalarAsync<string>(
            Database.DataSource,
            """
            SELECT a.evidence ->> 'reason'
            FROM attributions a
            JOIN installs i ON i.id = a.install_id
            WHERE i.install_id = $1 AND a.match_type = 'none' AND a.click_id IS NULL
            """,
            [installId],
            Ct);

    private Task<long> ClaimCodesAsync() =>
        Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM claim_codes", cancellationToken: Ct);

    /// <summary>Whether the one claim code of the test is spent.</summary>
    private Task<bool> IsSpentAsync() =>
        Sql.ScalarAsync<bool>(Database.DataSource, "SELECT consumed_at IS NOT NULL FROM claim_codes", cancellationToken: Ct);

    private Task<long> AnnouncementsAsync(Fixture fixture) =>
        Sql.ScalarAsync<long>(
            Database.DataSource,
            "SELECT count(*) FROM webhook_deliveries WHERE subscription_id = $1 AND event_type = 'attribution.created'",
            [fixture.SubscriptionId],
            Ct);

    private async Task<Fixture> SeedAsync(Action<Dictionary<string, string?>>? configure = null)
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "claim-codes", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("claim-codes"), cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(
            Database, tenantId, domainId, "ios", "com.example.app", teamId: "ABCDE12345", cancellationToken: Ct);
        long linkId = await TestSeed.LinkAsync(
            Database, tenantId, domainId, "campaign", "https://example.test/campaign", cancellationToken: Ct);

        Guid subscriptionId;

        await using (ControlPlaneScope scope = ControlPlaneScope.Open(Database, tenantId))
        {
            WebhookSubscription? subscription = await scope.Resolve<WebhookRepository>().AddSubscriptionAsync(
                new WebhookSubscription
                {
                    TenantId = tenantId,
                    Url = "https://hooks.example.test/kyberware",
                    SecretEncrypted = [7, 7, 7],
                    EventTypes = [WebhookEvents.AttributionCreated],
                },
                maximumActive: 20,
                Ct);

            subscriptionId = Assert.IsType<WebhookSubscription>(subscription).Id;
        }

        KyberwareTestHost<KyberwareControlOptions> host = StartControl(configure);
        ControlCredentials sdkKey = await ControlCredentials.IssueSdkKeyAsync(host, Database, tenantId, appId, Ct);
        ControlCredentials serverKey = await ControlCredentials.IssueApiKeyAsync(host, Database, tenantId, KyberwareRoles.Editor, Ct);

        return new Fixture(host, host.CreateDirectClient(), sdkKey, serverKey, tenantId, appId, linkId, subscriptionId);
    }

    /// <summary>What the seed produced.</summary>
    private sealed record Fixture(
        KyberwareTestHost<KyberwareControlOptions> Host,
        HttpClient Client,
        ControlCredentials SdkKey,
        ControlCredentials ServerKey,
        Guid TenantId,
        Guid AppId,
        long LinkId,
        Guid SubscriptionId);

    /// <summary>The part of the resolve answer that says what the installation was credited with.</summary>
    private sealed record Answer(bool Matched, string MatchType, string? ClickId);

    /// <summary>Records the outcomes the host counts for the claim codes presented to it.</summary>
    private sealed class ClaimCodeOutcomes : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly ConcurrentQueue<string> _seen = new();

        internal ClaimCodeOutcomes(IServiceProvider services)
        {
            IMeterFactory factory = services.GetRequiredService<IMeterFactory>();

            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (ReferenceEquals(instrument.Meter.Scope, factory)
                    && string.Equals(instrument.Name, "kyberware.attribution.claim_code", StringComparison.Ordinal))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
            {
                foreach (KeyValuePair<string, object?> tag in tags)
                {
                    if (string.Equals(tag.Key, "outcome", StringComparison.Ordinal))
                    {
                        _seen.Enqueue((string)tag.Value!);
                    }
                }
            });
            _listener.Start();
        }

        internal IReadOnlyList<string> Seen => [.. _seen];

        public void Dispose() => _listener.Dispose();
    }
}
