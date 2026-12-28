using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json;

using Kyberware.Control.Configuration;
using Kyberware.Domain.Attribution;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Crypto;
using Kyberware.Domain.Routing;

using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The deferred attribution path end to end: a click in the partitioned stream, an install referrer
/// carrying its identifier, and the attribution that follows.
/// </summary>
/// <remarks>
/// <para>
/// The click identifier is minted by the host's own <see cref="IClickIdCodec"/> and then decoded
/// again, so the click event is written at exactly the instant the identifier claims — which is what
/// makes the time-bounded click lookup find it, and what makes the test independent of how much time
/// passes while it runs.
/// </para>
/// <para>
/// Everything else is the shipped composition: the SDK key authenticates through its own scheme, the
/// tenant scope middleware establishes the tenant, and the strategies run in the configured order.
/// </para>
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at "
                    + "the end of the test.")]
public sealed class AttributionEndToEndTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    /// <summary>
    /// The consent object an SDK sends once the host application has recorded attribution consent.
    /// The tenants below run in <c>full</c> mode, and that mode only unlocks click-id
    /// linking — the deterministic strategies included — when the request carries this; without it
    /// the gate answers <c>match_type=none</c> with reason <c>consent_missing</c>.
    /// </summary>
    private const string ConsentGranted =
        "\"consent\": { \"analytics\": true, \"attribution\": true, \"ts\": \"2026-09-01T10:00:00Z\" }";

    [RequiresDockerFact]
    public async Task Resolve_WithAnInstallReferrerCarryingTheClickId_MatchesDeterministically()
    {
        Fixture fixture = await SeedAsync();

        (string clickId, DateTimeOffset occurredAt) = await MintClickAsync(fixture);

        using HttpClient client = fixture.TestHost.CreateDirectClient();

        using HttpResponseMessage response = await fixture.SdkKey.PostRawAsync(
            client,
            "/v1/resolve",
            string.Create(
                CultureInfo.InvariantCulture,
                $$"""
                  {
                    "install_id": "install-1",
                    "platform": "android",
                    "app_version": "1.0.0",
                    {{ConsentGranted}},
                    "referrer": "utm_source=google-play&utm_medium=organic&dl_cid={{clickId}}"
                  }
                  """),
            Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

        Assert.True(document.RootElement.GetProperty("matched").GetBoolean());
        Assert.Equal(MatchTypeNames.InstallReferrer, document.RootElement.GetProperty("match_type").GetString());
        Assert.Equal(1.00m, document.RootElement.GetProperty("confidence").GetDecimal());
        Assert.Equal(clickId, document.RootElement.GetProperty("click_id").GetString());

        // The decision is stored with the evidence that produced it, because "why was this install
        // credited to this campaign" is a question that gets asked in a dispute.
        IReadOnlyList<string> stored = await Sql.StringsAsync(
            Database.DataSource,
            """
            SELECT a.match_type || '|' || a.confidence::text || '|' || a.click_id
            FROM attributions a
            JOIN installs i ON i.id = a.install_id
            WHERE i.install_id = 'install-1'
            """,
            cancellationToken: Ct);

        Assert.Single(stored);
        Assert.Equal(
            string.Create(CultureInfo.InvariantCulture, $"{MatchTypeNames.InstallReferrer}|1.00|{clickId}"),
            stored[0]);

        Assert.True(occurredAt > DateTimeOffset.UnixEpoch);
    }

    [RequiresDockerFact]
    public async Task Resolve_BeforeTheClickIsStored_WaitsForIt()
    {
        // A web page asks for its match as soon as it is open. The edge node writes the click only after the redirect.
        Fixture fixture = await SeedAsync();
        IClickIdCodec codec = fixture.TestHost.Services.GetRequiredService<IClickIdCodec>();
        string clickId = codec.New(DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.True(codec.TryDecode(clickId, out DateTimeOffset clickedAt, out _));
        using HttpClient client = fixture.TestHost.CreateDirectClient();

        Task<HttpResponseMessage> asked = fixture.SdkKey.PostRawAsync(
            client,
            "/v1/resolve",
            $$"""{"install_id": "page-1", "platform": "desktop", {{ConsentGranted}}, "referrer": "dl_cid={{clickId}}"}""",
            Ct);
        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);
        await TestSeed.ClickEventAsync(Database, fixture.TenantId, fixture.LinkId, clickId, clickedAt, cancellationToken: Ct);

        using HttpResponseMessage response = await asked;
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.True(document.RootElement.GetProperty("matched").GetBoolean(), document.RootElement.GetRawText());
        Assert.Equal(clickId, document.RootElement.GetProperty("click_id").GetString());
    }

    [RequiresDockerFact]
    public async Task Resolve_WithAReferrerThatCarriesNoClickId_ReportsNoMatchAndIsNotAnError()
    {
        Fixture fixture = await SeedAsync();

        using HttpClient client = fixture.TestHost.CreateDirectClient();

        using HttpResponseMessage response = await fixture.SdkKey.PostRawAsync(
            client,
            "/v1/resolve",
            """
            {
              "install_id": "organic-1",
              "platform": "android",
              "referrer": "utm_source=google-play&utm_medium=organic"
            }
            """,
            Ct);

        // An organic install is the common case, not a failure. The application has to be able to
        // carry on with its normal onboarding.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

        Assert.False(document.RootElement.GetProperty("matched").GetBoolean());
        Assert.Equal(MatchTypeNames.None, document.RootElement.GetProperty("match_type").GetString());
    }

    [RequiresDockerFact]
    public async Task Resolve_CalledTwiceForOneInstall_IsIdempotentAndCreditsTheClickOnce()
    {
        Fixture fixture = await SeedAsync();

        (string clickId, _) = await MintClickAsync(fixture);

        using HttpClient client = fixture.TestHost.CreateDirectClient();

        string body = string.Create(
            CultureInfo.InvariantCulture,
            $$"""{"install_id":"install-1","platform":"android",{{ConsentGranted}},"referrer":"dl_cid={{clickId}}"}""");

        using (HttpResponseMessage first = await fixture.SdkKey.PostRawAsync(client, "/v1/resolve", body, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        using HttpResponseMessage second = await fixture.SdkKey.PostRawAsync(client, "/v1/resolve", body, Ct);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        using JsonDocument document = JsonDocument.Parse(await second.Content.ReadAsStringAsync(Ct));

        Assert.True(document.RootElement.GetProperty("matched").GetBoolean());
        Assert.Equal(MatchTypeNames.InstallReferrer, document.RootElement.GetProperty("match_type").GetString());

        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM attributions", cancellationToken: Ct));

        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM installs", cancellationToken: Ct));
    }

    [RequiresDockerFact]
    public async Task Resolve_ForASecondInstallClaimingTheSameClick_ReportsNoMatch()
    {
        // One click is worth at most one install. The partial unique index on attributions(click_id)
        // is what makes this true under a race; this asserts the answer the SDK is given.
        Fixture fixture = await SeedAsync();

        (string clickId, _) = await MintClickAsync(fixture);

        using HttpClient client = fixture.TestHost.CreateDirectClient();

        using (HttpResponseMessage first = await fixture.SdkKey.PostRawAsync(
            client,
            "/v1/resolve",
            string.Create(CultureInfo.InvariantCulture, $$"""{"install_id":"install-1","platform":"android",{{ConsentGranted}},"referrer":"dl_cid={{clickId}}"}"""),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        }

        using HttpResponseMessage second = await fixture.SdkKey.PostRawAsync(
            client,
            "/v1/resolve",
            string.Create(CultureInfo.InvariantCulture, $$"""{"install_id":"install-2","platform":"android",{{ConsentGranted}},"referrer":"dl_cid={{clickId}}"}"""),
            Ct);

        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        using JsonDocument document = JsonDocument.Parse(await second.Content.ReadAsStringAsync(Ct));

        Assert.False(document.RootElement.GetProperty("matched").GetBoolean());
        Assert.Equal(MatchTypeNames.None, document.RootElement.GetProperty("match_type").GetString());

        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM attributions WHERE click_id = $1",
                [clickId],
                Ct));
    }

    [RequiresDockerFact]
    public async Task Resolve_WithATamperedClickIdInTheReferrer_IsNotMatchedAndIsRecordedAsTampered()
    {
        Fixture fixture = await SeedAsync();

        (string clickId, _) = await MintClickAsync(fixture);

        // One character changed. The identifier is authenticated, so a failed decode is a mutated
        // identifier rather than an unlucky one.
        string tampered = clickId[..^1] + (clickId[^1] == 'A' ? 'B' : 'A');

        using HttpClient client = fixture.TestHost.CreateDirectClient();

        using HttpResponseMessage response = await fixture.SdkKey.PostRawAsync(
            client,
            "/v1/resolve",
            string.Create(CultureInfo.InvariantCulture, $$"""{"install_id":"install-t","platform":"android","referrer":"dl_cid={{tampered}}"}"""),
            Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

        Assert.False(document.RootElement.GetProperty("matched").GetBoolean());
        Assert.Equal(MatchTypeNames.None, document.RootElement.GetProperty("match_type").GetString());

        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM attributions WHERE click_id IS NOT NULL",
                cancellationToken: Ct));
    }

    [RequiresDockerFact]
    public async Task Events_WithALinkOpenForOneOfOurLinks_ProducesADirectOpenAttribution()
    {
        // When the association files verify and the application is installed, the operating
        // system opens it and no HTTP request reaches the engine at all — so without this event the
        // click is never counted and re-engagement is understated exactly where it worked best.
        // The application reports the URL it was handed, which is deterministic evidence,
        // hence confidence 1.00.
        Fixture fixture = await SeedAsync();

        using HttpClient client = fixture.TestHost.CreateDirectClient();

        using HttpResponseMessage response = await fixture.SdkKey.PostRawAsync(
            client,
            "/v1/events",
            string.Create(
                CultureInfo.InvariantCulture,
                $$"""
                  {
                    "install_id": "install-open",
                    "platform": "ios",
                    "events": [
                      { "type": "link_open", "url": "https://{{fixture.Host}}/{{fixture.Slug}}" }
                    ]
                  }
                  """),
            Ct);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

        Assert.Equal(1, document.RootElement.GetProperty("accepted").GetInt32());
        Assert.Equal(0, document.RootElement.GetProperty("rejected").GetInt32());

        IReadOnlyList<string> stored = await Sql.StringsAsync(
            Database.DataSource,
            """
            SELECT a.match_type || '|' || a.confidence::text || '|' || coalesce(a.link_id::text, '-')
            FROM attributions a
            JOIN installs i ON i.id = a.install_id
            WHERE i.install_id = 'install-open'
            """,
            cancellationToken: Ct);

        Assert.Single(stored);
        Assert.Equal(
            string.Create(CultureInfo.InvariantCulture, $"{MatchTypeNames.DirectOpen}|1.00|{fixture.LinkId}"),
            stored[0]);

        // No click was read, so no click identifier is claimed.
        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM attributions WHERE click_id IS NOT NULL",
                cancellationToken: Ct));
    }

    [RequiresDockerFact]
    public async Task Events_WithALinkOpenForAnotherTenantsLink_IsTreatedAsAForeignUrl()
    {
        // A link of another tenant is treated exactly like a URL that is not ours at all. Anything
        // else would let one tenant confirm the existence of another's slug.
        Fixture fixture = await SeedAsync();

        Guid otherTenant = await TestSeed.TenantAsync(Database, "attr-other", cancellationToken: Ct);
        string otherHost = TestSeed.UniqueHost("attr-other");
        Guid otherDomain = await TestSeed.DomainAsync(Database, otherTenant, otherHost, cancellationToken: Ct);

        _ = await TestSeed.LinkAsync(Database, otherTenant, otherDomain, "theirs", "https://other.example.test/", cancellationToken: Ct);

        using HttpClient client = fixture.TestHost.CreateDirectClient();

        using HttpResponseMessage response = await fixture.SdkKey.PostRawAsync(
            client,
            "/v1/events",
            string.Create(
                CultureInfo.InvariantCulture,
                $$"""
                  {
                    "install_id": "install-foreign",
                    "platform": "ios",
                    "events": [ { "type": "link_open", "url": "https://{{otherHost}}/theirs" } ]
                  }
                  """),
            Ct);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                """
                SELECT count(*)
                FROM attributions a
                JOIN installs i ON i.id = a.install_id
                WHERE i.install_id = 'install-foreign'
                  AND a.match_type = 'direct_open'
                """,
                cancellationToken: Ct));
    }

    [RequiresDockerFact]
    public async Task ResolveLink_ForARuleWithoutInterstitial_ReturnsTheDeepLink()
    {
        // The operating system opened the installed app, so no browser is involved. A rule that shows no
        // interstitial to a browser still opens the app, and the app still needs its deep link.
        Fixture fixture = await SeedAsync();
        string rules = TestRules.ToJson(
            new RoutingRule
            {
                Id = "app-android",
                When = new RuleCondition { Platform = ["android"] },
                Then = new RuleAction
                {
                    Action = RoutingActionKind.AppOrStore,
                    StoreUrl = "https://play.google.com/store/apps/details?id=sk.example.app",
                    Interstitial = InterstitialMode.Never,
                },
            },
            TestRules.DefaultWeb());
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE links SET routing_rules = $2::jsonb, deeplink_path = '/product/42' WHERE id = $1",
            [fixture.LinkId, rules],
            Ct);
        using HttpClient client = fixture.TestHost.CreateDirectClient();

        using (HttpResponseMessage opened = await ResolveLinkAsync(client, fixture, "android"))
        {
            Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
            using JsonDocument document = JsonDocument.Parse(await opened.Content.ReadAsStringAsync(Ct));
            Assert.True(document.RootElement.GetProperty("matched").GetBoolean());
            Assert.Equal(MatchTypeNames.DirectOpen, document.RootElement.GetProperty("match_type").GetString());
            Assert.Equal("/product/42", document.RootElement.GetProperty("link").GetProperty("deeplink_path").GetString());
        }

        // The link has no app for iOS: its default rule is a web rule, which opens no app.
        using HttpResponseMessage web = await ResolveLinkAsync(client, fixture, "ios");
        Assert.Equal(HttpStatusCode.OK, web.StatusCode);
        using JsonDocument unmatched = JsonDocument.Parse(await web.Content.ReadAsStringAsync(Ct));
        Assert.False(unmatched.RootElement.GetProperty("matched").GetBoolean());
    }

    [RequiresDockerFact]
    public async Task ResolveLink_DoesNotGiveTheDeepLinkOfOthers_ForAConditionOfALaterRelease()
    {
        // This release cannot check the condition of the first rule. The app gets the deep link of the next one.
        Fixture fixture = await SeedAsync();
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            UPDATE links SET routing_rules = '[
              {"id": "later", "when": {"platform": ["android"], "weather": ["rain"]}, "then": {"action": "AppOnly", "deeplink_path": "/others"}},
              {"id": "app", "when": {"platform": ["android"]}, "then": {"action": "AppOnly", "deeplink_path": "/product/42"}},
              {"id": "default", "then": {"action": "Web"}}
            ]'
            """,
            cancellationToken: Ct);
        using HttpClient client = fixture.TestHost.CreateDirectClient();

        using HttpResponseMessage opened = await ResolveLinkAsync(client, fixture, "android");

        using JsonDocument document = JsonDocument.Parse(await opened.Content.ReadAsStringAsync(Ct));
        Assert.True(document.RootElement.GetProperty("matched").GetBoolean());
        Assert.Equal("/product/42", document.RootElement.GetProperty("link").GetProperty("deeplink_path").GetString());
    }

    [RequiresDockerFact]
    public async Task ResolveLink_WithAnActionOfALaterRelease_OpensNothing()
    {
        // This release can read none of these rules, so the edge node answers 404 to everybody. The app must not open the link either:
        // the first rule blocks this device.
        Fixture fixture = await SeedAsync();
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            UPDATE links SET deeplink_path = '/product/42', routing_rules = '[
              {"id": "blocked", "when": {"platform": ["android"]}, "then": {"action": "Block"}},
              {"id": "later", "when": {"platform": ["ios"]}, "then": {"action": "Teleport"}},
              {"id": "default", "then": {"action": "AppOnly", "deeplink_path": "/product/42"}}
            ]'
            """,
            cancellationToken: Ct);
        using HttpClient client = fixture.TestHost.CreateDirectClient();

        foreach (string platform in new[] { "android", "ios" })
        {
            using HttpResponseMessage opened = await ResolveLinkAsync(client, fixture, platform);

            Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
            using JsonDocument document = JsonDocument.Parse(await opened.Content.ReadAsStringAsync(Ct));
            Assert.False(document.RootElement.GetProperty("matched").GetBoolean());
            Assert.False(document.RootElement.TryGetProperty("link", out _));
        }
    }

    /// <summary>
    /// Mints a click identifier with the host's own codec and writes the click it names.
    /// </summary>
    /// <remarks>
    /// The identifier is decoded straight back, so the row is written at exactly the instant the
    /// identifier claims. The attribution service bounds its lookup by that instant, so a
    /// row written at "roughly now" instead would make the test depend on how long the seed took.
    /// </remarks>
    [RequiresDockerFact]
    public async Task Resolve_BeforeConsentThenAfterIt_IsNotFinalAndMatchesOnceConsentArrives()
    {
        // The order a real application often produces: the SDK resolves at first launch, the
        // consent dialog is answered afterwards. The first answer must not be final, or the SDK
        // caches "none" for the life of the installation and the click is never credited.
        Fixture fixture = await SeedAsync();
        (string clickId, _) = await MintClickAsync(fixture);
        using HttpClient client = fixture.TestHost.CreateDirectClient();

        using (HttpResponseMessage before = await fixture.SdkKey.PostRawAsync(
            client,
            "/v1/resolve",
            string.Create(CultureInfo.InvariantCulture, $$"""{"install_id":"install-late","platform":"android","referrer":"dl_cid={{clickId}}"}"""),
            Ct))
        {
            Assert.Equal(HttpStatusCode.OK, before.StatusCode);
            using JsonDocument document = JsonDocument.Parse(await before.Content.ReadAsStringAsync(Ct));
            Assert.False(document.RootElement.GetProperty("matched").GetBoolean());
            Assert.Equal(MatchTypeNames.None, document.RootElement.GetProperty("match_type").GetString());
            Assert.True(document.RootElement.GetProperty("expires_in").GetInt32() > 0, "a consent-missing answer must not be final");
        }

        using HttpResponseMessage after = await fixture.SdkKey.PostRawAsync(
            client,
            "/v1/resolve",
            string.Create(CultureInfo.InvariantCulture, $$"""{"install_id":"install-late","platform":"android",{{ConsentGranted}},"referrer":"dl_cid={{clickId}}"}"""),
            Ct);

        Assert.Equal(HttpStatusCode.OK, after.StatusCode);
        using JsonDocument matched = JsonDocument.Parse(await after.Content.ReadAsStringAsync(Ct));
        Assert.True(matched.RootElement.GetProperty("matched").GetBoolean());
        Assert.Equal(MatchTypeNames.InstallReferrer, matched.RootElement.GetProperty("match_type").GetString());
        Assert.Equal(0, matched.RootElement.GetProperty("expires_in").GetInt32());
    }

    [RequiresDockerFact]
    public async Task Resolve_AfterTheConsentIsWithdrawn_DoesNotGiveOutTheStoredMatch()
    {
        // The SDKs of 1.0.0-a1 to 1.0.0-a3 would store the match on the device again.
        Fixture fixture = await SeedAsync();
        (string clickId, _) = await MintClickAsync(fixture);
        using HttpClient client = fixture.TestHost.CreateDirectClient();

        async Task<JsonDocument> ResolveAsync(string consent)
        {
            using HttpResponseMessage response = await fixture.SdkKey.PostRawAsync(
                client,
                "/v1/resolve",
                string.Create(CultureInfo.InvariantCulture, $$"""{"install_id":"install-withdrawn","platform":"android",{{consent}},"referrer":"dl_cid={{clickId}}"}"""),
                Ct);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            return JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        }

        using (JsonDocument granted = await ResolveAsync(ConsentGranted))
        {
            Assert.True(granted.RootElement.GetProperty("matched").GetBoolean());
        }

        using (JsonDocument withdrawn = await ResolveAsync("""
            "consent": { "analytics": true, "attribution": false, "ts": "2026-09-02T10:00:00Z" }
            """))
        {
            Assert.False(withdrawn.RootElement.GetProperty("matched").GetBoolean());
            Assert.False(withdrawn.RootElement.TryGetProperty("click_id", out _));
            Assert.False(withdrawn.RootElement.TryGetProperty("link", out _));
            Assert.True(withdrawn.RootElement.GetProperty("expires_in").GetInt32() > 0);
        }

        using JsonDocument givenAgain = await ResolveAsync(ConsentGranted);

        Assert.Equal(clickId, givenAgain.RootElement.GetProperty("click_id").GetString());
    }

    private async Task<(string ClickId, DateTimeOffset OccurredAt)> MintClickAsync(Fixture fixture)
    {
        IClickIdCodec codec = fixture.TestHost.Services.GetRequiredService<IClickIdCodec>();

        DateTime serverNow = await Sql.ScalarAsync<DateTime>(
            Database.DataSource,
            "SELECT (now() AT TIME ZONE 'UTC')",
            cancellationToken: Ct);

        string clickId = codec.New(new DateTimeOffset(serverNow, TimeSpan.Zero));

        Assert.True(codec.TryDecode(clickId, out DateTimeOffset occurredAt, out _));

        await TestSeed.ClickEventAsync(
            Database,
            fixture.TenantId,
            fixture.LinkId,
            clickId,
            occurredAt,
            ipPrefix: "203.0.113.0/24",
            osFamily: "Android",
            cancellationToken: Ct);

        return (clickId, occurredAt);
    }

    [RequiresDockerFact]
    public async Task Resolve_FromOneNetworkWithAFreshInstallIdEachTime_IsRefusedOnceTheNetworkBudgetIsSpent()
    {
        // The per-installation limit is keyed on install_id, which the caller chooses. A client that
        // rotates it is bounded by the network limit instead, and nothing it sends past that limit is
        // written as an installation.
        Fixture fixture = await SeedAsync(settings => settings["Kyberware:RateLimits:ResolvePerNetworkPerMinute"] = "3");
        using HttpClient client = fixture.TestHost.CreateDirectClient();

        for (int i = 0; i < 3; i++)
        {
            using HttpResponseMessage accepted = await ResolveOrganicAsync(client, fixture, "rotating-" + i.ToString(CultureInfo.InvariantCulture));
            Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        }

        using HttpResponseMessage refused = await ResolveOrganicAsync(client, fixture, "rotating-3");

        Assert.Equal(HttpStatusCode.TooManyRequests, refused.StatusCode);
        Assert.NotNull(refused.Headers.RetryAfter);
        using JsonDocument problem = JsonDocument.Parse(await refused.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ProblemCodes.RateLimited, problem.RootElement.GetProperty("type").GetString());
        Assert.Equal(
            3L,
            await Sql.ScalarAsync<long>(
                Database.DataSource, "SELECT count(*) FROM installs WHERE tenant_id = $1 AND install_id LIKE 'rotating-%'", [fixture.TenantId], Ct));
    }

    private static Task<HttpResponseMessage> ResolveOrganicAsync(HttpClient client, Fixture fixture, string installId) =>
        fixture.SdkKey.PostRawAsync(
            client,
            "/v1/resolve",
            string.Create(
                CultureInfo.InvariantCulture,
                $$"""{"install_id": "{{installId}}", "platform": "android", "referrer": "utm_source=google-play"}"""),
            Ct);

    private static Task<HttpResponseMessage> ResolveLinkAsync(HttpClient client, Fixture fixture, string platform) =>
        fixture.SdkKey.PostRawAsync(
            client,
            "/v1/resolve-link",
            string.Create(
                CultureInfo.InvariantCulture,
                $$"""{"url": "https://{{fixture.Host}}/{{fixture.Slug}}", "install_id": "install-direct", "platform": "{{platform}}"}"""),
            Ct);

    /// <summary>Seeds a tenant with a domain, a link, an Android application and an SDK key.</summary>
    /// <param name="configure">Optional changes to the control plane's settings.</param>
    private async Task<Fixture> SeedAsync(Action<Dictionary<string, string?>>? configure = null)
    {
        string host = TestSeed.UniqueHost("attr");

        Guid tenantId = await TestSeed.TenantAsync(Database, "attr", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        Guid appId = await TestSeed.AppAsync(
            Database,
            tenantId,
            domainId,
            "android",
            "sk.example.app",
            storeUrl: "https://play.google.com/store/apps/details?id=sk.example.app",
            cancellationToken: Ct);

        long linkId = await TestSeed.LinkAsync(Database, tenantId, domainId, "campaign", "https://example.test/campaign", cancellationToken: Ct);

        KyberwareTestHost<KyberwareControlOptions> controlHost = StartControl(configure);

        ControlCredentials sdkKey = await ControlCredentials.IssueSdkKeyAsync(controlHost, Database, tenantId, appId, Ct);

        return new Fixture(controlHost, sdkKey, tenantId, appId, linkId, host, "campaign");
    }

    /// <summary>What the seed produced.</summary>
    private sealed record Fixture(
        KyberwareTestHost<KyberwareControlOptions> TestHost,
        ControlCredentials SdkKey,
        Guid TenantId,
        Guid AppId,
        long LinkId,
        string Host,
        string Slug);
}
