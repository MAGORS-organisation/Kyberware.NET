using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

using Kyberware.Domain.Ports;
using Kyberware.Domain.Routing;
using Kyberware.Edge.Configuration;
using Kyberware.Edge.Rendering;

using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.IntegrationTests.Edge;

/// <summary>
/// The resolve path end to end: the real edge composition root, real PostgreSQL, real Valkey.
/// </summary>
/// <remarks>
/// <para>
/// Nothing is substituted. The requests go through the same middleware, the same classifier, the
/// same consent gate, the same routing engine and the same two-level cache a deployment runs, and
/// the assertions are on the HTTP response an operating system or a crawler would actually see.
/// </para>
/// <para>
/// Every test seeds its own host. The link cache is keyed by host and slug and lives as long as the
/// process, so a shared host would let one test's cached miss decide another test's outcome.
/// </para>
/// </remarks>
public sealed partial class ResolveEndpointTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    /// <summary>
    /// Every HTML page carries a fresh 128-bit CSP nonce, so two otherwise identical 404 pages differ
    /// in exactly that attribute. "Indistinguishable" is a claim about content, and the nonce is
    /// fixed width, so it is blanked before two bodies are compared.
    /// </summary>
    [GeneratedRegex("nonce=\"[A-Za-z0-9_-]{22}\"")]
    private static partial Regex NonceAttribute();

    private static string WithoutNonce(string html) => NonceAttribute().Replace(html, "nonce=\"\"");

    /// <summary>
    /// Two responses that must be indistinguishable: identical bodies once the fixed-width nonce
    /// is blanked, and identical lengths on the wire, so that a nonce that stopped being fixed
    /// width would fail here rather than become a size oracle.
    /// </summary>
    private static async Task AssertIndistinguishableAsync(HttpResponseMessage first, HttpResponseMessage second)
    {
        string firstBody = await first.Content.ReadAsStringAsync(Ct);
        string secondBody = await second.Content.ReadAsStringAsync(Ct);

        Assert.Equal(WithoutNonce(firstBody), WithoutNonce(secondBody));
        Assert.Equal(firstBody.Length, secondBody.Length);
        Assert.Equal(first.Content.Headers.ContentLength, second.Content.Headers.ContentLength);
    }

    [RequiresDockerFact]
    public async Task Resolve_ActiveLinkOnIosWithoutTheApp_ServesTheInterstitialThatOffersTheStore()
    {
        // The expected answer is an interstitial or a 302 to the App Store with pt/ct. With the shipped Auto policy an
        // iOS browser gets the interstitial, because a bare 302 to the store would skip the one tap
        // that lets the operating system hand a Universal Link to an installed application.
        const string StoreUrl = "https://apps.apple.com/app/id123456789?pt=1234&ct=autumn26&mt=8";

        string host = TestSeed.UniqueHost("ios-auto");
        Guid tenantId = await TestSeed.TenantAsync(Database, "ios-auto", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        _ = await TestSeed.AppAsync(Database, tenantId, domainId, "ios", "sk.example.app", "TEAM123456", StoreUrl, "example", cancellationToken: Ct);

        _ = await TestSeed.LinkAsync(
            Database,
            tenantId,
            domainId,
            "autumn",
            "https://example.test/autumn",
            TestRules.IosAppOrStore(StoreUrl, "/promo/autumn"),
            cancellationToken: Ct);

        using HttpResponseMessage response = await GetAsync(host, "autumn", UserAgents.IosSafari);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);

        string body = await response.Content.ReadAsStringAsync(Ct);

        // The store URL and its campaign parameters reach the page, which is what the user taps.
        Assert.Contains("apps.apple.com/app/id123456789", body, StringComparison.Ordinal);
        Assert.Contains("pt=1234", body, StringComparison.Ordinal);
        Assert.Contains("ct=autumn26", body, StringComparison.Ordinal);
    }

    [RequiresDockerFact]
    public async Task Resolve_OneLinkForSeveralVisitors_GivesEachOneThePageInTheirLanguage()
    {
        // Both cache levels hold the link and never a page. The first request fills them, the next ones of
        // the same replica read the first level, and the second replica starts with the shared level.
        string host = TestSeed.UniqueHost("languages");
        Guid tenantId = await TestSeed.TenantAsync(Database, "languages", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        _ = await TestSeed.LinkAsync(
            Database,
            tenantId,
            domainId,
            "autumn",
            "https://example.test/autumn",
            TestRules.IosAppOrStore("https://apps.apple.com/app/id123456789", "/promo/autumn"),
            cancellationToken: Ct);

        foreach (KyberwareTestHost<EdgeOptions> replica in new[] { StartEdge(), StartEdge() })
        {
            using HttpClient client = replica.CreateDirectClient();

            foreach (string language in new[] { "sk", "cs", "de", "en" })
            {
                using HttpResponseMessage response = await GetAsync(client, host, "autumn", UserAgents.IosSafari, language);

                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Equal(language, Assert.Single(response.Content.Headers.ContentLanguage));
                Assert.Equal("Accept-Language", Assert.Single(response.Headers.Vary));

                string body = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));

                Assert.Contains("<html lang=\"" + language + "\"", body, StringComparison.Ordinal);
                Assert.Contains(PageLanguage.Select(language).InterstitialLede, body, StringComparison.Ordinal);
            }
        }
    }

    [RequiresDockerFact]
    public async Task Resolve_ActiveLinkOnIosWithInterstitialNever_Redirects302ToTheStoreWithPtAndCt()
    {
        // The other half of that "or": with the interstitial switched off for this rule the same
        // link answers 302 straight to the App Store, and the campaign parameters survive intact.
        const string StoreUrl = "https://apps.apple.com/app/id123456789?pt=1234&ct=autumn26&mt=8";

        string host = TestSeed.UniqueHost("ios-never");
        Guid tenantId = await TestSeed.TenantAsync(Database, "ios-never", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        _ = await TestSeed.LinkAsync(
            Database,
            tenantId,
            domainId,
            "autumn",
            "https://example.test/autumn",
            TestRules.IosAppOrStore(StoreUrl, "/promo/autumn", InterstitialMode.Never),
            cancellationToken: Ct);

        using HttpResponseMessage response = await GetAsync(host, "autumn", UserAgents.IosSafari);

        // 302 and never 301: a 301 is cached indefinitely and would
        // freeze an A/B split, outlive a campaign's expiry and survive a change of target.
        Assert.Equal(HttpStatusCode.Found, response.StatusCode);

        string location = Assert.IsType<Uri>(response.Headers.Location).ToString();

        Assert.StartsWith("https://apps.apple.com/app/id123456789", location, StringComparison.Ordinal);
        Assert.Contains("pt=1234", location, StringComparison.Ordinal);
        Assert.Contains("ct=autumn26", location, StringComparison.Ordinal);
    }

    [RequiresDockerFact]
    public async Task Resolve_UnknownSlug_AnswersExactlyAsItDoesForAnotherTenantsSlug()
    {
        // A slug that exists somewhere else must be indistinguishable from
        // a slug that exists nowhere. Anything that differs — a status, a byte of the body, a header
        // — is an oracle for enumerating other tenants' links.
        string hostA = TestSeed.UniqueHost("enum-a");
        string hostB = TestSeed.UniqueHost("enum-b");

        Guid tenantA = await TestSeed.TenantAsync(Database, "enum-a", cancellationToken: Ct);
        Guid tenantB = await TestSeed.TenantAsync(Database, "enum-b", cancellationToken: Ct);

        Guid domainA = await TestSeed.DomainAsync(Database, tenantA, hostA, cancellationToken: Ct);
        Guid domainB = await TestSeed.DomainAsync(Database, tenantB, hostB, cancellationToken: Ct);

        _ = await TestSeed.LinkAsync(Database, tenantA, domainA, "mine", "https://a.example.test/", cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, tenantB, domainB, "theirs", "https://b.example.test/", cancellationToken: Ct);

        KyberwareTestHost<EdgeOptions> edge = StartEdge();
        using HttpClient client = edge.CreateDirectClient();

        using HttpResponseMessage foreignSlug = await GetAsync(client, hostA, "theirs", UserAgents.DesktopChrome);
        using HttpResponseMessage unknownSlug = await GetAsync(client, hostA, "nothinghere", UserAgents.DesktopChrome);

        Assert.Equal(HttpStatusCode.NotFound, foreignSlug.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknownSlug.StatusCode);

        Assert.Equal(
            foreignSlug.Content.Headers.ContentType?.ToString(),
            unknownSlug.Content.Headers.ContentType?.ToString());

        await AssertIndistinguishableAsync(foreignSlug, unknownSlug);
    }

    [RequiresDockerFact]
    public async Task Resolve_QuarantinedLink_Returns410WithAPageAndNoRedirect()
    {
        string host = TestSeed.UniqueHost("quarantine-410");
        Guid tenantId = await TestSeed.TenantAsync(Database, "quarantine-410", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        _ = await TestSeed.LinkAsync(
            Database,
            tenantId,
            domainId,
            "withdrawn",
            "https://phishing.example.test/",
            quarantinedAt: DateTimeOffset.UnixEpoch,
            cancellationToken: Ct);

        using HttpResponseMessage response = await GetAsync(host, "withdrawn", UserAgents.DesktopChrome);

        // 410 rather than 404: the link is withdrawn, not missing, and the difference is what lets
        // the page carry the route to contest it.
        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);

        string body = await response.Content.ReadAsStringAsync(Ct);

        // Whatever else the page says, it must not carry the target it was withdrawn for.
        Assert.DoesNotContain("phishing.example.test", body, StringComparison.OrdinalIgnoreCase);
    }

    [RequiresDockerFact]
    public async Task Resolve_ExpiredLinkWithAnExpiredUrl_Redirects302ToIt()
    {
        string host = TestSeed.UniqueHost("expired-302");
        Guid tenantId = await TestSeed.TenantAsync(Database, "expired-302", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        _ = await TestSeed.LinkAsync(
            Database,
            tenantId,
            domainId,
            "lastyear",
            "https://example.test/campaign",
            expiresAt: DateTimeOffset.UnixEpoch.AddYears(40),
            expiredUrl: "https://example.test/campaign-has-ended",
            cancellationToken: Ct);

        using HttpResponseMessage response = await GetAsync(host, "lastyear", UserAgents.DesktopChrome);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);
        Assert.Equal("https://example.test/campaign-has-ended", response.Headers.Location?.ToString());
    }

    [RequiresDockerFact]
    public async Task Resolve_ExpiredLinkWithoutAnExpiredUrl_IsIndistinguishableFromOneThatNeverExisted()
    {
        string host = TestSeed.UniqueHost("expired-404");
        Guid tenantId = await TestSeed.TenantAsync(Database, "expired-404", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        _ = await TestSeed.LinkAsync(
            Database,
            tenantId,
            domainId,
            "lastyear",
            "https://example.test/campaign",
            expiresAt: DateTimeOffset.UnixEpoch.AddYears(40),
            cancellationToken: Ct);

        KyberwareTestHost<EdgeOptions> edge = StartEdge();
        using HttpClient client = edge.CreateDirectClient();

        using HttpResponseMessage expired = await GetAsync(client, host, "lastyear", UserAgents.DesktopChrome);
        using HttpResponseMessage missing = await GetAsync(client, host, "neverexisted", UserAgents.DesktopChrome);

        Assert.Equal(HttpStatusCode.NotFound, expired.StatusCode);
        await AssertIndistinguishableAsync(missing, expired);
    }

    [RequiresDockerFact]
    public async Task Resolve_LinkWhoseStoredRulesCannotBeRead_IsACached404RatherThanA503()
    {
        // A routing_rules document that does not deserialize is a data problem in one row, not an
        // outage. It used to escape the store as an exception: the edge answered 503, cached nothing
        // and queried the row again on every request. It is now the ordinary 404, cached like any
        // other link that does not serve, until the link is written again.
        string host = TestSeed.UniqueHost("rules-unreadable");
        Guid tenantId = await TestSeed.TenantAsync(Database, "rules-unreadable", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        long linkId = await TestSeed.LinkAsync(
            Database,
            tenantId,
            domainId,
            "broken",
            "https://example.test/broken",
            """[{"id": "default", "then": {"action": "teleport"}}]""",
            cancellationToken: Ct);

        KyberwareTestHost<EdgeOptions> edge = StartEdge();
        using HttpClient client = edge.CreateDirectClient();

        using (HttpResponseMessage broken = await GetAsync(client, host, "broken", UserAgents.DesktopChrome))
        using (HttpResponseMessage missing = await GetAsync(client, host, "neverexisted", UserAgents.DesktopChrome))
        {
            Assert.Equal(HttpStatusCode.NotFound, broken.StatusCode);
            await AssertIndistinguishableAsync(missing, broken);
        }

        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE links SET routing_rules = $2::jsonb WHERE id = $1",
            [linkId, TestRules.WebDefault()],
            Ct);

        // Still 404: the answer came from the cache, not from another query of the row.
        using (HttpResponseMessage cached = await GetAsync(client, host, "broken", UserAgents.DesktopChrome))
        {
            Assert.Equal(HttpStatusCode.NotFound, cached.StatusCode);
        }

        // A write through the control plane invalidates the entry, and the repaired rules serve.
        await edge.Services
            .GetRequiredService<ILinkCacheInvalidator>()
            .InvalidateLinkAsync(host, "broken", Ct);

        using HttpResponseMessage repaired = await GetAsync(client, host, "broken", UserAgents.DesktopChrome);

        Assert.Equal(HttpStatusCode.Found, repaired.StatusCode);
        Assert.Equal("https://example.test/broken", repaired.Headers.Location?.GetLeftPart(UriPartial.Path));
    }

    [RequiresDockerFact]
    public async Task Resolve_FacebookExternalHit_Serves200HtmlWithOpenGraphTagsAndNoCampaignClick()
    {
        string host = TestSeed.UniqueHost("og-preview");
        Guid tenantId = await TestSeed.TenantAsync(Database, "og-preview", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        long linkId = await TestSeed.LinkAsync(
            Database,
            tenantId,
            domainId,
            "shared",
            "https://example.test/shared",
            ogJson: """{"title":"Autumn sale","description":"Everything, half price","image_url":"https://cdn.example.test/a.png"}""",
            cancellationToken: Ct);

        using HttpResponseMessage response = await GetAsync(host, "shared", UserAgents.FacebookExternalHit);

        // A crawler does not follow a 30x reliably and runs no script, so a redirected preview comes
        // out blank. It gets the document.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);

        string body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Contains("""property="og:title""", body, StringComparison.Ordinal);
        Assert.Contains("Autumn sale", body, StringComparison.Ordinal);
        Assert.Contains("""property="og:image""", body, StringComparison.Ordinal);
        Assert.Contains("""name="twitter:card""", body, StringComparison.Ordinal);

        // The click is recorded — the preview happened and the rules were evaluated — but it is
        // recorded as a bot, and every campaign report filters is_bot = false by default.
        // That is what "no record in campaign statistics" means in a schema that keeps the row.
        await Eventually.TrueAsync(
            async () => await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM click_events WHERE link_id = $1",
                [linkId],
                Ct) == 1L,
            "the crawler's click event to reach the click stream",
            Ct);

        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM click_events WHERE link_id = $1 AND is_bot = true AND decision = 'preview'",
                [linkId],
                Ct));

        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM click_events WHERE link_id = $1 AND is_bot = false",
                [linkId],
                Ct));
    }

    [RequiresDockerTheory]
    [InlineData(UserAgents.FacebookExternalHit)]
    [InlineData("Twitterbot/1.0")]
    [InlineData("Slackbot-LinkExpanding 1.0 (+https://api.slack.com/robots)")]
    [InlineData("LinkedInBot/1.0 (compatible; Mozilla/5.0; Jakarta Commons-HttpClient/3.1)")]
    [InlineData("Mozilla/5.0 (compatible; Discordbot/2.0; +https://discordapp.com)")]
    [InlineData("WhatsApp/2.23.20.0 A")]
    [InlineData("TelegramBot (like TwitterBot)")]
    public async Task Resolve_ForEveryLinkPreviewFetcher_Serves200HtmlWithOpenGraphTags(string userAgent)
    {
        // The crawler check is the one part of device testing that can be automated. Each of
        // these fetchers renders a preview from the document and none of them follows a redirect
        // reliably, so a 30x here is a blank card in somebody's chat client.
        string host = TestSeed.UniqueHost("crawlers");
        Guid tenantId = await TestSeed.TenantAsync(Database, "crawlers", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        _ = await TestSeed.LinkAsync(
            Database,
            tenantId,
            domainId,
            "preview",
            "https://example.test/preview",
            ogJson: """{"title":"Shared link","description":"A description"}""",
            cancellationToken: Ct);

        using HttpResponseMessage response = await GetAsync(host, "preview", userAgent);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);

        string body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Contains("""property="og:title""", body, StringComparison.Ordinal);
        Assert.Contains("Shared link", body, StringComparison.Ordinal);
    }

    [RequiresDockerTheory]
    [InlineData(UserAgents.FacebookExternalHit)]
    [InlineData(UserAgents.Googlebot)]
    public async Task Resolve_CrawlerOnABlockedLink_Returns410WithoutTheTarget(string userAgent)
    {
        // The social fetchers cannot be confirmed, so anybody can send facebookexternalhit and be
        // treated as one; a verified search crawler is a genuine one. Neither gets past a block: the
        // rules decide first, and the Open Graph document, whose anchor would carry the destination
        // the rule withholds, is only ever served in place of a redirect.
        string host = TestSeed.UniqueHost("crawler-blocked");
        Guid tenantId = await TestSeed.TenantAsync(Database, "crawler-blocked", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        long linkId = await TestSeed.LinkAsync(
            Database,
            tenantId,
            domainId,
            "switchedoff",
            "https://withheld.example.test/target",
            TestRules.KillSwitch(),
            ogJson: """{"title":"Withheld sale","description":"Not for this audience"}""",
            cancellationToken: Ct);

        using HttpResponseMessage response = await GetAsync(host, "switchedoff", userAgent);

        await AssertBlockPageWithoutTheTargetAsync(response);

        await Eventually.TrueAsync(
            async () => await ClickCountAsync(linkId) == 1L,
            "the crawler's click event to reach the click stream",
            Ct);

        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM click_events WHERE link_id = $1 AND is_bot = true AND decision = 'blocked'",
                [linkId],
                Ct));
    }

    [RequiresDockerFact]
    public async Task Resolve_CrawlerMatchingAConditionalBlock_Returns410WithoutTheTarget()
    {
        // Language stands in for geography: the test edge has no GeoIP database, and both are
        // conditions the crawler's own request decides.
        string host = TestSeed.UniqueHost("crawler-geo-blocked");
        Guid tenantId = await TestSeed.TenantAsync(Database, "crawler-geo-blocked", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        _ = await TestSeed.LinkAsync(
            Database,
            tenantId,
            domainId,
            "regional",
            "https://withheld.example.test/target",
            TestRules.BlockLanguage("sk"),
            ogJson: """{"title":"Withheld sale"}""",
            cancellationToken: Ct);

        using HttpResponseMessage response = await GetAsync(host, "regional", UserAgents.FacebookExternalHit, acceptLanguage: "sk-SK");

        await AssertBlockPageWithoutTheTargetAsync(response);
    }

    [RequiresDockerFact]
    public async Task Resolve_CrawlerTheBlockDoesNotMatch_StillGetsTheOpenGraphDocument()
    {
        // The same rule set for a crawler the block does not apply to: the rules send it to the web
        // target, so it gets the preview in place of that redirect.
        string host = TestSeed.UniqueHost("crawler-not-blocked");
        Guid tenantId = await TestSeed.TenantAsync(Database, "crawler-not-blocked", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        _ = await TestSeed.LinkAsync(
            Database,
            tenantId,
            domainId,
            "regional",
            "https://served.example.test/target",
            TestRules.BlockLanguage("sk"),
            ogJson: """{"title":"Served sale"}""",
            cancellationToken: Ct);

        using HttpResponseMessage response = await GetAsync(host, "regional", UserAgents.FacebookExternalHit, acceptLanguage: "en-GB");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        string body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Contains("""property="og:title""", body, StringComparison.Ordinal);
        Assert.Contains("Served sale", body, StringComparison.Ordinal);
        Assert.Contains("https://served.example.test/target", body, StringComparison.Ordinal);
    }

    [RequiresDockerFact]
    public async Task Resolve_BrowserOnABlockedLink_Returns410WithNeutralCopy()
    {
        // A blocking rule is the owner's geo block, time window or kill switch, not an abuse finding,
        // so the page a refused visitor sees does not talk about abuse reports or appeals.
        string host = TestSeed.UniqueHost("browser-blocked");
        Guid tenantId = await TestSeed.TenantAsync(Database, "browser-blocked", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        _ = await TestSeed.LinkAsync(
            Database,
            tenantId,
            domainId,
            "switchedoff",
            "https://withheld.example.test/target",
            TestRules.KillSwitch(),
            cancellationToken: Ct);

        using HttpResponseMessage response = await GetAsync(host, "switchedoff", UserAgents.DesktopChrome);

        await AssertBlockPageWithoutTheTargetAsync(response);

        string body = await response.Content.ReadAsStringAsync(Ct);

        foreach (string quarantineCopy in new[] { "abuse", "appeal", "Digital Services Act" })
        {
            Assert.DoesNotContain(quarantineCopy, body, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// The block page: 410 HTML, no redirect, no Open Graph document, and no trace of the destination
    /// the rule withholds.
    /// </summary>
    private static async Task AssertBlockPageWithoutTheTargetAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);

        string body = await response.Content.ReadAsStringAsync(Ct);

        Assert.Contains("kyberware-page-blocked", body, StringComparison.Ordinal);
        Assert.DoesNotContain("og:title", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Withheld sale", body, StringComparison.Ordinal);
        Assert.DoesNotContain("withheld.example.test", body, StringComparison.OrdinalIgnoreCase);
    }

    [RequiresDockerFact]
    public async Task Resolve_QueryParameters_AreForwardedByTheAllowlistWithTheClickIdAdded()
    {
        string host = TestSeed.UniqueHost("query-forward");
        Guid tenantId = await TestSeed.TenantAsync(Database, "query-forward", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        _ = await TestSeed.LinkAsync(
            Database,
            tenantId,
            domainId,
            "forwarded",
            "https://example.test/landing",
            utmJson: """{"utm_medium":"default-medium"}""",
            cancellationToken: Ct);

        // dl_consent=all is the consent management platform's signal. Without it the tenant's full
        // mode still yields no click-id linking, because ePrivacy art. 5(3) needs the visitor's own
        // signal and not the operator's configuration.
        using HttpResponseMessage response = await GetAsync(
            host,
            "forwarded?utm_source=newsletter&fbclid=fb-123&not_on_the_list=evil&dl_consent=all",
            UserAgents.DesktopChrome);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);

        string location = Assert.IsType<Uri>(response.Headers.Location).ToString();

        Assert.StartsWith("https://example.test/landing", location, StringComparison.Ordinal);

        // On the allowlist, so forwarded.
        Assert.Contains("utm_source=newsletter", location, StringComparison.Ordinal);
        Assert.Contains("fbclid=fb-123", location, StringComparison.Ordinal);

        // The link's own default, kept where the request said nothing.
        Assert.Contains("utm_medium=default-medium", location, StringComparison.Ordinal);

        // Our own click identifier, added last.
        Assert.Contains("dl_cid=", location, StringComparison.Ordinal);

        // Not on the allowlist, so it never reaches the target — and neither does the consent
        // parameter, which is ours and not the target's business.
        Assert.DoesNotContain("not_on_the_list", location, StringComparison.Ordinal);
        Assert.DoesNotContain("evil", location, StringComparison.Ordinal);
        Assert.DoesNotContain("dl_consent", location, StringComparison.Ordinal);
    }

    [RequiresDockerFact]
    public async Task Resolve_WithoutAConsentSignal_ForwardsUtmButNeverTheClickId()
    {
        // The same request without the consent signal. The tenant is on full, so the operator has
        // enabled attribution — and the visitor still has not consented to it, and Full with no
        // consent signal behaves like AggregateOnly.
        string host = TestSeed.UniqueHost("query-noconsent");
        Guid tenantId = await TestSeed.TenantAsync(Database, "query-noconsent", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "noconsent", "https://example.test/landing", cancellationToken: Ct);

        using HttpResponseMessage response = await GetAsync(
            host,
            "noconsent?utm_source=newsletter",
            UserAgents.DesktopChrome);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);

        string location = Assert.IsType<Uri>(response.Headers.Location).ToString();

        Assert.Contains("utm_source=newsletter", location, StringComparison.Ordinal);
        Assert.DoesNotContain("dl_cid=", location, StringComparison.Ordinal);
    }

    [RequiresDockerFact]
    public async Task Resolve_WithATargetInAQueryParameter_IgnoresItCompletely()
    {
        // The open redirect. The target comes from the stored rule set and from nowhere
        // else, which is a structural property of RoutingUrlBuilder — it only ever edits the query
        // component of the stored URL — rather than a filter that could be got past.
        string host = TestSeed.UniqueHost("target-param");
        Guid tenantId = await TestSeed.TenantAsync(Database, "target-param", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "safe", "https://example.test/landing", cancellationToken: Ct);

        using HttpResponseMessage response = await GetAsync(
            host,
            "safe?to=https%3A%2F%2Fevil.example%2F&url=https%3A%2F%2Fevil.example%2F&redirect_uri=https%3A%2F%2Fevil.example%2F",
            UserAgents.DesktopChrome);

        Assert.Equal(HttpStatusCode.Found, response.StatusCode);

        string location = Assert.IsType<Uri>(response.Headers.Location).ToString();

        Assert.StartsWith("https://example.test/landing", location, StringComparison.Ordinal);
        Assert.DoesNotContain("evil.example", location, StringComparison.Ordinal);
    }

    [RequiresDockerFact]
    public async Task Resolve_WithThePreviewParameter_DecidesEverythingAndRecordsNoClick()
    {
        string host = TestSeed.UniqueHost("preview");
        Guid tenantId = await TestSeed.TenantAsync(Database, "preview", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        long linkId = await TestSeed.LinkAsync(Database, tenantId, domainId, "previewed", "https://example.test/landing", cancellationToken: Ct);

        KyberwareTestHost<EdgeOptions> edge = StartEdge();
        using HttpClient client = edge.CreateDirectClient();

        using HttpResponseMessage preview = await GetAsync(client, host, "previewed?_dl=preview", UserAgents.DesktopChrome);

        Assert.Equal(HttpStatusCode.Found, preview.StatusCode);

        // A real request afterwards, so that the wait below has something to wait for and the
        // assertion is "one click, not two" rather than "no click yet".
        using HttpResponseMessage real = await GetAsync(client, host, "previewed", UserAgents.DesktopChrome);

        Assert.Equal(HttpStatusCode.Found, real.StatusCode);

        await Eventually.TrueAsync(
            async () => await ClickCountAsync(linkId) >= 1L,
            "the real request's click event to reach the click stream",
            Ct);

        Assert.Equal(1L, await ClickCountAsync(linkId));
    }

    /// <summary>Counts the click events recorded for a link.</summary>
    private async Task<long> ClickCountAsync(long linkId) =>
        await Sql.ScalarAsync<long>(
            Database.DataSource,
            "SELECT count(*) FROM click_events WHERE link_id = $1",
            [linkId],
            Ct);

    /// <summary>Issues one resolve request against a freshly started edge.</summary>
    private async Task<HttpResponseMessage> GetAsync(
        string host,
        string pathAndQuery,
        string userAgent,
        string? acceptLanguage = null)
    {
        KyberwareTestHost<EdgeOptions> edge = StartEdge();
        using HttpClient client = edge.CreateDirectClient();

        return await GetAsync(client, host, pathAndQuery, userAgent, acceptLanguage);
    }

    /// <summary>Issues one resolve request through an existing client.</summary>
    private static async Task<HttpResponseMessage> GetAsync(
        HttpClient client,
        string host,
        string pathAndQuery,
        string userAgent,
        string? acceptLanguage = null)
    {
        using HttpRequestMessage request = new(
            HttpMethod.Get,
            new Uri(string.Create(CultureInfo.InvariantCulture, $"http://{host}/{pathAndQuery}")));

        request.Headers.UserAgent.ParseAdd(userAgent);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));

        if (acceptLanguage is not null)
        {
            request.Headers.AcceptLanguage.ParseAdd(acceptLanguage);
        }

        return await client.SendAsync(request, Ct);
    }
}
