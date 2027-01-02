using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Net;

using Kyberware.Control.Configuration;
using Kyberware.Domain.Abuse;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Ports;
using Kyberware.Domain.Routing;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Npgsql;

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
    private const string NoAddress = "https://no-address.example/app";
    private const string Faulty = "https://fault.example/";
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

    /// <summary>A client gets the same answer for a bad URL of an application as for a bad target of a short link.</summary>
    [RequiresDockerFact]
    public async Task AStoreUrl_ThatIsRefused_GetsTheAnswerOfATargetUrl()
    {
        Fixture fixture = await SeedAsync("safety-same");
        Guid app = await TestSeed.AppAsync(
            Database, fixture.TenantId, fixture.DomainId, "android", "sk.example.old", storeUrl: Store, cancellationToken: Ct);
        long link = await TestSeed.LinkAsync(Database, fixture.TenantId, fixture.DomainId, "old", Store, cancellationToken: Ct);
        using HttpClient client = fixture.Control.CreateDirectClient();
        string longest = "https://files.example/" + new string('a', TargetUrlPolicy.MaxUrlLength - 22);
        string[] values =
        [
            .. new[]
            {
                Listed, NoAddress, "javascript:alert(1)", "market://details?id=a", "/path", "files.example/a", "https://", "https:///a",
                "https://user:secret@files.example/", "https://files.example/a b", "https://files.example/\u0000", "https://localhost/",
                "http://2130706433/", "https://10.0.0.1/", "https://[::1]/", "https://[::ffff:10.0.0.1]/", "https://[::1/",
                "https://files..example/", longest + "a", new string('a', 100_000),
            }.Select(value => JsonSerializer.Serialize(value)),
            "\"https://files.example/\\ud800\"", "5", "true", "[]", "{}",
        ];

        foreach (string value in values)
        {
            Assert.Equal(
                await RefusalAsync(fixture.Key.PostRawAsync(
                    client, "/api/v1/links", $$"""{"domain_id": "{{fixture.DomainId}}", "target_url": {{value}}}""", Ct)),
                await RefusalAsync(fixture.Key.PostRawAsync(
                    client, "/api/v1/apps", $$"""{"platform": "android", "bundle_id": "sk.example.new", "store_url": {{value}}}""", Ct)));
            Assert.Equal(
                await RefusalAsync(fixture.Key.PatchRawAsync(client, $"/api/v1/links/{link}", $$"""{"target_url": {{value}}}""", Ct)),
                await RefusalAsync(fixture.Key.PatchRawAsync(client, $"/api/v1/apps/{app}", $$"""{"store_url": {{value}}}""", Ct)));
        }

        using HttpResponseMessage accepted = await fixture.Key.PatchRawAsync(
            client, $"/api/v1/apps/{app}", JsonSerializer.Serialize(new { store_url = longest }), Ct);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);

        static async Task<string> RefusalAsync(Task<HttpResponseMessage> sent)
        {
            using HttpResponseMessage response = await sent;
            string text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity, text);
            JsonObject problem = JsonNode.Parse(text)!.AsObject();
            _ = problem.Remove("instance");
            _ = problem.Remove("trace_id");

            return problem.ToJsonString().Replace("target_url", "store_url", StringComparison.Ordinal);
        }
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
            TestRules.ToJson(new RoutingRule { Id = "default", When = null, Then = new RuleAction { Action = RoutingActionKind.StoreOnly } }),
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

    [RequiresDockerTheory]
    [InlineData("the operator decides alone", Listed)]
    [InlineData("somebody stored a different URL during the check", Store)]
    [InlineData("the audit entry is refused", Listed)]
    [InlineData("the host has no public address at this moment", NoAddress)]
    public async Task ThePass_LeavesAStoreUrl_When(string reason, string stays)
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "safety-stays", cancellationToken: Ct);
        string first = reason.StartsWith("the host", StringComparison.Ordinal) ? NoAddress : Listed;
        _ = await TestSeed.AppAsync(Database, tenantId, null, "android", "sk.example.app", storeUrl: first, cancellationToken: Ct);
        await using WriteFault? fault = reason.StartsWith("the audit", StringComparison.Ordinal)
            ? await WriteFault.RefuseInsertsAsync(Database.DataSource, "audit_log", "NEW.action = 'app.store_url_removed'", Ct)
            : null;

        if (reason.StartsWith("somebody", StringComparison.Ordinal))
        {
            _checker.BeforeAnswer = () => Sql.ExecuteAsync(Database.DataSource, "UPDATE apps SET store_url = $1", [Store], Ct);
        }

        PassEnd end = new();
        using HttpClient client = StartPass(end, removes: !reason.StartsWith("the operator", StringComparison.Ordinal)).CreateClient();

        string line = await end.Line.WaitAsync(TimeSpan.FromSeconds(60), Ct);

        Assert.Equal([first], _checker.Checked);
        Assert.Equal([stays], await Sql.StringsAsync(Database.DataSource, "SELECT store_url FROM apps", cancellationToken: Ct));
        Assert.Equal(0L, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM audit_log", cancellationToken: Ct));
        Assert.Contains(fault is null ? "1 store URLs re-checked, 1 flagged, 0 removed." : "failed a pass", line, StringComparison.Ordinal);
    }

    /// <summary>An error in the check of the short links does not stop the check of the store URLs, and the other way round.</summary>
    [RequiresDockerTheory]
    [InlineData(Faulty + "link", Listed)]
    [InlineData(Listed, Faulty + "app")]
    [InlineData(Faulty + "link", Faulty + "app")]
    public async Task ThePass_ChecksBothKinds_WhenOneFails(string target, string storeUrl)
    {
        Guid tenantId = await TestSeed.TenantAsync(Database, "safety-fails", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("safety-fails"), cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(Database, tenantId, domainId, "sale", target, cancellationToken: Ct);
        _ = await TestSeed.AppAsync(Database, tenantId, domainId, "android", "sk.example.app", storeUrl: storeUrl, cancellationToken: Ct);

        PassEnd end = new();
        using HttpClient client = StartPass(end, removes: true).CreateClient();

        string line = await end.Line.WaitAsync(TimeSpan.FromSeconds(60), Ct);

        // The line of the log has each error.
        Assert.Contains("failed a pass", line, StringComparison.Ordinal);
        Assert.Equal(target != Listed, line.Contains(Faulty + "link", StringComparison.Ordinal));
        Assert.Equal(storeUrl != Listed, line.Contains(Faulty + "app", StringComparison.Ordinal));
        Assert.Equal([target, storeUrl], _checker.Checked);
        Assert.Equal(
            target == Listed,
            await Sql.ScalarAsync<bool>(Database.DataSource, "SELECT quarantined_at IS NOT NULL FROM links", cancellationToken: Ct));
        Assert.Equal(
            storeUrl == Listed,
            await Sql.ScalarAsync<bool>(Database.DataSource, "SELECT store_url IS NULL FROM apps", cancellationToken: Ct));
    }

    /// <summary>A client sends back the application that it read before the re-check removed the URL.</summary>
    [RequiresDockerFact]
    public async Task AStoreUrl_ThatIsRemovedDuringAChange_DoesNotComeBack()
    {
        Fixture fixture = await SeedAsync("safety-back");
        Guid app = await TestSeed.AppAsync(Database, fixture.TenantId, null, "android", "sk.example.app", storeUrl: Listed, cancellationToken: Ct);
        using HttpClient client = fixture.Control.CreateDirectClient();
        await using NpgsqlConnection connection = await Database.DataSource.OpenConnectionAsync(Ct);
        await using NpgsqlTransaction removal = await connection.BeginTransactionAsync(Ct);
        await using NpgsqlCommand remove = new("UPDATE apps SET store_url = NULL", connection, removal);
        _ = await remove.ExecuteNonQueryAsync(Ct);

        Task<HttpResponseMessage> change = fixture.Key.PatchRawAsync(
            client, "/api/v1/apps/" + app, $$"""{"custom_scheme": "other", "store_url": "{{Listed}}"}""", Ct);
        await Eventually.TrueAsync(
            () => Sql.ScalarAsync<bool>(
                Database.DataSource,
                "SELECT EXISTS (SELECT 1 FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock')",
                cancellationToken: Ct),
            "the change waits for the removal",
            Ct,
            TimeSpan.FromSeconds(30));
        await removal.CommitAsync(Ct);

        using HttpResponseMessage changed = await change;
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        JsonNode answer = JsonNode.Parse(await changed.Content.ReadAsStringAsync(Ct))!;
        Assert.Equal("other", (string?)answer["custom_scheme"]);
        Assert.Null(answer["store_url"]);
        Assert.Empty(await Sql.StringsAsync(
            Database.DataSource, "SELECT store_url FROM apps WHERE store_url IS NOT NULL", cancellationToken: Ct));
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response, string member)
    {
        string text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, text);
        JsonNode problem = JsonNode.Parse(text)!;
        Assert.Equal(ProblemCodes.UnsafeTarget, (string?)problem["type"]);
        Assert.Equal(member, Assert.Single(problem["errors"]!.AsObject()).Key);
    }

    /// <summary>Starts a control plane whose only worker checks the stored URLs one time.</summary>
    private KyberwareTestHost<KyberwareControlOptions> StartPass(PassEnd end, bool removes) => StartControl(
        settings =>
        {
            KyberwareTestSettings.RunOnly(settings, "UrlReputation");
            settings["Kyberware:Workers:UrlReputation:RunAtStartup"] = "true";
            settings["Kyberware:Abuse:AutoQuarantineOnMaliciousRecheck"] = removes ? "true" : "false";
            settings["Logging:LogLevel:Kyberware.Control.Workers.UrlReputationWorker"] = "Information";
        },
        replaceServices: services => Replace(services.AddSingleton<ILoggerProvider>(end)));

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

    /// <summary>
    /// Checks the syntax. Then <see cref="Listed"/> is malicious, the host of <see cref="NoAddress"/> does not resolve, and the
    /// check of a URL of <see cref="Faulty"/> ends with an error.
    /// </summary>
    private sealed class Checker : IUrlSafetyChecker
    {
        public ConcurrentQueue<string> Checked { get; } = new();

        public Func<Task>? BeforeAnswer { get; set; }

        public async ValueTask<UrlSafetyVerdict> CheckAsync(string url, CancellationToken ct)
        {
            Checked.Enqueue(url);
            await (BeforeAnswer?.Invoke() ?? Task.CompletedTask);

            return url switch
            {
                Listed => UrlSafetyVerdict.Reject(UrlSafetyLevel.Malicious, "test", Reason),
                NoAddress => UrlSafetyVerdict.Reject(UrlSafetyLevel.Blocked, TargetUrlPolicy.AddressSource, Reason),
                _ when url.StartsWith(Faulty, StringComparison.Ordinal) => throw new InvalidOperationException("No verdict for " + url),
                _ => TargetUrlPolicy.ValidateSyntax(url),
            };
        }
    }

    /// <summary>Waits for the line in the log that says how the first pass of the worker ended.</summary>
    private sealed class PassEnd : ILoggerProvider, ILogger
    {
        private readonly TaskCompletionSource<string> _line = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<string> Line => _line.Task;

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (eventId.Id is 5612 or 5613)
            {
                _ = _line.TrySetResult(formatter(state, exception) + exception);
            }
        }

        public void Dispose()
        {
        }
    }
}
