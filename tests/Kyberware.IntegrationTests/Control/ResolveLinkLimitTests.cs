using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json;

using Kyberware.Control.Configuration;
using Kyberware.Domain.Contracts;

using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.IntegrationTests.Control;

/// <summary>A client that sends a new <c>install_id</c> with each call has a limit too, and it cannot test slugs.</summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class ResolveLinkLimitTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    [RequiresDockerFact]
    public async Task ANewInstallationForEachCall_DoesNotGetPastTheLimitOfTheNetwork()
    {
        (HttpClient client, ControlCredentials key, string host) = await SeedAsync(limit: 60);

        List<HttpStatusCode> answers = await AskAsync(client, key, 61, i => ($"https://{host}/campaign", $"install-{i}"));

        Assert.Equal(60, answers.Count(HttpStatusCode.OK));
        Assert.Equal(HttpStatusCode.TooManyRequests, answers[^1]);
    }

    [RequiresDockerFact]
    public async Task ManyUnknownSlugs_CloseTheRouteForTheNetwork_AlsoForASlugThatExists()
    {
        // 60 / 30 = 2 unknown slugs.
        (HttpClient client, ControlCredentials key, string host) = await SeedAsync(limit: 60);

        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests],
            await AskAsync(client, key, 4, i => ($"https://{host}/{(i == 3 ? "campaign" : "guess-" + i)}", $"install-{i}")));
    }

    /// <summary>Each of these calls starts before the first one is charged, and still only ten of them get an answer.</summary>
    [RequiresDockerFact]
    public async Task UnknownSlugsAtTheSameTime_GetNoMoreAnswersThanOneAfterTheOther()
    {
        // 300 / 30 = 10 unknown slugs.
        (HttpClient client, ControlCredentials key, string host) = await SeedAsync(limit: 300);

        // The verification of a key takes much processor time, and the key is in the cache afterwards. Without this call,
        // a slow machine would verify it a hundred times, and Valkey would seem to hang.
        Assert.Equal([HttpStatusCode.OK], await AskAsync(client, key, 1, _ => ($"https://{host}/campaign", "install")));

        List<HttpStatusCode>[] answers = await Task.WhenAll(Enumerable.Range(0, 100).Select(
            i => AskAsync(client, key, 1, _ => ($"https://{host}/guess-{i}", $"install-{i}"))));

        Assert.Equal(10, answers.Count(static answer => answer[0] == HttpStatusCode.OK));
        Assert.Equal(90, answers.Count(static answer => answer[0] == HttpStatusCode.TooManyRequests));
    }

    /// <summary>
    /// An app that asks for the link and reports the open names the slug two times, and many people of a mobile network can
    /// tap the same deleted link. This is no guessing.
    /// </summary>
    [RequiresDockerFact]
    public async Task ManyPeopleWhoTapTheSameDeletedLink_CostTheirNetworkOneSlug()
    {
        // 60 / 30 = 2 unknown slugs.
        (HttpClient client, ControlCredentials key, string host) = await SeedAsync(limit: 60);
        string deleted = $"https://{host}/deleted";
        string campaign = $"https://{host}/campaign";

        for (int i = 0; i < 15; i++)
        {
            string installId = $"install-{i}";
            Assert.Equal([HttpStatusCode.OK], await AskAsync(client, key, 1, _ => (deleted, installId)));
            Assert.Equal((1, 0), await SendOpensAsync(client, key, installId, deleted));
        }

        Assert.Equal([HttpStatusCode.OK], await AskAsync(client, key, 1, _ => (campaign, "install")));
        Assert.Equal((1, 0), await SendOpensAsync(client, key, "install", campaign));
        Assert.True(await IsMatchedAsync(client, key, "install"));
    }

    /// <summary>
    /// An open of a slug that exists makes a match, and <c>/v1/resolve</c> can tell the match to the client. So a batch of
    /// opens is a test of slugs too, and it has the same budget. The event itself keeps its link, because no answer tells it.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData(9, true)]
    [InlineData(10, false)]
    public async Task ABatchOfOpens_FindsNoMoreSlugsThanCallsOfThisRoute(int position, bool found)
    {
        // 300 / 30 = 10 unknown slugs.
        (HttpClient client, ControlCredentials key, string host) = await SeedAsync(limit: 300);

        Assert.Equal((100, 0), await SendOpensAsync(client, key, "install", Guesses(host, campaignAt: position)));
        Assert.Equal(found, await IsMatchedAsync(client, key, "install"));
        Assert.Equal((1L, 1L, found ? 1L : 0L), await CountAsync());

        // The guesses of the batch closed this route too, and a new installation in the next batch finds nothing.
        Assert.Equal([HttpStatusCode.TooManyRequests], await AskAsync(client, key, 1, _ => ($"https://{host}/campaign", "install-2")));
        Assert.Equal((100, 0), await SendOpensAsync(client, key, "install-2", Guesses(host, campaignAt: 0)));
        Assert.False(await IsMatchedAsync(client, key, "install-2"));
        Assert.Equal((2L, 2L, found ? 1L : 0L), await CountAsync());

        async Task<(long Links, long Urls, long Matches)> CountAsync() => (
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM sdk_events WHERE link_id IS NOT NULL", cancellationToken: Ct),
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM sdk_events WHERE url IS NOT NULL", cancellationToken: Ct),
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM attributions WHERE match_type = 'direct_open'", cancellationToken: Ct));
    }

    /// <summary>
    /// The name of a campaign is one more query, and only the answer of this route has it. If an open read it too, the time
    /// of its answer would tell a slug with a campaign from a slug that does not exist, also when the budget is spent.
    /// </summary>
    [RequiresDockerFact]
    public async Task TheNameOfTheCampaign_IsInTheAnswer_AndAnOpenDoesNotReadIt()
    {
        (HttpClient client, ControlCredentials key, string host) = await SeedAsync(limit: 60);
        Guid campaignId = await Sql.ScalarAsync<Guid>(
            Database.DataSource, "INSERT INTO campaigns (tenant_id, name) VALUES ($1, 'Winter') RETURNING id", [key.TenantId], Ct);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "UPDATE links SET campaign_id = $1, routing_rules = $2::jsonb WHERE slug = 'campaign'",
            [campaignId, TestRules.IosAppOrStore("https://apps.apple.com/app/id1")],
            Ct);

        using HttpResponseMessage response = await key.PostRawAsync(
            client, "/v1/resolve-link", $$"""{"url": "https://{{host}}/campaign", "install_id": "install", "platform": "ios"}""", Ct);
        using JsonDocument answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal("Winter", answer.RootElement.GetProperty("link").GetProperty("campaign").GetString());

        // Each query for a campaign fails from here on.
        _ = await Sql.ExecuteAsync(Database.DataSource, "ALTER TABLE campaigns RENAME TO no_campaigns", cancellationToken: Ct);
        Assert.Equal((1, 0), await SendOpensAsync(client, key, "install", $"https://{host}/campaign"));
    }

    /// <summary>
    /// The answer about a link that nobody can open is the one about a slug that does not exist. So it takes the same place in the
    /// budget, in each of the three routes, and the audience of one ended campaign costs its network one place.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("old")]
    [InlineData("switched-off")]
    [InlineData("not-started")]
    [InlineData("quarantined")]
    [InlineData("never-existed")]
    public async Task ALinkThatNobodyCanOpen_CostsAsMuchAsASlugThatDoesNotExist(string slug)
    {
        // 60 / 30 = 2 unknown slugs.
        (HttpClient client, ControlCredentials key, string host) = await SeedAsync(limit: 60);
        Guid domainId = await Sql.ScalarAsync<Guid>(Database.DataSource, "SELECT id FROM domains WHERE host = $1", [host], Ct);
        _ = await TestSeed.LinkAsync(Database, key.TenantId, domainId, "switched-off", "https://example.test/", isActive: false, cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(
            Database, key.TenantId, domainId, "not-started", "https://example.test/", startsAt: DateTimeOffset.UtcNow.AddDays(1), cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(
            Database, key.TenantId, domainId, "quarantined", "https://example.test/", quarantinedAt: DateTimeOffset.UtcNow, cancellationToken: Ct);

        foreach ((int route, string address) in new[] { (0, "8.8.8.8"), (1, "9.9.9.9"), (2, "1.1.1.1") })
        {
            _ = client.DefaultRequestHeaders.Remove(AddressOfTheRequest.Header);
            client.DefaultRequestHeaders.Add(AddressOfTheRequest.Header, address);

            for (int i = 0; i < 3; i++)
            {
                await NameAsync(route, $"install-{route}-{i}");
            }

            Assert.Equal(
                [HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests],
                await AskAsync(client, key, 3, i => ($"https://{host}/{(i == 1 ? "guess" : "campaign")}", $"install-{route}-ask-{i}")));
            Assert.Equal(HttpStatusCode.TooManyRequests, await HintAsync("campaign"));
        }

        async Task NameAsync(int route, string installId)
        {
            switch (route)
            {
                case 0:
                    Assert.Equal([HttpStatusCode.OK], await AskAsync(client, key, 1, _ => ($"https://{host}/{slug}", installId)));
                    break;
                case 1:
                    Assert.Equal((1, 0), await SendOpensAsync(client, key, installId, $"https://{host}/{slug}"));
                    break;
                default:
                    Assert.Equal(HttpStatusCode.NotFound, await HintAsync(slug));
                    break;
            }
        }

        async Task<HttpStatusCode> HintAsync(string named)
        {
            using HttpResponseMessage response = await key.PostRawAsync(
                client,
                "/v1/login-hints",
                $$$"""{"login_key": "account", "url": "https://{{{host}}}/{{{named}}}", "consent": {"analytics": true, "attribution": true}}""",
                Ct);

            return response.StatusCode;
        }
    }

    [RequiresDockerFact]
    public async Task TheHostOfSomebodyElse_AndADomainThatIsSwitchedOff_AreNoGuess()
    {
        (HttpClient client, ControlCredentials key, string host) = await SeedAsync(limit: 60);
        string switchedOff = TestSeed.UniqueHost("resolve-link-off");
        _ = await TestSeed.DomainAsync(Database, key.TenantId, switchedOff, isActive: false, cancellationToken: Ct);

        List<HttpStatusCode> answers = await AskAsync(client, key, 30, i => (
            (i % 3) switch
            {
                0 => $"https://{host}/old",
                1 => $"https://somebody-else.example.test/s{i}",
                _ => $"https://{switchedOff}/s{i}",
            },
            $"install-{i}"));

        Assert.All(answers, static answer => Assert.Equal(HttpStatusCode.OK, answer));
    }

    /// <summary>
    /// A private address is a proxy whose headers the control plane does not trust, or a relay. It says nothing about the client,
    /// so all these clients of a tenant share 20 times the budget of one network. A client with a public address has its own.
    /// </summary>
    [RequiresDockerFact]
    public async Task ThePrivateAddresses_ShareTwentyTimesTheBudgetOfOneNetwork()
    {
        // 30 / 30 = 1 unknown slug for one network.
        (HttpClient client, ControlCredentials key, string host) = await SeedAsync(limit: 30);

        Assert.Equal(10, await CountAnswersAsync("172.28.0.5", 10));
        Assert.Equal(10, await CountAnswersAsync("10.7.7.7", 12));
        Assert.Equal(0, await CountAnswersAsync("::ffff:192.168.1.10", 1));
        Assert.Equal((1, 0), await SendOpensAsync(client, key, "install", $"https://{host}/campaign"));
        Assert.False(await IsMatchedAsync(client, key, "install"));

        // The addresses for documentation, for example 203.0.113.7, are not public.
        Assert.Equal(1, await CountAnswersAsync("8.8.8.8", 2));

        async Task<int> CountAnswersAsync(string address, int slugs)
        {
            _ = client.DefaultRequestHeaders.Remove(AddressOfTheRequest.Header);
            client.DefaultRequestHeaders.Add(AddressOfTheRequest.Header, address);

            return (await AskAsync(client, key, slugs, i => ($"https://{host}/{Guid.NewGuid():N}", $"install-{address.Replace(':', '-')}-{i}")))
                .Count(HttpStatusCode.OK);
        }
    }

    /// <summary>A relay in a private network has many users behind one address, and its operator can switch a limit off.</summary>
    [RequiresDockerFact]
    public async Task Zero_SwitchesTheLimitOff_AlsoForAPrivateAddress()
    {
        (HttpClient client, ControlCredentials key, string host) = await SeedAsync(limit: 0);
        client.DefaultRequestHeaders.Add(AddressOfTheRequest.Header, "172.28.0.5");

        List<HttpStatusCode> answers = await AskAsync(client, key, 40, i => ($"https://{host}/guess-{i}", $"install-{i}"));

        Assert.All(answers, static answer => Assert.Equal(HttpStatusCode.OK, answer));
        Assert.Equal((100, 0), await SendOpensAsync(client, key, "install", Guesses(host, campaignAt: 99)));
        Assert.True(await IsMatchedAsync(client, key, "install"));
    }

    /// <summary>Asks for one slug after the other. A refusal says when the client can try again.</summary>
    private static async Task<List<HttpStatusCode>> AskAsync(
        HttpClient client, ControlCredentials key, int count, Func<int, (string Url, string InstallId)> call)
    {
        List<HttpStatusCode> answers = [];

        for (int i = 0; i < count; i++)
        {
            (string url, string installId) = call(i);
            using HttpResponseMessage response = await key.PostRawAsync(
                client, "/v1/resolve-link", $$"""{"url": "{{url}}", "install_id": "{{installId}}", "platform": "ios"}""", Ct);
            answers.Add(response.StatusCode);

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                Assert.InRange(response.Headers.RetryAfter?.Delta ?? TimeSpan.Zero, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(1));
                using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
                Assert.Equal(ProblemCodes.RateLimited, problem.RootElement.GetProperty("type").GetString());
            }
        }

        return answers;
    }

    /// <summary>The URLs of a full batch: one of a slug that exists, and the others of slugs that do not.</summary>
    private static string[] Guesses(string host, int campaignAt) =>
        [.. Enumerable.Range(0, EventBatchDto.MaxEventsPerBatch).Select(i => $"https://{host}/{(i == campaignAt ? "campaign" : "guess-" + i)}")];

    /// <summary>Reports an open of each URL, in one batch.</summary>
    private static async Task<(int Accepted, int Rejected)> SendOpensAsync(
        HttpClient client, ControlCredentials key, string installId, params string[] urls)
    {
        string opens = string.Join(", ", urls.Select(static url => $$"""{"type": "link_open", "url": "{{url}}"}"""));
        using HttpResponseMessage response = await key.PostRawAsync(
            client, "/v1/events", $$"""{"install_id": "{{installId}}", "platform": "ios", "events": [{{opens}}]}""", Ct);
        using JsonDocument counters = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);

        return (counters.RootElement.GetProperty("accepted").GetInt32(), counters.RootElement.GetProperty("rejected").GetInt32());
    }

    /// <summary>Asks for the match of an installation as a client does that wants to know as much as possible.</summary>
    private static async Task<bool> IsMatchedAsync(HttpClient client, ControlCredentials key, string installId)
    {
        using HttpResponseMessage response = await key.PostRawAsync(
            client,
            "/v1/resolve",
            $$$"""{"install_id": "{{{installId}}}", "platform": "ios", "consent": {"analytics": true, "attribution": true}}""",
            Ct);
        using JsonDocument answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return answer.RootElement.GetProperty("matched").GetBoolean();
    }

    private async Task<(HttpClient Client, ControlCredentials Key, string Host)> SeedAsync(int limit)
    {
        string linkHost = TestSeed.UniqueHost("resolve-link");
        Guid tenantId = await TestSeed.TenantAsync(Database, "resolve-link", "full", Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, linkHost, cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(Database, tenantId, domainId, "ios", "com.example.app", teamId: "ABCDE12345", cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "campaign", "https://example.test/", cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(
            Database, tenantId, domainId, "old", "https://example.test/", expiresAt: DateTimeOffset.UtcNow.AddDays(-1), cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(
            settings => settings["Kyberware:RateLimits:LinkResolvePerNetworkPerMinute"] = limit.ToString(CultureInfo.InvariantCulture),
            replaceServices: static services => services.AddSingleton<IStartupFilter, AddressOfTheRequest>());

        return (host.CreateDirectClient(), await ControlCredentials.IssueSdkKeyAsync(host, Database, tenantId, appId, Ct), linkHost);
    }
}

file static class Answers
{
    public static int Count(this List<HttpStatusCode> answers, HttpStatusCode wanted) => answers.Count(answer => answer == wanted);
}
