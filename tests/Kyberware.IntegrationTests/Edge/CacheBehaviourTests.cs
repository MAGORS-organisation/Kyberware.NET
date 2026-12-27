using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;

using Kyberware.Control.Configuration;
using Kyberware.Domain.Ports;
using Kyberware.Edge.Configuration;
using Kyberware.Edge.WellKnown;
using Kyberware.Persistence.Fast.Caching;

using Microsoft.Extensions.DependencyInjection;

using StackExchange.Redis;

namespace Kyberware.IntegrationTests.Edge;

/// <summary>
/// The two-level link cache: what a control-plane change costs before the edge sees it, and how the
/// edge is told.
/// </summary>
/// <remarks>
/// <para>
/// There are two mechanisms and they answer different questions. Invalidation is the fast path: the
/// control plane drops the entry by key or by host tag and the next request reads through. Expiry is
/// the backstop for everything the control plane could not reach — another instance's L1, a message
/// that was lost — and it is what bounds the staleness a deployment tolerates.
/// </para>
/// <para>
/// Both are asserted, because a deployment that relied on invalidation alone would go stale forever
/// the first time a notification was dropped, and one that relied on expiry alone would take the
/// whole window to publish a correction to a phishing link.
/// </para>
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The hosts are handed to KyberwareIntegrationTest.DisposeWithTest, which disposes them "
                    + "at the end of the test.")]
