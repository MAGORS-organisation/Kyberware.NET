using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Links.Tools;
using Kyberware.Cli.Configuration;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Commands.Abuse;
using Kyberware.Cli.Tests.Commands.Domains;
using Kyberware.Cli.Tests.Commands.Links.Rules;
using Kyberware.Cli.Tests.Commands.Links.Tools;
using Kyberware.Cli.Tests.Commands.Webhooks;
using Kyberware.Cli.Tests.Commands.Workspaces;
using Kyberware.Cli.Tests.Credentials.Oidc;
using Kyberware.Cli.Tests.Stats;

namespace Kyberware.Cli.Tests.Output;

/// <summary>
/// <c>--output csv</c> of real commands: text from visitors, reporters, remote endpoints, DNS, editors, operators and
/// identity providers reaches the file neutralized against spreadsheet formulas, through every writer path
/// (<c>WriteList</c>, <c>WriteDetails</c>, <c>WriteObject</c>), while negative numbers and one-time secrets stay as
/// they are.
/// </summary>
public sealed class CsvFormulaCommandTests
{
    [Fact]
    public async Task Stats_breakdown_neutralizes_a_visitors_referrer_and_keeps_a_negative_value()
    {
        using CliHarness cli = StatsFixtures.Harness();
        await cli.SeedSignedInAsync();
        StatsFixtures.AnswerJson(
            cli,
            StatsFixtures.BreakdownPath,
            AnalyticsFixtures.Breakdown("referrer_host", AnalyticsFixtures.RowObject("=HYPERLINK(\"http://x\",\"y\")", 5, 1, ("EUR", -5m), (null, -1m))));

        int exit = await cli.RunAsync("stats", "breakdown", "referrer-host", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "from,to,dimension,key,clicks,installs,values,share,values_truncated",
                "2026-11-05T17:42:13.0000000+00:00,2026-12-05T17:42:13.0000000+00:00,referrer_host,"
                    + "\"'=HYPERLINK(\"\"http://x\"\",\"\"y\"\")\",5,1,EUR=-5;unknown=-1,1.0000,",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task Abuse_reports_neutralize_the_reporters_texts_also_after_a_semicolon()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.ReportsPath,
            AbuseFixtures.Report(AbuseFixtures.ReportA, details: "@SUM(A1)"),
            AbuseFixtures.Report(AbuseFixtures.ReportB, createdAt: "2026-11-30T10:00:52+00:00", details: "x;=1+1;"));

        int exit = await cli.RunAsync("abuse", "reports", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(3, cli.StdoutLines.Length);
        Assert.EndsWith(",'@SUM(A1),", RowOf(cli, AbuseFixtures.ReportA), StringComparison.Ordinal);
        Assert.EndsWith(",x;'=1+1;,", RowOf(cli, AbuseFixtures.ReportB), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Abuse_reports_neutralize_a_double_quote_before_a_formula_after_a_semicolon()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(cli, AbuseFixtures.ReportsPath, AbuseFixtures.Report(AbuseFixtures.ReportA, details: "x;\"=1+1;"));

        int exit = await cli.RunAsync("abuse", "reports", "--output", "csv");

        // Excel, splitting this file at the ';' in a ';' locale, would read ""=1+1 as an empty quoted string and the
        // formula =1+1; the ' before the doubled quote keeps the split-off cell text.
        Assert.Equal(ExitCodes.Success, exit);
        Assert.EndsWith(",\"x;'\"\"=1+1;\",", RowOf(cli, AbuseFixtures.ReportA), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Webhook_deliveries_neutralize_the_error_a_remote_endpoint_sent()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, WebhookFixtures.WebhookObject());
        WebhookFixtures.AnswerDeliveries(
            cli,
            WebhookFixtures.DeliveryObject(
                WebhookFixtures.RetryingId,
                status: "pending",
                attempt: 2,
                lastError: "+cmd|' /C calc'!A0",
                responseCode: 503,
                nextAttemptAt: "2026-12-05T21:15:00+00:00"));

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(",2,503,'+cmd|' /C calc'!A0,2026-12-05T21:15:00.0000000+00:00,", cli.StdoutLines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Domains_verify_neutralizes_a_check_detail_after_leading_spaces_and_each_code()
    {
        using CliHarness cli = await DomainTestSupport.SignedInAsync(false, WorkspaceFixtures.DomainObject());
        cli.Answer(
            HttpMethod.Post,
            WorkspaceFixtures.VerifyPath(),
            HttpStatusCode.OK,
            WorkspaceFixtures.VerificationObject([WorkspaceFixtures.CheckObject("dns", "warning", " =1+1", "dns.a", "-b")]).ToJsonString());
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());

        int exit = await cli.RunAsync("domains", "verify", "go.example.com", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["check,status,codes,detail", "dns,warning,dns.a;'-b,' =1+1"], cli.StdoutLines);
    }

    [Fact]
    public async Task Links_list_neutralizes_an_editors_title_and_each_tag()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject link = LinkFixtures.LinkObject();
        link["title"] = "-2+3";
        link["tags"] = new JsonArray("ok", "=x");
        cli.Answer(HttpMethod.Get, ToolTestSupport.LinksPath, HttpStatusCode.OK, LinkFixtures.Page(link));

        int exit = await cli.RunAsync("links", "list", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            LinkFixtures.LinkId + ",go.example.com,autumn,https://go.example.com/autumn,'-2+3,https://shop.example.com/autumn,"
                + "active,web,ok;'=x,2026-11-20T10:00:00.0000000+00:00,2026-11-28T09:30:00.0000000+00:00",
            cli.StdoutLines[1]);
    }

    [Fact]
    public async Task Links_rules_add_neutralizes_the_strings_of_the_link_object_and_keeps_its_numbers()
    {
        using CliHarness cli = new();
        JsonObject seeded = RuleCommandSupport.Link();
        seeded["title"] = "=x";
        await RuleCommandSupport.SeedLinkAsync(cli, seeded);
        cli.AnswerWith(HttpMethod.Patch, LinkFixtures.LinkPath, _ =>
        {
            JsonObject saved = (JsonObject)seeded.DeepClone();
            saved["version"] = 4;
            saved["routing_rules"] = JsonNode.Parse(cli.Requests[^1].Body!)!["routing_rules"]!.DeepClone();
            return CliHarness.JsonResponse(HttpStatusCode.OK, saved.ToJsonString());
        });

        int exit = await cli.RunAsync(
            "links", "rules", "add", "autumn", "--platform", "android", "--country", "SK", "--then", "app-or-store",
            "--store-url", RuleCommandSupport.PlayStore, "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        List<string[]> records = CsvRecordReader.ReadAll(cli.Stdout);
        Dictionary<string, string> row = records[0]
            .Zip(records[1])
            .ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.Ordinal);
        Assert.Equal("'=x", row["title"]);
        Assert.Equal("4", row["version"]);
        Assert.Equal("true", row["is_active"]);
        Assert.StartsWith("[{", row["routing_rules"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Workspaces_list_neutralizes_a_workspace_name()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Acme(name: "=1"));
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Default());

        int exit = await cli.RunAsync("workspaces", "list", "--all", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "id,slug,name,status,consent_mode,created_at",
                WorkspaceJson.AcmeId + ",acme,'=1,active,full,2026-12-01T09:12:00.0000000+00:00",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task Links_import_neutralizes_what_it_echoes_from_the_file()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        ToolTestSupport.AnswerDomains(cli);
        string file = cli.WriteFile("links.csv", "target_url,domain,ref\nhttps://a.example/1,=cmd,@r\n");

        int exit = await cli.RunAsync("links", "import", file, "--dry-run", "--output", "csv");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("row,ref,status,id,short_url,error,detail", cli.StdoutLines[0]);
        Assert.StartsWith("2,'@r,invalid,", cli.StdoutLines[1], StringComparison.Ordinal);
        Assert.EndsWith(",'=cmd is not a domain of this workspace.", cli.StdoutLines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Whoami_neutralizes_the_account_the_identity_provider_names()
    {
        using CliHarness cli = new();
        _ = await OidcFixtures.SeedSessionAsync(
            cli,
            ProfileNames.Default,
            OidcFixtures.AccessToken(),
            OidcFixtures.RefreshToken,
            null,
            OidcFixtures.Settings(account: "@x"));
        cli.AnswerTenant();

        int exit = await cli.RunAsync("whoami", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "https://go.example.test,default,acme,,,owner,,In-memory store,oidc,'@x,https://login.example.com/realms/kyberware",
            cli.StdoutLines[1]);
    }

    [Fact]
    public async Task Webhooks_add_writes_a_signing_secret_that_starts_with_a_plus_as_it_is()
    {
        const string Secret = "+2lnbmluZy1zZWNyZXQtZm9yLXRlc3RzLTAxMjM0NTY=";
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli);
        JsonObject created = WebhookFixtures.CreatedObject();
        created["secret"] = Secret;
        cli.Answer(HttpMethod.Post, WebhookFixtures.WebhooksPath, HttpStatusCode.Created, created.ToJsonString());

        int exit = await cli.RunAsync("webhooks", "add", WebhookFixtures.Url, "--event", "attribution.created", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            WebhookFixtures.ActiveId + "," + WebhookFixtures.Url + ",attribution.created;link.quarantined,true,"
                + "2026-12-01T10:00:00.0000000+00:00," + Secret + "," + WebhookFixtures.SigningKeyId,
            cli.StdoutLines[1]);
        cli.AssertSecretShownOnce(Secret);
    }

    [Fact]
    public async Task Keys_create_writes_the_secret_as_it_is_and_neutralizes_the_name()
    {
        const string Secret = "-" + WorkspaceFixtures.NewKeySecret;
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject created = WorkspaceFixtures.ApiKeyCreatedObject(name: "=laptop");
        created["secret"] = Secret;
        cli.Answer(HttpMethod.Post, WorkspaceFixtures.ApiKeysPath, HttpStatusCode.Created, created.ToJsonString());

        int exit = await cli.RunAsync("keys", "create", "--name", "=laptop", "--role", "owner", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            WorkspaceFixtures.NewKeyId + ",'=laptop," + WorkspaceFixtures.NewKeyPrefix + ",owner,"
                + "2027-03-01T12:00:00.0000000+00:00," + Secret,
            cli.StdoutLines[1]);
        cli.AssertSecretShownOnce(Secret);
    }

    [Fact]
    public async Task Apps_sdk_keys_create_writes_the_secret_as_it_is()
    {
        const string Secret = "+" + WorkspaceFixtures.SdkSecret;
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        JsonObject created = WorkspaceFixtures.SdkKeyCreatedObject();
        created["secret"] = Secret;
        cli.Answer(HttpMethod.Post, WorkspaceFixtures.SdkKeysPath(), HttpStatusCode.Created, created.ToJsonString());

        int exit = await cli.RunAsync("apps", "sdk-keys", "create", "com.example.shop", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.EndsWith(",2026-12-01T12:00:00.0000000+00:00," + Secret, cli.StdoutLines[1], StringComparison.Ordinal);
        cli.AssertSecretShownOnce(Secret);
    }

    private static string RowOf(CliHarness cli, string id) =>
        Assert.Single(cli.StdoutLines, line => line.StartsWith(id + ",", StringComparison.Ordinal));
}
