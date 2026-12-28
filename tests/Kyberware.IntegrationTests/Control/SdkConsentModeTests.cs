using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Attribution;
using Kyberware.Control.Identity;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Crypto;

using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// What the SDK routes and <c>POST /api/v1/claim-codes</c> leave in a real PostgreSQL in each consent mode.
/// </summary>
/// <remarks>
/// The unit suite covers the decisions. Here the point is that no table has a row, whichever component writes it, that
/// a new consent mode applies to the next request, and that the real look-ups keep the tenants apart.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at "
                    + "the end of the test.")]
public sealed class SdkConsentModeTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const string Resolve =
        """{"install_id": "install-1", "platform": "ios", "login_key": "buyer", "consent": {"analytics": true, "attribution": true}}""";

    [RequiresDockerFact]
    public async Task Off_LeavesNoRowOfTheSdk_AndTheNextModeAppliesAtOnce()
    {
        Fixture fixture = await SeedAsync("off", domainMode: null);

        JsonElement resolved = await PostAsync(fixture, "/v1/resolve", Resolve, HttpStatusCode.OK);
        JsonElement recorded = await PostAsync(fixture, "/v1/events", OpenAndSession(fixture), HttpStatusCode.Accepted);

        // The answers that the SDKs already know: no match, not final, and a batch that is done.
        Assert.False(resolved.GetProperty("matched").GetBoolean());
        Assert.True(resolved.GetProperty("expires_in").GetInt32() > 0);
        Assert.Equal((0, 2), Counters(recorded));
        Assert.Equal("0 0 0 0", await RowsAsync());

        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE tenants SET consent_mode = 'aggregate_only'", cancellationToken: Ct);
        recorded = await PostAsync(fixture, "/v1/events", OpenAndSession(fixture), HttpStatusCode.Accepted);

        Assert.Equal((2, 0), Counters(recorded));
        Assert.Equal("1 1 2 1", await RowsAsync());
    }

    /// <summary>
    /// The operating system opens the app without asking the edge, so an open can name a link that the edge does not serve
    /// anymore. The domain of this link still stores no data about its visitors.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("servable")]
    [InlineData("inactive")]
    [InlineData("expired")]
    [InlineData("quarantined")]
    public async Task OffOnTheDomain_RefusesTheOpenOfItsLink_AndStoresTheRest(string linkState)
    {
        Fixture fixture = await SeedAsync("full", domainMode: "off", linkState);

        JsonElement recorded = await PostAsync(fixture, "/v1/events", OpenAndSession(fixture), HttpStatusCode.Accepted);

        Assert.Equal((1, 1), Counters(recorded));
        Assert.Equal("1 0 1 0", await RowsAsync());
        Assert.Equal(0L, await EventsThatNameALinkAsync());
    }

    /// <summary>
    /// The host decides and not the slug: each of these opens is about a visitor of the domain. The counters are the same
    /// for a slug that exists and for one that does not.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("https://{0}/campaign")]
    [InlineData("https://{0}/nothing-here")]
    [InlineData("https://{0}/")]
    [InlineData("https://{0}/api/v1")]
    [InlineData("HTTP://{0}:8443/campaign?utm_source=mail#top")]
    [InlineData("https://{0}/campaign?text={1}")]
    public async Task OffOnTheDomain_RefusesEachOpenOnIt_AlsoOfASwitchedOffDomain(string url)
    {
        Fixture fixture = await SeedAsync("full", domainMode: "off");

        foreach (bool isActive in (bool[])[true, false])
        {
            _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE domains SET is_active = $1", [isActive], Ct);
            string open = string.Format(CultureInfo.InvariantCulture, url, fixture.LinkHost, new string('a', 5000));

            JsonElement recorded = await PostAsync(
                fixture,
                "/v1/events",
                $$"""{"install_id": "install-1", "platform": "ios", "events": [{"type": "link_open", "url": "{{open}}"}]}""",
                HttpStatusCode.Accepted);

            Assert.Equal((0, 1), Counters(recorded));
            Assert.Equal("0 0 0 0", await RowsAsync());
        }
    }

    /// <summary>
    /// A URL that is not of the tenant says nothing about its domains, so the consent mode of the tenant applies. The mode
    /// of another tenant does not count, and the answer says nothing about it.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("\"https://{0}/theirs\"")]
    [InlineData("\"https://somebody-else.example.test/campaign\"")]
    [InlineData("\"myapp://promo\"")]
    [InlineData("null")]
    public async Task OffOnTheDomain_DoesNotDecideAboutAnOpenOfAnotherHost(string url)
    {
        Fixture fixture = await SeedAsync("full", domainMode: "off");
        string otherHost = TestSeed.UniqueHost("sdk-consent-other");
        Guid otherTenant = await TestSeed.TenantAsync(Database, "sdk-consent-other", "full", Ct);
        Guid otherDomain = await TestSeed.DomainAsync(Database, otherTenant, otherHost, "off", cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(
            Database, otherTenant, otherDomain, "theirs", "https://other.example.test/", cancellationToken: Ct);
        string open = url.Replace("{0}", otherHost, StringComparison.Ordinal);

        JsonElement recorded = await PostAsync(
            fixture,
            "/v1/events",
            $$"""{"install_id": "install-1", "platform": "ios", "events": [{"type": "link_open", "url": {{open}}}]}""",
            HttpStatusCode.Accepted);

        Assert.Equal((1, 0), Counters(recorded));
        Assert.Equal("1 0 1 0", await RowsAsync());
        Assert.Equal(0L, await EventsThatNameALinkAsync());
    }

    /// <summary>A short link opens the correct screen of an installed app in each mode: this route stores nothing.</summary>
    [RequiresDockerTheory]
    [InlineData("off", null)]
    [InlineData("full", "off")]
    [InlineData("full", null)]
    public async Task ResolveLink_GivesTheScreenInEachMode_AndStoresNothing(string tenantMode, string? domainMode)
    {
        Fixture fixture = await SeedAsync(tenantMode, domainMode);

        JsonElement answer = await PostAsync(
            fixture,
            "/v1/resolve-link",
            $$"""{"url": "https://{{fixture.LinkHost}}/campaign", "install_id": "install-1", "platform": "ios"}""",
            HttpStatusCode.OK);

        Assert.True(answer.GetProperty("matched").GetBoolean());
        Assert.Equal("/promo", answer.GetProperty("link").GetProperty("deeplink_path").GetString());
        Assert.Equal("0 0 0 0", await RowsAsync());
    }

    [RequiresDockerTheory]
    [InlineData("full", null, true)]
    [InlineData("full", "aggregate_only", false)]
    [InlineData("aggregate_only", null, false)]
    [InlineData("off", null, false)]
    public async Task ClaimCode_IsStoredOnlyInTheModeFull(string tenantMode, string? domainMode, bool stored)
    {
        Fixture fixture = await SeedAsync(tenantMode, domainMode);
        string clickId = await ClickAsync(fixture, fixture.TenantId, fixture.LinkId);

        (HttpStatusCode status, JsonElement body) = await IssueClaimCodeAsync(fixture, clickId, linkId: null);

        Assert.Equal(stored ? HttpStatusCode.Created : HttpStatusCode.BadRequest, status);
        Assert.Equal(stored ? 1L : 0L, await ClaimCodesAsync());

        if (!stored)
        {
            Assert.Equal(ProblemCodes.ClaimCodeInvalid, body.GetProperty("type").GetString());
            Assert.Equal("consent_mode", body.GetProperty("reason").GetString());
        }
    }

    /// <summary>
    /// The match stays stored, but the application gets it only while the tenant and the domain of the link permit it.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("UPDATE tenants SET consent_mode = 'aggregate_only'")]
    [InlineData("UPDATE domains SET consent_mode_override = 'aggregate_only'")]
    public async Task Resolve_AfterAChangeToAStricterMode_DoesNotGiveOutTheStoredMatch(string change)
    {
        Fixture fixture = await SeedAsync("full", domainMode: null);
        string clickId = await ClickAsync(fixture, fixture.TenantId, fixture.LinkId);
        string request =
            $$"""
              {
                "install_id": "install-1",
                "platform": "android",
                "referrer": "dl_cid={{clickId}}",
                "consent": { "analytics": true, "attribution": true }
              }
              """;

        JsonElement before = await PostAsync(fixture, "/v1/resolve", request, HttpStatusCode.OK);
        _ = await Sql.ExecuteAsync(Database.DataSource, change, cancellationToken: Ct);
        JsonElement after = await PostAsync(fixture, "/v1/resolve", request, HttpStatusCode.OK);

        Assert.Equal(clickId, before.GetProperty("click_id").GetString());
        Assert.False(after.GetProperty("matched").GetBoolean());
        Assert.False(after.TryGetProperty("click_id", out _));
        Assert.True(after.GetProperty("expires_in").GetInt32() > 0);
        Assert.Equal("1 1 0 1", await RowsAsync());
    }

    /// <summary>
    /// The control plane compares the login key with the login hints and does not store it. The column of <c>installs</c> is
    /// only there for <c>1.0.0-a3</c>, which writes it.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resolve_WithALoginKey_FindsTheClickOfTheHint_AndKeepsNoHashOfTheKey(bool installationExists)
    {
        Fixture fixture = await SeedAsync("full", domainMode: null);
        string clickId = await ClickAsync(fixture, fixture.TenantId, fixture.LinkId);

        if (installationExists)
        {
            _ = await PostAsync(
                fixture,
                "/v1/resolve",
                """{"install_id": "install-1", "platform": "ios", "consent": {"analytics": true, "attribution": true}}""",
                HttpStatusCode.OK);
        }

        _ = await PostAsync(
            fixture,
            "/v1/login-hints",
            $$$"""{"login_key": "buyer", "click_id": "{{{clickId}}}", "consent": {"analytics": true, "attribution": true}}""",
            HttpStatusCode.Accepted);
        JsonElement resolved = await PostAsync(fixture, "/v1/resolve", Resolve, HttpStatusCode.OK);

        Assert.Equal("login", resolved.GetProperty("match_type").GetString());
        Assert.Equal(clickId, resolved.GetProperty("click_id").GetString());
        Assert.Equal("1 1 0 1", await RowsAsync());
        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(
                Database.DataSource, "SELECT count(*) FROM installs WHERE login_key_hash IS NOT NULL", cancellationToken: Ct));
    }

    /// <summary>
    /// The look-up of a click works across tenants, so only the comparison after it keeps a click of another tenant out.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("click", "Click not found.")]
    [InlineData("link", "There is no link with that identifier.")]
    public async Task ClaimCode_ForAClickOrALinkOfAnotherTenant_IsNotFound(string foreign, string detail)
    {
        Fixture fixture = await SeedAsync("full", domainMode: null);
        Guid otherTenant = await TestSeed.TenantAsync(Database, "sdk-consent-other", "full", Ct);
        Guid otherDomain = await TestSeed.DomainAsync(
            Database, otherTenant, TestSeed.UniqueHost("sdk-consent-other"), cancellationToken: Ct);
        long otherLink = await TestSeed.LinkAsync(
            Database, otherTenant, otherDomain, "theirs", "https://other.example.test/", cancellationToken: Ct);

        (HttpStatusCode status, JsonElement body) = foreign == "click"
            ? await IssueClaimCodeAsync(fixture, await ClickAsync(fixture, otherTenant, otherLink), linkId: null)
            : await IssueClaimCodeAsync(fixture, await ClickAsync(fixture, fixture.TenantId, fixture.LinkId), otherLink);

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal(detail, body.GetProperty("detail").GetString());
        Assert.Equal(0L, await ClaimCodesAsync());
    }

    /// <summary>Stores a click and returns its identifier.</summary>
    private async Task<string> ClickAsync(Fixture fixture, Guid tenantId, long linkId)
    {
        IClickIdCodec codec = fixture.Host.Services.GetRequiredService<IClickIdCodec>();
        string clickId = codec.New(DateTimeOffset.UtcNow);
        Assert.True(codec.TryDecode(clickId, out DateTimeOffset clickedAt, out _));
        await TestSeed.ClickEventAsync(Database, tenantId, linkId, clickId, clickedAt, cancellationToken: Ct);

        return clickId;
    }

    /// <summary>Asks for a claim code as a server of the tenant does, with the weakest role that may.</summary>
    private async Task<(HttpStatusCode Status, JsonElement Body)> IssueClaimCodeAsync(Fixture fixture, string clickId, long? linkId)
    {
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(
            fixture.Host, Database, fixture.TenantId, KyberwareRoles.Editor, Ct);
        string link = linkId is { } named ? string.Create(CultureInfo.InvariantCulture, $"\"{named}\"") : "null";
        using HttpClient client = fixture.Host.CreateDirectClient();
        using HttpResponseMessage response = await key.PostRawAsync(
            client, "/api/v1/claim-codes", $$"""{"click_id": "{{clickId}}", "link_id": {{link}}}""", Ct);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

        return (response.StatusCode, document.RootElement.Clone());
    }

    private Task<long> ClaimCodesAsync() =>
        Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM claim_codes", cancellationToken: Ct);

    private static string OpenAndSession(Fixture fixture) =>
        $$"""
          {
            "install_id": "install-1",
            "platform": "ios",
            "events": [ { "type": "link_open", "url": "https://{{fixture.LinkHost}}/campaign" }, { "type": "session" } ]
          }
          """;

    private static (int Accepted, int Rejected) Counters(JsonElement body) =>
        (body.GetProperty("accepted").GetInt32(), body.GetProperty("rejected").GetInt32());

    private Task<long> EventsThatNameALinkAsync() =>
        Sql.ScalarAsync<long>(
            Database.DataSource,
            "SELECT count(*) FROM sdk_events WHERE link_id IS NOT NULL OR url IS NOT NULL",
            cancellationToken: Ct);

    /// <summary>The rows of installs, attributions, sdk_events and webhook_deliveries.</summary>
    private Task<string?> RowsAsync() =>
        Sql.ScalarAsync<string>(
            Database.DataSource,
            """
            SELECT concat_ws(' ',
                (SELECT count(*) FROM installs),
                (SELECT count(*) FROM attributions),
                (SELECT count(*) FROM sdk_events),
                (SELECT count(*) FROM webhook_deliveries))
            """,
            cancellationToken: Ct);

    private static async Task<JsonElement> PostAsync(Fixture fixture, string path, string body, HttpStatusCode expected)
    {
        using HttpClient client = fixture.Host.CreateDirectClient();
        using HttpResponseMessage response = await fixture.SdkKey.PostRawAsync(client, path, body, Ct);
        string text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, text);
        using JsonDocument document = JsonDocument.Parse(text);

        return document.RootElement.Clone();
    }

    private async Task<Fixture> SeedAsync(string tenantMode, string? domainMode, string linkState = "servable")
    {
        string linkHost = TestSeed.UniqueHost("sdk-consent");
        Guid tenantId = await TestSeed.TenantAsync(Database, "sdk-consent", tenantMode, Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, linkHost, domainMode, cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(
            Database, tenantId, domainId, "ios", "com.example.app", teamId: "ABCDE12345", cancellationToken: Ct);
        long linkId = await TestSeed.LinkAsync(
            Database,
            tenantId,
            domainId,
            "campaign",
            "https://example.test/campaign",
            TestRules.IosAppOrStore("https://apps.apple.com/app/id1", "/promo"),
            isActive: linkState != "inactive",
            expiresAt: linkState == "expired" ? DateTimeOffset.UtcNow.AddDays(-1) : null,
            quarantinedAt: linkState == "quarantined" ? DateTimeOffset.UtcNow : null,
            cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            INSERT INTO webhook_subscriptions (tenant_id, url, secret_encrypted, event_types)
            VALUES ($1, 'https://hooks.example.test/kyberware', $2, $3)
            """,
            [tenantId, new byte[] { 7, 7, 7 }, new[] { WebhookEvents.AttributionCreated }],
            Ct);

        KyberwareTestHost<KyberwareControlOptions> host = StartControl();

        return new Fixture(
            host,
            await ControlCredentials.IssueSdkKeyAsync(host, Database, tenantId, appId, Ct),
            tenantId,
            linkId,
            linkHost);
    }

    private sealed record Fixture(
        KyberwareTestHost<KyberwareControlOptions> Host,
        ControlCredentials SdkKey,
        Guid TenantId,
        long LinkId,
        string LinkHost);
}
