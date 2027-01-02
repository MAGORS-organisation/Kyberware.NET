using System.Text.Json.Nodes;

using static Kyberware.Cli.Tests.Commands.Domains.DomainTestSupport;

namespace Kyberware.Cli.Tests.Commands.Domains;

public sealed class DomainGetTests
{
    private const string ThenRun = "· Then run: `kyberware domains verify go.example.com`";

    private const string ClaimNote =
        "· Until it is verified, another workspace can take go.example.com: at any time with a DNS record of its own, or without one"
        + " after 24 hours (the server's default) while the domain has no links and no apps, and no visitor used it.";

    private const string FailedCheckLine = "· A check failed: `kyberware domains verify go.example.com` shows what to fix.";

    private const string SwitchedOffWarning =
        "! go.example.com is switched off, so the edge answers 404 for its links and serves no app association files. "
        + "Switch it on with `kyberware domains edit go.example.com --activate`.";

    private static readonly string[] RowLabels =
    [
        "Host", "ID", "Status", "Default", "Ownership", "HTTPS", "Apple file", "Android file", "Last checked", "Consent mode",
        "Apps", "Created",
    ];

    [Fact]
    public async Task A_verified_domain_shows_every_row_and_its_paired_apps()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.VerifiedDomainObject());
        WorkspaceFixtures.AnswerApps(
            cli,
            WorkspaceFixtures.IosAppObject(),
            WorkspaceFixtures.AndroidAppObject(),
            WorkspaceFixtures.IosAppObject(
                "com.example.other",
                WorkspaceFixtures.OtherAppId,
                domainIds: [WorkspaceFixtures.OtherDomainId]));

        int exit = await cli.RunAsync("domains", "get", "Go.Example.com.");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(RowLabels, Labels(cli.StdoutLines));
        Assert.Equal("go.example.com", cli.DetailValue("Host"));
        Assert.Equal(WorkspaceFixtures.DomainId, cli.DetailValue("ID"));
        Assert.Equal("active", cli.DetailValue("Status"));
        Assert.Equal("yes", cli.DetailValue("Default"));
        Assert.Equal("verified 2026-11-02 08:00", cli.DetailValue("Ownership"));
        Assert.Equal("ok", cli.DetailValue("HTTPS"));
        Assert.Equal("ok", cli.DetailValue("Apple file"));
        Assert.Equal("ok", cli.DetailValue("Android file"));
        Assert.Equal("2026-11-30 09:00", cli.DetailValue("Last checked"));
        Assert.Equal("same as the workspace", cli.DetailValue("Consent mode"));
        Assert.Equal("iOS · com.example.shop, Android · com.example.shop", cli.DetailValue("Apps"));
        Assert.Equal("2026-11-01 10:00", cli.DetailValue("Created"));
        Assert.Empty(cli.StderrLines);
        AssertNoKeyOnReads(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_domain_waiting_for_dns_shows_its_record_and_the_claim_note()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.PendingDomainObject());
        WorkspaceFixtures.AnswerApps(cli);

        int exit = await cli.RunAsync("domains", "get", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(RowLabels, Labels(lines[..12]));
        Assert.Equal("waiting for DNS", cli.DetailValue("Status"));
        Assert.Equal("yes", cli.DetailValue("Default"));
        Assert.Equal("waiting for the TXT record", cli.DetailValue("Ownership"));
        Assert.Equal("not checked", cli.DetailValue("HTTPS"));
        Assert.Equal("never", cli.DetailValue("Last checked"));
        Assert.Equal("none", cli.DetailValue("Apps"));
        Assert.Equal([.. RecordBlock, ThenRun, ClaimNote], lines[12..]);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task An_active_domain_with_ownership_pending_shows_its_record_and_who_can_take_it()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.PendingDomainObject(isActive: true));
        WorkspaceFixtures.AnswerApps(cli);

        int exit = await cli.RunAsync("domains", "get", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("active, ownership not verified", cli.DetailValue("Status"));
        Assert.Equal(
            [
                .. RecordBlock,
                ThenRun,
                "· Until it is verified, another workspace can take go.example.com with a DNS record of its own, also while the domain is on.",
            ],
            cli.StdoutLines[12..]);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task A_record_not_in_the_kyberware_form_is_not_shown_but_warned_about()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.UntrustedDomainObject());
        WorkspaceFixtures.AnswerApps(cli);

        int exit = await cli.RunAsync("domains", "get", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(12, cli.StdoutLines.Length);
        Assert.DoesNotContain("DNS record", cli.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(WorkspaceFixtures.UntrustedTxtValue, cli.Stdout, StringComparison.Ordinal);
        Assert.Equal(
            [
                "! The server sent a DNS ownership record that is not in the Kyberware form, so it is not shown. "
                    + "Do not publish DNS records the CLI did not show; check with `kyberware whoami` that this is your server.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_switched_off_domain_is_warned_about()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.SwitchedOffDomainObject());
        WorkspaceFixtures.AnswerApps(cli);

        int exit = await cli.RunAsync("domains", "get", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("switched off", cli.DetailValue("Status"));
        Assert.Equal("not required on this server", cli.DetailValue("Ownership"));
        Assert.Equal(12, cli.StdoutLines.Length);
        Assert.Equal([SwitchedOffWarning], cli.StderrLines);
    }

    [Fact]
    public async Task A_domain_never_checked_names_the_check()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.UncheckedDomainObject());
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());

        int exit = await cli.RunAsync("domains", "get", WorkspaceFixtures.DomainId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("iOS · com.example.shop", cli.DetailValue("Apps"));
        Assert.Equal("· Not checked yet: `kyberware domains verify go.example.com`", cli.StdoutLines[^1]);
        Assert.Equal(13, cli.StdoutLines.Length);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task A_failed_check_names_the_command_that_shows_what_to_fix()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject(tls: "failed"));
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());

        int exit = await cli.RunAsync("domains", "get", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(13, cli.StdoutLines.Length);
        Assert.Equal(FailedCheckLine, cli.StdoutLines[^1]);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task A_failed_check_on_a_switched_off_domain_is_followed_by_the_switch_warning()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject(isActive: false, aasa: "failed"));
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());

        int exit = await cli.RunAsync("domains", "get", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(FailedCheckLine, cli.StdoutLines[^1]);
        Assert.Equal([SwitchedOffWarning], cli.StderrLines);
    }

    [Fact]
    public async Task A_failed_check_adds_no_line_to_json()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject(tls: "failed"));

        int exit = await cli.RunAsync("domains", "get", "go.example.com", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("failed", JsonNode.Parse(cli.Stdout)!["tls_status"]!.GetValue<string>());
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Only_the_default_open_graph_values_that_are_set_are_shown()
    {
        JsonObject domain = WorkspaceFixtures.VerifiedDomainObject();
        domain["default_og"] = new JsonObject { ["title"] = "Example Shop", ["image_url"] = "https://example.com/card.png" };
        using CliHarness cli = await SignedInAsync(false, domain);
        WorkspaceFixtures.AnswerApps(cli);

        int exit = await cli.RunAsync("domains", "get", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("Example Shop", cli.DetailValue("OG title"));
        Assert.Equal("https://example.com/card.png", cli.DetailValue("OG image"));
        Assert.Null(cli.DetailValue("OG description"));
    }

    [Fact]
    public async Task A_consent_override_is_shown()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject(consentMode: "aggregate_only"));
        WorkspaceFixtures.AnswerApps(cli);

        int exit = await cli.RunAsync("domains", "get", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("aggregate_only", cli.DetailValue("Consent mode"));
    }

    [Fact]
    public async Task Apps_the_key_may_not_read_are_not_visible()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());
        Forbid(cli, HttpMethod.Get, WorkspaceFixtures.AppsPath);

        int exit = await cli.RunAsync("domains", "get", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("not visible to this key", cli.DetailValue("Apps"));
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Json_is_the_wire_object_without_reading_the_apps()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.PendingDomainObject());

        int exit = await cli.RunAsync("domains", "get", "go.example.com", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode domain = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(WorkspaceFixtures.DomainId, domain["id"]!.GetValue<string>());
        Assert.Equal(WorkspaceFixtures.TxtValue, domain["ownership_txt_value"]!.GetValue<string>());
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WorkspaceFixtures.AppsPath));
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Csv_is_one_row_with_the_list_columns()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject(consentMode: "off"));

        int exit = await cli.RunAsync("domains", "get", "go.example.com", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "id,host,default,active,ownership,txt_name,txt_value,tls,aasa,assetlinks,last_verified_at,created_at",
                WorkspaceFixtures.DomainId + ",go.example.com,true,true,not_required,,,ok,ok,ok,"
                    + "2026-11-30T09:00:00.0000000+00:00,2026-11-01T10:00:00.0000000+00:00",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task An_unknown_host_is_not_a_domain_of_the_workspace()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());

        int exit = await cli.RunAsync("domains", "get", "nothing.example.com");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            ["✗ nothing.example.com is not a domain of this workspace.", "  `kyberware domains list` shows the domains."],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_key_that_may_not_read_domains_gets_the_read_domains_message()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        Forbid(cli, HttpMethod.Get, WorkspaceFixtures.DomainsPath);

        int exit = await cli.RunAsync("domains", "get", "go.example.com", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(ReadDomainsMessage, cli.StderrLines.First(line => line.StartsWith('✗')));
        Assert.Contains(
            "  The server answered GET /api/v1/domains with HTTP 403 (problem type https://tools.ietf.org/html/rfc9110).",
            cli.StderrLines);
        Assert.Contains(WhoamiHint, cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }
}