public sealed class CacheBehaviourTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    [RequiresDockerFact]
    public async Task LinkChange_AfterTheControlPlaneInvalidatesIt_IsServedImmediately()
    {
        string host = TestSeed.UniqueHost("cache-invalidate");
        Guid tenantId = await TestSeed.TenantAsync(Database, "cache-invalidate", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        long linkId = await TestSeed.LinkAsync(Database, tenantId, domainId, "moving", "https://example.test/before", cancellationToken: Ct);

        KyberwareTestHost<EdgeOptions> edge = StartEdge();
        using HttpClient client = edge.CreateDirectClient();

        using (HttpResponseMessage before = await GetAsync(client, host, "moving"))
        {
            Assert.Equal("https://example.test/before", before.Headers.Location?.ToString());
        }

        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE links SET target_url = 'https://example.test/after' WHERE id = $1",
            [linkId],
            Ct);

        // Still the old target: the snapshot is cached, which is the whole point of the cache.
        using (HttpResponseMessage stale = await GetAsync(client, host, "moving"))
        {
            Assert.Equal("https://example.test/before", stale.Headers.Location?.ToString());
        }

        await edge.Services
            .GetRequiredService<ILinkCacheInvalidator>()
            .InvalidateLinkAsync(host, "moving", Ct);

        using HttpResponseMessage after = await GetAsync(client, host, "moving");

        Assert.Equal("https://example.test/after", after.Headers.Location?.ToString());
    }

    [RequiresDockerFact]
    public async Task LinkChange_WithNoInvalidationAtAll_IsServedOnceTheConfiguredWindowElapses()
    {
        // The backstop. Configured down to a second so the test can wait for it; in a deployment it
        // is Kyberware:Edge:Cache:L1Seconds and L2Minutes, and this asserts that the window is honoured
        // rather than that any particular number is right.
        string host = TestSeed.UniqueHost("cache-expiry");
        Guid tenantId = await TestSeed.TenantAsync(Database, "cache-expiry", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        long linkId = await TestSeed.LinkAsync(Database, tenantId, domainId, "expiring", "https://example.test/before", cancellationToken: Ct);

        // L1 only. With a shared level in play the window would be L2Minutes, whose smallest legal
        // value is a minute — too long to wait for and no more informative.
        KyberwareTestHost<EdgeOptions> edge = StartEdge(
            settings => settings["Kyberware:Edge:Cache:L1Seconds"] = "1",
            valkey: string.Empty);

        using HttpClient client = edge.CreateDirectClient();

        using (HttpResponseMessage before = await GetAsync(client, host, "expiring"))
        {
            Assert.Equal("https://example.test/before", before.Headers.Location?.ToString());
        }

        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE links SET target_url = 'https://example.test/after' WHERE id = $1",
            [linkId],
            Ct);

        await Eventually.TrueAsync(
            async () =>
            {
                using HttpResponseMessage response = await GetAsync(client, host, "expiring");

                return string.Equals(
                    response.Headers.Location?.ToString(),
                    "https://example.test/after",
                    StringComparison.Ordinal);
            },
            "the one second L1 window to elapse and the new target to be served",
            Ct,
            TimeSpan.FromSeconds(15));
    }

    [RequiresDockerFact]
    public async Task AssociationDocument_AfterTheHostIsInvalidated_IsRegenerated()
    {
        // A rule change reaches the association file within fifteen minutes. The expiry is
        // the backstop; the host tag is the mechanism, and it is what makes the change immediate.
        string host = TestSeed.UniqueHost("cache-aasa");
        Guid tenantId = await TestSeed.TenantAsync(Database, "cache-aasa", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        KyberwareTestHost<EdgeOptions> edge = StartEdge();
        using HttpClient client = edge.CreateDirectClient();

        using (HttpResponseMessage before = await client.GetAsync(AasaUri(host), Ct))
        {
            Assert.Equal(HttpStatusCode.NotFound, before.StatusCode);
        }

        _ = await TestSeed.AppAsync(
            Database,
            tenantId,
            domainId,
            "ios",
            "sk.example.app",
            "TEAM123456",
            cancellationToken: Ct);

        await edge.Services
            .GetRequiredService<ILinkCacheInvalidator>()
            .InvalidateHostAsync(host, Ct);

        using HttpResponseMessage after = await client.GetAsync(AasaUri(host), Ct);

        Assert.Equal(HttpStatusCode.OK, after.StatusCode);

        string body = await after.Content.ReadAsStringAsync(Ct);

        Assert.Contains("TEAM123456.sk.example.app", body, StringComparison.Ordinal);
    }

    [RequiresDockerTheory]
    [InlineData("a tenant")]
    [InlineData("a domain")]
    [InlineData("a domain that gives up its own")]
    public async Task ConsentMode_ChangedByAnOwner_AppliesToTheNextClicks(string of)
    {
        // The consent mode is part of every cached snapshot. An edge node that is not told about a new one keeps
        // collecting under the old one for as long as its entries live.
        string host = TestSeed.UniqueHost("cache-consent");
        bool givesUp = of == "a domain that gives up its own";
        (string before, string after) = givesUp ? ("off", "aggregate_only") : ("aggregate_only", "off");
        Guid tenantId = await TestSeed.TenantAsync(Database, "cache-consent", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, givesUp ? "off" : null, cancellationToken: Ct);
        long linkId = await TestSeed.LinkAsync(Database, tenantId, domainId, "quiet", "https://example.test/", cancellationToken: Ct);

        KyberwareTestHost<EdgeOptions> edge = StartEdge();
        using HttpClient visitor = edge.CreateDirectClient();
        KyberwareTestHost<KyberwareControlOptions> control = StartControl();
        ControlCredentials owner = await ControlCredentials.IssueApiKeyAsync(control, Database, tenantId, "owner", Ct);
        using HttpClient client = control.CreateDirectClient();

        await ListensForChangesAsync(edge);

        await ClickUntilRecordedAsync(before);

        (string path, string json) = of == "a tenant"
            ? ("/api/v1/tenants/me", """{"consent_mode": "off"}""")
            : ("/api/v1/domains/" + domainId, givesUp ? """{"consent_mode_override": null}""" : """{"consent_mode_override": "off"}""");

        using (HttpResponseMessage changed = await owner.PatchRawAsync(client, path, json, Ct))
        {
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        }

        // The deadline is a third of the 30 s for which the node would serve the old snapshot without the message.
        await ClickUntilRecordedAsync(after);

        Task ClickUntilRecordedAsync(string mode) => Eventually.TrueAsync(
            async () =>
            {
                using HttpResponseMessage click = await GetAsync(visitor, host, "quiet");

                return await Sql.ScalarAsync<bool>(
                    Database.DataSource,
                    "SELECT EXISTS (SELECT 1 FROM click_events WHERE link_id = $1 AND consent_mode = $2)",
                    [linkId, mode],
                    Ct);
            },
            "a click event with the consent mode " + mode,
            Ct);
    }

    [RequiresDockerFact]
    public async Task Change_ThatTheReadReplicaGetsLate_ReachesTheVisitorsAFewSecondsLater()
    {
        // A database of its own stands for the replica, and it gets the changes when the test says so. A visitor who
        // comes before that puts the old value into both cache levels again, after the node dropped it.
        TestDatabase replica = await Infrastructure.CreateDatabaseAsync(Ct);
        DisposeWithTest(replica);

        string host = TestSeed.UniqueHost("cache-replica");
        Guid tenantId = await TestSeed.TenantAsync(replica, "cache-replica", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(replica, tenantId, host, cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(replica, tenantId, domainId, "one-link", "https://example.test/before", cancellationToken: Ct);

        string otherHost = TestSeed.UniqueHost("cache-replica");
        Guid otherTenantId = await TestSeed.TenantAsync(replica, "cache-replica-2", cancellationToken: Ct);
        Guid otherDomainId = await TestSeed.DomainAsync(replica, otherTenantId, otherHost, cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(replica, otherTenantId, otherDomainId, "all-links", "https://example.test/before", cancellationToken: Ct);

        KyberwareTestHost<EdgeOptions> edge = StartEdge(settings => settings["ConnectionStrings:PostgresRead"] = replica.EdgeConnectionString);
        using HttpClient client = edge.CreateDirectClient();
        await ListensForChangesAsync(edge);

        ILinkCacheInvalidator invalidator = edge.Services.GetRequiredService<ILinkCacheInvalidator>();
        await invalidator.InvalidateLinkAsync(host, "one-link", Ct);
        await invalidator.InvalidateTenantAsync(otherTenantId, Ct);

        // Long enough for the node to apply the messages, and too short for the second time.
        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);
        Assert.Equal("https://example.test/before", await TargetAsync(host, "one-link"));
        Assert.Equal("https://example.test/before", await TargetAsync(otherHost, "all-links"));

        _ = await Sql.ExecuteAsync(replica.DataSource, "UPDATE links SET target_url = 'https://example.test/after'", [], Ct);

        // The deadline is a third of the 30 s for which the node would keep the old value in its memory.
        await Eventually.TrueAsync(
            async () => await TargetAsync(host, "one-link") == "https://example.test/after"
                && await TargetAsync(otherHost, "all-links") == "https://example.test/after",
            "the new targets of both links",
            Ct);

        async Task<string?> TargetAsync(string linkHost, string slug)
        {
            using HttpResponseMessage response = await GetAsync(client, linkHost, slug);

            return response.Headers.Location?.ToString();
        }
    }

    [RequiresDockerFact]
    public async Task CachedSnapshot_SurvivesARestartOfTheEdgeBecauseTheSharedLevelHoldsIt()
    {
        // In a scaled-out deployment L2 is what absorbs the cold start of a new replica. A second host
        // over the same Valkey has to find the snapshot without going back to PostgreSQL.
        string host = TestSeed.UniqueHost("cache-l2");
        Guid tenantId = await TestSeed.TenantAsync(Database, "cache-l2", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        long linkId = await TestSeed.LinkAsync(Database, tenantId, domainId, "shared", "https://example.test/shared", cancellationToken: Ct);

        KyberwareTestHost<EdgeOptions> first = StartEdge();
        using (HttpClient firstClient = first.CreateDirectClient())
        using (HttpResponseMessage warm = await GetAsync(firstClient, host, "shared"))
        {
            Assert.Equal(HttpStatusCode.Found, warm.StatusCode);
        }

        // Change the row behind the cache. A second instance that reaches PostgreSQL would see the
        // new value; one that reads the shared cache sees the old one, which is what proves L2 was
        // consulted rather than the database.
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE links SET target_url = 'https://example.test/changed' WHERE id = $1",
            [linkId],
            Ct);

        KyberwareTestHost<EdgeOptions> second = StartEdge();
        using HttpClient secondClient = second.CreateDirectClient();

        using HttpResponseMessage fromL2 = await GetAsync(secondClient, host, "shared");

        Assert.Equal("https://example.test/shared", fromL2.Headers.Location?.ToString());
    }

    /// <summary>
    /// During a rolling upgrade, the edge nodes of two releases read the same rules from the same second cache level. This release
    /// does not know a condition of the later one: it must not send visitors to a target that is meant for others, it must block
    /// whoever the rule can block, and it must leave the condition in the shared level for the nodes of the later release.
    /// </summary>
    [RequiresDockerFact]
    public async Task AConditionOfALaterRelease_StaysInTheSharedLevel_AndOnlyARuleThatBlocksApplies()
    {
        const string fallback = "https://example.test/everybody";
        string host = TestSeed.UniqueHost("cache-later");
        Guid tenantId = await TestSeed.TenantAsync(Database, "cache-later", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);

        foreach ((string slug, string action) in ((string, string)[])[("routed", "Web"), ("blocked", "Block")])
        {
            _ = await TestSeed.LinkAsync(
                Database,
                tenantId,
                domainId,
                slug,
                fallback,
                $$$"""
                   [{"id": "later", "when": {"platform": ["desktop"], "weather": ["rain"]}, "then": {"action": "{{{action}}}", "url": "https://example.test/others"}},
                    {"id": "default", "then": {"action": "Web"}}]
                   """,
                cancellationToken: Ct);
        }

        // The first visit of the first node reads the database. Its next one reads the first level, and the second node the shared one.
        for (int node = 0; node < 2; node++)
        {
            KyberwareTestHost<EdgeOptions> edge = StartEdge();
            using HttpClient client = edge.CreateDirectClient();

            for (int visit = 0; visit < 2; visit++)
            {
                using HttpResponseMessage routed = await GetAsync(client, host, "routed");
                using HttpResponseMessage blocked = await GetAsync(client, host, "blocked");

                Assert.Equal(fallback, routed.Headers.Location?.ToString());
                Assert.Equal(HttpStatusCode.Gone, blocked.StatusCode);
            }

            // From now on, the database would give a different answer.
            _ = await Sql.ExecuteAsync(
                Database.DataSource, "UPDATE links SET routing_rules = '[]' WHERE domain_id = $1", [domainId], Ct);

            RedisValue shared = await edge.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase()
                .HashGetAsync("kyberware:" + LinkCacheKeys.Link(host, "routed"), "data");
            Assert.Contains("\"weather\":[\"rain\"]", (string?)shared, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// A node of this release cannot read a rule set with an action of a later release, and it answers <c>404</c>. The nodes of both
    /// releases use the same shared level. This node must not put its empty rule set there, because the nodes that know the action
    /// would then answer <c>404</c> too.
    /// </summary>
    [RequiresDockerFact]
    public async Task RulesThatThisReleaseCannotRead_StayOutOfTheSharedLevel()
    {
        string host = TestSeed.UniqueHost("cache-unread");
        Guid tenantId = await TestSeed.TenantAsync(Database, "cache-unread", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        const string later = """[{"id": "default", "then": {"action": "Teleport", "url": "https://example.test/later"}}]""";
        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "later", "https://example.test/", later, cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "known", "https://example.test/", cancellationToken: Ct);
        KyberwareTestHost<EdgeOptions> edge = StartEdge();
        using HttpClient client = edge.CreateDirectClient();

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(client, host, "later"));
        Assert.Equal(HttpStatusCode.Found, await StatusAsync(client, host, "known"));

        IDatabase shared = edge.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        Assert.False(await shared.KeyExistsAsync("kyberware:" + LinkCacheKeys.Link(host, "later")));
        Assert.True(await shared.KeyExistsAsync("kyberware:" + LinkCacheKeys.Link(host, "known")));

        // The node keeps the answer in its own level, so a visit does not cost a query each time.
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE links SET routing_rules = $1::jsonb", [TestRules.WebDefault()], Ct);
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(client, host, "later"));
    }

    /// <summary>
    /// The other direction: a node of the later release put the entry into the shared level. This node cannot read the entry, and it
    /// must answer from the database and not with an error.
    /// </summary>
    [RequiresDockerFact]
    public async Task AnEntryThatThisReleaseCannotRead_IsReplacedByTheDatabase_ButOnlyInTheOwnLevel()
    {
        string host = TestSeed.UniqueHost("cache-foreign");
        Guid tenantId = await TestSeed.TenantAsync(Database, "cache-foreign", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        string key = "kyberware:" + LinkCacheKeys.Link(host, "later");
        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "later", "https://example.test/", cancellationToken: Ct);
        KyberwareTestHost<EdgeOptions> first = StartEdge();
        using (HttpClient client = first.CreateDirectClient())
        {
            Assert.Equal(HttpStatusCode.Found, await StatusAsync(client, host, "later"));
        }

        // The new name has the same length, because the entry says how long it is.
        IDatabase shared = first.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        string entry = Encoding.Latin1.GetString((byte[])(await shared.HashGetAsync(key, "data"))!);
        string later = entry.Replace("\"action\":\"Web\"", "\"action\":\"Zap\"", StringComparison.Ordinal);
        Assert.NotEqual(entry, later);
        _ = await shared.HashSetAsync(key, "data", Encoding.Latin1.GetBytes(later));
        _ = await Sql.ExecuteAsync(
            Database.DataSource, """UPDATE links SET routing_rules = '[{"id": "default", "then": {"action": "Zap"}}]'""", cancellationToken: Ct);

        KyberwareTestHost<EdgeOptions> second = StartEdge();
        using HttpClient visitor = second.CreateDirectClient();

        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(visitor, host, "later"));

        // The second visit does not ask the database again, and the nodes of the later release still find their entry.
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE links SET routing_rules = $1::jsonb", [TestRules.WebDefault()], Ct);
        Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(visitor, host, "later"));
        Assert.Equal(later, Encoding.Latin1.GetString((byte[])(await shared.HashGetAsync(key, "data"))!));
    }

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, string host, string slug)
    {
        using HttpResponseMessage response = await GetAsync(client, host, slug);

        return response.StatusCode;
    }

    /// <summary>Waits for the subscription, which the node makes in the background after its start.</summary>
    private static Task ListensForChangesAsync(KyberwareTestHost<EdgeOptions> edge)
    {
        ISubscriber subscriber = edge.Services.GetRequiredService<IConnectionMultiplexer>().GetSubscriber();

        return Eventually.TrueAsync(
            () => Task.FromResult(
                subscriber.SubscribedEndpoint(RedisChannel.Literal(LinkCacheInvalidator.InvalidationChannel)) is not null),
            "the edge node to listen for changes",
            Ct);
    }

    /// <summary>The association file's address on a host.</summary>
    private static Uri AasaUri(string host) =>
        new(string.Create(CultureInfo.InvariantCulture, $"http://{host}{WellKnownPaths.AppleAppSiteAssociation}"));

    /// <summary>Issues one resolve request.</summary>
    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string host, string slug)
    {
        using HttpRequestMessage request = new(
            HttpMethod.Get,
            new Uri(string.Create(CultureInfo.InvariantCulture, $"http://{host}/{slug}")));

        request.Headers.UserAgent.ParseAdd(UserAgents.DesktopChrome);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}
