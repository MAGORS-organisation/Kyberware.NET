using System.Net;
using System.Text.Json;

using Kyberware.Cli.Configuration;
using Kyberware.Cli.Tests.Output;

namespace Kyberware.Cli.Tests.Commands.Status;

public sealed class StatusCommandTests
{
    private const string FailedRead = "could not be read: The Kyberware server failed while handling the request.";

    private const string SetupHint = "· `kyberware setup` walks you through the open steps.";

    private static string Heading(string workspace = "workspace Acme Corp") =>
        "Kyberware CLI " + CliApplication.ProductVersion + "  · go.example.test · " + workspace;

    // ---------------------------------------------------------------------------------------------
    // Table
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task An_all_green_owner_workspace_shows_every_item_done_and_exits_0()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerGreen(cli);

        int exit = await cli.RunAsync("status");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                Heading(),
                string.Empty,
                "Setup  5 of 5 done",
                "  ✓ Domain       go.example.com, default",
                "  ✓ DNS check    https://go.example.com answers · checked 2026-11-30 09:00",
                "  ✓ App          iOS · com.example.shop",
                "  ✓ First link   go.example.com/autumn",
                "  ✓ SDK key      SdKy1234 for iOS · com.example.shop",
                string.Empty,
                "Health",
                "  ✓ Domains      1 domain passed its last check",
                "  ✓ API keys     1 active key",
                "  ✓ Webhooks     no failed deliveries",
                "  ✓ Abuse        0 new reports",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.Stderr);
        Assert.Equal(StatusTestSupport.GreenRequests, StatusTestSupport.Requests(cli));
        StatusTestSupport.AssertReadsOnly(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task The_workspace_of_the_spec_example_prints_the_spec_example()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerSpecExample(cli);

        int exit = await cli.RunAsync("status");

        Assert.Equal(ExitCodes.Success, exit);
        string[] expected = [Heading(), .. ChecklistSamples.ExpectedLines()[1..], SetupHint];
        Assert.Equal(expected, cli.StdoutLines);
        Assert.Empty(cli.Stderr);
    }

    [Fact]
    public async Task An_empty_workspace_points_to_setup()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerGreen(cli);
        WorkspaceFixtures.AnswerDomains(cli);
        WorkspaceFixtures.AnswerApps(cli);
        StatusTestSupport.AnswerLinks(cli);
        StatusTestSupport.AnswerWebhooks(cli);

        int exit = await cli.RunAsync("status");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                Heading(),
                string.Empty,
                "Setup  0 of 5 done",
                "  · Domain       none yet",
                "                 next  kyberware domains add <host>",
                "  · DNS check    after the domain",
                "  · App          none yet · needed to open links in your app",
                "                 next  kyberware apps add ios <bundle-id> --team-id <team-id>",
                "                 or    kyberware apps add android <package-name> --fingerprint <sha256>",
                "  · First link   after the domain",
                "  · SDK key      optional · after the app",
                string.Empty,
                "Health",
                "  · Domains      no domains yet",
                "  ✓ API keys     1 active key",
                "  · Webhooks     none set up",
                "  ✓ Abuse        0 new reports",
                SetupHint,
            ],
            cli.StdoutLines);
        Assert.DoesNotContain(StatusTestSupport.Requests(cli), request => request.Contains("sdk-keys", StringComparison.Ordinal));
        Assert.DoesNotContain(StatusTestSupport.Requests(cli), request => request.Contains("deliveries", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Only_the_optional_sdk_key_open_does_not_point_to_setup()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerSdkKeys(cli, WorkspaceFixtures.IosAppId, WorkspaceFixtures.RevokedSdkKeyObject());

        int exit = await cli.RunAsync("status");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("Setup  4 of 5 done", cli.StdoutLines);
        Assert.Contains("  · SDK key      optional · needed by the Kyberware SDK in your app", cli.StdoutLines);
        Assert.Contains("                 next  kyberware apps sdk-keys create com.example.shop", cli.StdoutLines);
        Assert.DoesNotContain(SetupHint, cli.StdoutLines);
    }

    [Fact]
    public async Task Items_that_need_attention_still_exit_0()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerGreen(cli);
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.DomainObject(tls: "failed", aasa: "failed"));
        StatusTestSupport.AnswerDeliveries(cli, WorkspaceFixtures.DeadDeliveryObject());
        StatusTestSupport.AnswerAbuseReports(cli, 3);

        int exit = await cli.RunAsync("status");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("  ✗ DNS check    https://go.example.com did not answer at the last check, 2026-11-30 09:00", cli.StdoutLines);
        Assert.Contains("                 next  kyberware domains verify go.example.com", cli.StdoutLines);
        Assert.Contains("                 then  kyberware domains history go.example.com", cli.StdoutLines);
        Assert.Contains("  ✗ Domains      go.example.com: HTTPS and Apple file failed at the last check", cli.StdoutLines);
        Assert.Contains("  ✗ Webhooks     1 delivery was given up, among the newest 1", cli.StdoutLines);
        Assert.Contains("                 next  kyberware webhooks deliveries list", cli.StdoutLines);
        Assert.Contains("  ! Abuse        3 new reports", cli.StdoutLines);
        Assert.Contains("                 next  kyberware abuse reports", cli.StdoutLines);
        Assert.Empty(cli.Stderr);
    }

    // ---------------------------------------------------------------------------------------------
    // Degrading
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_viewer_key_sees_the_keys_and_webhooks_as_not_visible()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.ApiKeysPath, HttpStatusCode.Forbidden);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.WebhooksPath, HttpStatusCode.Forbidden);

        int exit = await cli.RunAsync("status");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "Health",
                "  ✓ Domains      1 domain passed its last check",
                "  · API keys     this key may not see them (needs an admin or owner key with keys:read)",
                "  · Webhooks     this key may not see them (needs an admin or owner key with keys:read)",
                "  ✓ Abuse        0 new reports",
            ],
            cli.StdoutLines[^5..]);
        Assert.Contains("Setup  5 of 5 done", cli.StdoutLines);
        Assert.DoesNotContain(StatusTestSupport.Requests(cli), request => request.Contains("deliveries", StringComparison.Ordinal));
        Assert.Empty(cli.Stderr);
    }

    [Fact]
    public async Task An_older_server_that_does_not_report_something_says_so()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.WebhooksPath, HttpStatusCode.NotFound);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.AbuseReportsPath, HttpStatusCode.NotFound);

        int exit = await cli.RunAsync("status");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("  · Webhooks     this server does not report them", cli.StdoutLines);
        Assert.Contains("  · Abuse        this server does not report them", cli.StdoutLines);
    }

    [Fact]
    public async Task A_secondary_read_that_fails_is_unknown_and_the_command_still_exits_0()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.AppsPath, HttpStatusCode.InternalServerError);

        int exit = await cli.RunAsync("status", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        JsonElement steps = document.RootElement.GetProperty("setup").GetProperty("steps");
        Assert.Equal("unknown", steps[2].GetProperty("state").GetString());
        Assert.Equal(FailedRead, steps[2].GetProperty("summary").GetString());
        Assert.Equal("unknown", steps[4].GetProperty("state").GetString());
        Assert.Equal(FailedRead, steps[4].GetProperty("summary").GetString());
        Assert.True(document.RootElement.GetProperty("needs_attention").GetBoolean());
        Assert.Equal(3, document.RootElement.GetProperty("setup").GetProperty("done").GetInt32());
    }

    [Fact]
    public async Task A_failed_read_shows_as_unknown_in_the_table()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.ApiKeysPath, HttpStatusCode.InternalServerError);

        int exit = await cli.RunAsync("status");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("  ! API keys     " + FailedRead, cli.StdoutLines);
        Assert.Empty(cli.Stderr);
    }

    [Fact]
    public async Task A_record_not_in_the_kyberware_form_is_never_shown()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerGreen(cli);
        WorkspaceFixtures.AnswerDomains(cli, WorkspaceFixtures.UntrustedDomainObject());

        int table = await cli.RunAsync("status");
        string tableText = cli.Stdout;
        string[] tableLines = cli.StdoutLines;
        cli.ClearOutput();
        int json = await cli.RunAsync("status", "--json");

        Assert.Equal(ExitCodes.Success, table);
        Assert.Contains(
            "  ! DNS check    could not be read: The server sent a DNS ownership record that is not in the Kyberware form, so it is not shown.",
            tableLines);
        Assert.Contains("                 next  kyberware whoami", tableLines);
        Assert.DoesNotContain(WorkspaceFixtures.UntrustedTxtValue, tableText, StringComparison.Ordinal);
        Assert.DoesNotContain("_acme-challenge", tableText, StringComparison.Ordinal);
        Assert.Equal(ExitCodes.Success, json);
        Assert.DoesNotContain(WorkspaceFixtures.UntrustedTxtValue, cli.Stdout, StringComparison.Ordinal);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        JsonElement dns = document.RootElement.GetProperty("setup").GetProperty("steps")[1];
        Assert.Equal("unknown", dns.GetProperty("state").GetString());
        Assert.False(dns.TryGetProperty("dns_record", out _));
    }

    [Fact]
    public async Task A_key_that_may_not_read_the_workspace_still_gets_the_report()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.TenantPath, HttpStatusCode.Forbidden);

        int table = await cli.RunAsync("status");
        string[] tableLines = cli.StdoutLines;
        cli.ClearOutput();
        int json = await cli.RunAsync("status", "--json");

        Assert.Equal(ExitCodes.Success, table);
        Assert.Equal(Heading("workspace not visible to this key"), tableLines[0]);
        Assert.Equal(ExitCodes.Success, json);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        Assert.False(document.RootElement.TryGetProperty("workspace", out _));
    }

    // ---------------------------------------------------------------------------------------------
    // Stopping
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Another_failure_of_the_workspace_read_stops_with_the_translated_error()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.TenantPath, HttpStatusCode.InternalServerError);

        int exit = await cli.RunAsync("status");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Empty(cli.Stdout);
        Assert.Equal("✗ The Kyberware server failed while handling the request.", cli.StderrLines[0]);
        Assert.Equal(["GET /api/v1/tenants/me"], StatusTestSupport.Requests(cli));
    }

    [Fact]
    public async Task A_refused_credential_on_the_workspace_read_stops_with_exit_code_4()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.TenantPath, HttpStatusCode.Unauthorized);

        int exit = await cli.RunAsync("status");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Empty(cli.Stdout);
        Assert.Equal(
            "✗ The server did not accept the credential. Sign in again with `kyberware login`.",
            cli.StderrLines[0]);
        Assert.Equal(["GET /api/v1/tenants/me"], StatusTestSupport.Requests(cli));
    }

    [Fact]
    public async Task A_refused_credential_on_a_later_read_stops_with_exit_code_4()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.DomainsPath, HttpStatusCode.Unauthorized);

        int exit = await cli.RunAsync("status");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Empty(cli.Stdout);
        Assert.Contains("kyberware login", cli.Stderr, StringComparison.Ordinal);
        Assert.Equal(StatusTestSupport.GreenRequests[..2], StatusTestSupport.Requests(cli));
    }

    [Fact]
    public async Task An_unreachable_server_stops_with_exit_code_1()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerGreen(cli);
        cli.AnswerWith(
            HttpMethod.Get,
            WorkspaceFixtures.TenantPath,
            _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection."));

        int exit = await cli.RunAsync("status");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Empty(cli.Stdout);
        Assert.StartsWith("✗ ", cli.StderrLines[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_sign_in_status_ends_with_exit_code_4_and_no_request()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("status");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Empty(cli.Requests);
    }

    // ---------------------------------------------------------------------------------------------
    // Machine formats
    // ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Json_is_the_status_report()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerSpecExample(cli);

        int exit = await cli.RunAsync("status", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Stderr);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        JsonElement root = document.RootElement;
        Assert.Equal(
            ["cli_version", "server", "profile", "workspace", "setup", "health", "needs_attention", "sign_in"],
            root.EnumerateObject().Select(member => member.Name));
        Assert.Equal(CliApplication.ProductVersion, root.GetProperty("cli_version").GetString());
        Assert.Equal(CliHarness.Server, root.GetProperty("server").GetString());
        Assert.Equal(ProfileNames.Default, root.GetProperty("profile").GetString());
        Assert.Equal("acme", root.GetProperty("workspace").GetProperty("slug").GetString());
        Assert.True(root.GetProperty("needs_attention").GetBoolean());

        JsonElement setup = root.GetProperty("setup");
        Assert.Equal(2, setup.GetProperty("done").GetInt32());
        Assert.Equal(5, setup.GetProperty("total").GetInt32());
        JsonElement[] steps = [.. setup.GetProperty("steps").EnumerateArray()];
        Assert.Equal(["domain", "dns_check", "app", "first_link", "sdk_key"], steps.Select(step => step.GetProperty("id").GetString()));
        Assert.Equal(["ok", "attention", "ok", "todo", "todo"], steps.Select(step => step.GetProperty("state").GetString()));

        JsonElement dns = steps[1];
        Assert.Equal(
            ["id", "state", "summary", "then", "optional", "dns_record"],
            dns.EnumerateObject().Select(member => member.Name));
        Assert.Equal("waiting for the TXT record", dns.GetProperty("summary").GetString());
        Assert.Equal(["kyberware domains verify go.example.com"], dns.GetProperty("then").EnumerateArray().Select(item => item.GetString()));
        Assert.False(dns.GetProperty("optional").GetBoolean());
        JsonElement record = dns.GetProperty("dns_record");
        Assert.Equal(WorkspaceFixtures.TxtHost, record.GetProperty("name").GetString());
        Assert.Equal("TXT", record.GetProperty("type").GetString());
        Assert.Equal(WorkspaceFixtures.TxtValue, record.GetProperty("value").GetString());

        Assert.True(steps[4].GetProperty("optional").GetBoolean());
        Assert.Equal("kyberware apps sdk-keys create com.example.shop", steps[4].GetProperty("next").GetString());
        Assert.False(steps[0].TryGetProperty("next", out _));
        Assert.False(steps[0].TryGetProperty("then", out _));
        Assert.False(steps[0].TryGetProperty("label", out _));

        JsonElement[] health = [.. root.GetProperty("health").EnumerateArray()];
        Assert.Equal(["domains", "api_keys", "webhooks", "abuse"], health.Select(item => item.GetProperty("id").GetString()));
        Assert.Equal("attention", health[1].GetProperty("state").GetString());
        Assert.Equal("kyberware keys create --name <name> --role owner --expires-in 90d", health[1].GetProperty("next").GetString());
        Assert.Equal(
            ["kyberware login", "kyberware keys revoke root-bootstrap"],
            health[1].GetProperty("then").EnumerateArray().Select(item => item.GetString()));
    }

    [Fact]
    public async Task Json_of_an_all_green_workspace_needs_no_attention()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerGreen(cli);

        int exit = await cli.RunAsync("status", "--output", "json");

        Assert.Equal(ExitCodes.Success, exit);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        Assert.False(document.RootElement.GetProperty("needs_attention").GetBoolean());
        Assert.Equal(5, document.RootElement.GetProperty("setup").GetProperty("done").GetInt32());
        Assert.All(
            document.RootElement.GetProperty("health").EnumerateArray(),
            item => Assert.Equal("ok", item.GetProperty("state").GetString()));
    }

    [Fact]
    public async Task Yaml_carries_the_same_document()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerSpecExample(cli);

        int exit = await cli.RunAsync("status", "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = [.. cli.StdoutLines.Select(line => line.Trim())];
        Assert.Contains("profile: default", lines);
        Assert.Contains("- id: dns_check", lines);
        Assert.Contains("state: attention", lines);
        Assert.Contains("dns_record:", lines);
        Assert.Contains("value: " + WorkspaceFixtures.TxtValue, lines);
        Assert.Contains("- kyberware keys revoke root-bootstrap", lines);
        Assert.Contains("needs_attention: true", lines);
        Assert.Empty(cli.Stderr);
    }

    [Fact]
    public async Task Csv_has_one_row_per_item()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerSpecExample(cli);

        int exit = await cli.RunAsync("status", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "section,id,state,summary,next,then,or,dns_name,dns_value",
                "setup,domain,ok,\"go.example.com, default\",,,,,",
                "setup,dns_check,attention,waiting for the TXT record,,kyberware domains verify go.example.com,,"
                    + WorkspaceFixtures.TxtHost + "," + WorkspaceFixtures.TxtValue,
                "setup,app,ok,iOS · com.example.shop,,,,,",
                "setup,first_link,todo,none yet,kyberware links create <url>,,,,",
                "setup,sdk_key,todo,optional · needed by the Kyberware SDK in your app,kyberware apps sdk-keys create com.example.shop,,,,",
                "health,domains,todo,go.example.com not checked yet,kyberware domains verify go.example.com,,,,",
                "health,api_keys,attention,root-bootstrap is an Owner key without expiry,"
                    + "kyberware keys create --name <name> --role owner --expires-in 90d,"
                    + "kyberware login;kyberware keys revoke root-bootstrap,,,",
                "health,webhooks,ok,no failed deliveries,,,,,",
                "health,abuse,ok,0 new reports,,,,,",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.Stderr);
    }

    [Fact]
    public async Task Csv_states_use_the_document_names()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        StatusTestSupport.AnswerGreen(cli);
        StatusTestSupport.AnswerStatusCode(cli, WorkspaceFixtures.ApiKeysPath, HttpStatusCode.Forbidden);
        StatusTestSupport.AnswerWebhooks(cli);

        int exit = await cli.RunAsync("status", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(
            "health,api_keys,not_visible,this key may not see them (needs an admin or owner key with keys:read),,,,,",
            cli.StdoutLines);
        Assert.Contains("health,webhooks,none,none set up,,,,,", cli.StdoutLines);
    }
}
