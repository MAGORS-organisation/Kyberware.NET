using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Control.Configuration;
using Kyberware.Domain.Abuse;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Ports;

using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// Each URL that the edge node can redirect to is checked before it is stored, and again later. One checker answers for each URL,
/// because a test cannot ask DNS or a reputation source.
/// </summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The host is handed to KyberwareIntegrationTest.DisposeWithTest, which disposes it at the end of the test.")]
public sealed class UrlSafetyTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const string Listed = "https://files.example/Dropper.apk";
    private const string Unlisted = "https://files.example/dropper.apk";
    private const string Store = "https://play.example/app";
    private const string Reason = "The URL is on the list of the test.";

    private readonly Checker _checker = new();

    [RequiresDockerFact]
    public async Task ATarget_ThatDiffersOnlyInTheCaseOfALetter_IsCheckedToo()
    {
        Fixture fixture = await SeedAsync("safety-case");
        using HttpClient client = fixture.Control.CreateDirectClient();
        string body = $$$"""
            {
              "domain_id": "{{{fixture.DomainId}}}", "slug": "spelling", "target_url": "{{{Unlisted}}}",
              "routing_rules": [{"id": "default", "then": {"action": "web", "url": "{{{Listed}}}"}}]
            }
            """;

        using HttpResponseMessage created = await fixture.Key.PostRawAsync(client, "/api/v1/links", body, Ct);

        await AssertRefusedAsync(created, "routing_rules[0].then.url");
        Assert.Equal([Unlisted, Listed], _checker.Checked);
    }

    [RequiresDockerFact]
    public async Task AStoreUrl_IsCheckedOnCreate_AndWhenItChanges()
    {
        Fixture fixture = await SeedAsync("safety-app");
        Guid old = await TestSeed.AppAsync(
            Database, fixture.TenantId, fixture.DomainId, "android", "sk.example.old", storeUrl: Listed, cancellationToken: Ct);
        using HttpClient client = fixture.Control.CreateDirectClient();

        using HttpResponseMessage refused = await CreateAsync("sk.example.listed", Listed);
        await AssertRefusedAsync(refused, "store_url");
        using HttpResponseMessage script = await CreateAsync("sk.example.script", "javascript:alert(1)");
        await AssertRefusedAsync(script, "store_url");
        using HttpResponseMessage created = await CreateAsync("sk.example.safe", Store);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        string safe = (string)JsonNode.Parse(await created.Content.ReadAsStringAsync(Ct))!["id"]!;

        using HttpResponseMessage changed = await PatchAsync(safe, $$"""{"custom_scheme": "other", "store_url": "{{Listed}}"}""");
        await AssertRefusedAsync(changed, "store_url");

        // The application had its URL before the control plane checked it, and a client can send the URL back with another change.
        _checker.Checked.Clear();
        using HttpResponseMessage renamed = await PatchAsync(old.ToString(), """{"custom_scheme": "first"}""");
        using HttpResponseMessage sentBack = await PatchAsync(old.ToString(), $$"""{"custom_scheme": "second", "store_url": " {{Listed}} "}""");
        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (renamed.StatusCode, sentBack.StatusCode));
        Assert.Empty(_checker.Checked);

        Assert.Equal(
            ["sk.example.old second " + Listed, "sk.example.safe " + Store],
            await Sql.StringsAsync(
                Database.DataSource,
                "SELECT concat_ws(' ', bundle_id, custom_scheme, store_url) FROM apps ORDER BY bundle_id",
                cancellationToken: Ct));

        using HttpResponseMessage cleared = await PatchAsync(old.ToString(), """{"store_url": null}""");
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null(JsonNode.Parse(await cleared.Content.ReadAsStringAsync(Ct))!["store_url"]);

        Task<HttpResponseMessage> CreateAsync(string bundleId, string storeUrl) => fixture.Key.PostRawAsync(
            client, "/api/v1/apps", $$"""{"platform": "android", "bundle_id": "{{bundleId}}", "store_url": "{{storeUrl}}"}""", Ct);

        Task<HttpResponseMessage> PatchAsync(string id, string json) =>
            fixture.Key.PatchRawAsync(client, "/api/v1/apps/" + id, json, Ct);
    }

    /// <summary>The links of the domain stay in service. A visitor gets the web URL in place of the store.</summary>
    [RequiresDockerFact]
    public async Task ThePass_RemovesAMaliciousStoreUrl_AndTheEdgeNodesUseTheWebUrl()
    {
        string host = TestSeed.UniqueHost("safety-pass");
        Guid tenantId = await TestSeed.TenantAsync(Database, "safety-pass", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, host, cancellationToken: Ct);
        Guid listed = await TestSeed.AppAsync(Database, tenantId, domainId, "android", "sk.example.app", storeUrl: Listed, cancellationToken: Ct);
        Guid other = await TestSeed.TenantAsync(Database, "safety-pass-other", cancellationToken: Ct);
        _ = await TestSeed.AppAsync(Database, other, null, "android", "sk.example.app", storeUrl: Store, cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(
            Database,
            tenantId,
            domainId,
            "app",
            "https://example.com/web",
            """[{"id": "default", "then": {"action": "store_only", "interstitial": "never"}}]""",
            cancellationToken: Ct);
        using HttpClient visitor = StartEdge().CreateDirectClient();
        Assert.StartsWith(Listed, await VisitAsync(), StringComparison.Ordinal);

        KyberwareTestHost<KyberwareControlOptions> control = StartControl(
            settings =>
            {
                KyberwareTestSettings.RunOnly(settings, "UrlReputation");
                settings["Kyberware:Workers:UrlReputation:RunAtStartup"] = "true";
            },
            replaceServices: Replace);
        using HttpClient client = control.CreateClient();

        await Eventually.TrueAsync(
            async () => (await VisitAsync()).StartsWith("https://example.com/web", StringComparison.Ordinal),
            "the removal of the store URL",
            Ct,
            TimeSpan.FromSeconds(30));
        Assert.Equal(
            [$"{tenantId} -", $"{other} {Store}"],
            (await Sql.StringsAsync(
                Database.DataSource, "SELECT tenant_id || ' ' || coalesce(store_url, '-') FROM apps", cancellationToken: Ct))
            .OrderBy(row => row.EndsWith(Store, StringComparison.Ordinal)));

        string entry = Assert.Single(await Sql.StringsAsync(
            Database.DataSource,
            "SELECT concat_ws(' ', tenant_id, actor_type, actor_id, action, subject_type, subject_id, metadata ->> 'store_url') FROM audit_log",
            cancellationToken: Ct));
        Assert.Equal($"{tenantId} system app.store_url_removed app {listed} {Listed}", entry);

        async Task<string> VisitAsync()
        {
            using HttpRequestMessage request = new(HttpMethod.Get, new Uri($"http://{host}/app"));
            request.Headers.UserAgent.ParseAdd(UserAgents.AndroidChrome);
            using HttpResponseMessage visited = await visitor.SendAsync(request, Ct);

            return visited.Headers.Location?.ToString() ?? visited.StatusCode.ToString();
        }
    }

    [RequiresDockerFact]
    public async Task ThePass_LeavesAStoreUrl_WhenTheOperatorDecidesAlone()
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "safety-manual", cancellationToken: Ct);
        _ = await TestSeed.AppAsync(Database, tenantId, null, "android", "sk.example.app", storeUrl: Listed, cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> control = StartControl(
            settings =>
            {
                KyberwareTestSettings.RunOnly(settings, "UrlReputation");
                settings["Kyberware:Workers:UrlReputation:RunAtStartup"] = "true";
                settings["Kyberware:Abuse:AutoQuarantineOnMaliciousRecheck"] = "false";
            },
            replaceServices: Replace);
        using HttpClient client = control.CreateClient();

        await Eventually.TrueAsync(() => Task.FromResult(!_checker.Checked.IsEmpty), "the check of the URL", Ct, TimeSpan.FromSeconds(30));
        await control.DisposeAsync();

        Assert.Equal([Listed], await Sql.StringsAsync(Database.DataSource, "SELECT store_url FROM apps", cancellationToken: Ct));
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response, string member)
    {
        string text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, text);
        JsonNode problem = JsonNode.Parse(text)!;
        Assert.Equal(ProblemCodes.UnsafeTarget, (string?)problem["type"]);
        Assert.Equal(member, Assert.Single(problem["errors"]!.AsObject()).Key);
    }

    private void Replace(IServiceCollection services) => services.AddSingleton<IUrlSafetyChecker>(_checker);

    private async Task<Fixture> SeedAsync(string name)
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, name, cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost(name), cancellationToken: Ct);
        KyberwareTestHost<KyberwareControlOptions> control = StartControl(replaceServices: Replace);
        ControlCredentials key = await ControlCredentials.IssueApiKeyAsync(control, Database, tenantId, "owner", Ct);

        return new Fixture(control, key, tenantId, domainId);
    }

    private sealed record Fixture(
        KyberwareTestHost<KyberwareControlOptions> Control, ControlCredentials Key, Guid TenantId, Guid DomainId);

    /// <summary>Checks the syntax, and then finds only <see cref="Listed"/> malicious.</summary>
    private sealed class Checker : IUrlSafetyChecker
    {
        public ConcurrentQueue<string> Checked { get; } = new();

        public ValueTask<UrlSafetyVerdict> CheckAsync(string url, CancellationToken ct)
        {
            Checked.Enqueue(url);

            return ValueTask.FromResult(
                string.Equals(url, Listed, StringComparison.Ordinal)
                    ? UrlSafetyVerdict.Reject(UrlSafetyLevel.Malicious, "test", Reason)
                    : TargetUrlPolicy.ValidateSyntax(url));
        }
    }
}
