using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

using static Kyberware.Cli.Tests.Commands.Domains.DomainTestSupport;

namespace Kyberware.Cli.Tests.Commands.Domains;

public sealed class DomainListTests
{
    private const string ThirdId = "0193a7c2-0000-7000-8000-00000000d003";

    [Fact]
    public async Task A_table_lists_the_domains_with_their_status_words_and_a_footer()
    {
        using CliHarness cli = await SignedInAsync(
            false,
            WorkspaceFixtures.DomainObject(),
            WorkspaceFixtures.UncheckedDomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false),
            WorkspaceFixtures.PendingDomainObject("x.example.net", ThirdId, isDefault: false));

        int exit = await cli.RunAsync("domains", "list");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(5, lines.Length);
        Assert.Equal(["Host", "Status", "Default", "HTTPS", "Apple file", "Android file", "Checked"], Cells(lines[0]));
        Assert.Equal(["go.example.com", "active", "yes", "ok", "ok", "ok", "2026-11-30 09:00"], Cells(lines[1]));
        Assert.Equal(
            ["links.example.org", "active", "-", "not checked", "not checked", "not checked", "never"],
            Cells(lines[2]));
        Assert.Equal(
            ["x.example.net", "waiting for DNS", "-", "not checked", "not checked", "not checked", "never"],
            Cells(lines[3]));
        Assert.Equal("· 3 domains · details: kyberware domains get go.example.com · for scripts: --json", lines[4]);
        Assert.Empty(cli.StderrLines);
        CapturedRequest list = Assert.Single(cli.Requests);
        Assert.Equal(HttpMethod.Get, list.Method);
        Assert.Equal(WorkspaceFixtures.DomainsPath, list.Uri.AbsolutePath);
        AssertNoKeyOnReads(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task The_other_status_words_and_failed_checks_are_shown()
    {
        using CliHarness cli = await SignedInAsync(
            false,
            WorkspaceFixtures.PendingDomainObject(isActive: true),
            WorkspaceFixtures.DomainObject(
                WorkspaceFixtures.OtherHost,
                WorkspaceFixtures.OtherDomainId,
                isDefault: false,
                isActive: false,
                tls: "failed",
                aasa: "warning",
                assetlinks: "failed"));

        int exit = await cli.RunAsync("domains", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["go.example.com", "active, ownership not verified", "yes", "not checked", "not checked", "not checked", "never"],
            Cells(cli.StdoutLines[1]));
        Assert.Equal(
            ["links.example.org", "switched off", "-", "failed", "warning", "failed", "2026-11-30 09:00"],
            Cells(cli.StdoutLines[2]));
    }

    [Fact]
    public async Task One_domain_is_counted_in_the_singular()
    {
        using CliHarness cli = await SignedInAsync(false, WorkspaceFixtures.DomainObject());

        int exit = await cli.RunAsync("domains", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("· 1 domain · details: kyberware domains get go.example.com · for scripts: --json", cli.StdoutLines[^1]);
    }

    [Fact]
    public async Task An_empty_workspace_says_how_to_add_a_domain()
    {
        using CliHarness cli = await SignedInAsync(false);

        int exit = await cli.RunAsync("domains", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· There are no domains yet. Add one with `kyberware domains add <host>`."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Theory]
    [InlineData("table")]
    [InlineData("json")]
    [InlineData("yaml")]
    [InlineData("csv")]
    public async Task Several_default_domains_are_warned_about_in_every_format(string format)
    {
        using CliHarness cli = await SignedInAsync(
            false,
            WorkspaceFixtures.DomainObject(),
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: true));

        int exit = await cli.RunAsync("domains", "list", "--output", format);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "! Several domains are marked as default: go.example.com, links.example.org. New links go to go.example.com. "
                    + "Keep one with `kyberware domains edit go.example.com --default`.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task Json_is_an_array_of_the_wire_objects_without_a_footer()
    {
        using CliHarness cli = await SignedInAsync(
            false,
            WorkspaceFixtures.PendingDomainObject(),
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false));

        int exit = await cli.RunAsync("domains", "list", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonArray domains = JsonNode.Parse(cli.Stdout)!.AsArray();
        Assert.Equal(2, domains.Count);
        Assert.Equal(WorkspaceFixtures.DomainId, domains[0]!["id"]!.GetValue<string>());
        Assert.Equal(WorkspaceFixtures.TxtHost, domains[0]!["ownership_txt_host"]!.GetValue<string>());
        Assert.False(domains[0]!["is_active"]!.GetValue<bool>());
        Assert.Equal("links.example.org", domains[1]!["host"]!.GetValue<string>());
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Csv_carries_the_dns_record_only_in_the_kyberware_form()
    {
        using CliHarness cli = await SignedInAsync(
            false,
            WorkspaceFixtures.PendingDomainObject(),
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false),
            WorkspaceFixtures.VerifiedDomainObject("v.example.net", ThirdId, isDefault: false),
            WorkspaceFixtures.UntrustedDomainObject("u.example.net", WorkspaceFixtures.NumberedId(4), isDefault: false));

        int exit = await cli.RunAsync("domains", "list", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "id,host,default,active,ownership,txt_name,txt_value,tls,aasa,assetlinks,last_verified_at,created_at",
                WorkspaceFixtures.DomainId + ",go.example.com,true,false,pending," + WorkspaceFixtures.TxtHost + ","
                    + WorkspaceFixtures.TxtValue + ",pending,pending,pending,,2026-11-01T10:00:00.0000000+00:00",
                WorkspaceFixtures.OtherDomainId + ",links.example.org,false,true,not_required,,,ok,ok,ok,"
                    + "2026-11-30T09:00:00.0000000+00:00,2026-11-01T10:00:00.0000000+00:00",
                ThirdId + ",v.example.net,false,true,verified,,,ok,ok,ok,"
                    + "2026-11-30T09:00:00.0000000+00:00,2026-11-01T10:00:00.0000000+00:00",
                WorkspaceFixtures.NumberedId(4) + ",u.example.net,false,false,pending,,,pending,pending,pending,,"
                    + "2026-11-01T10:00:00.0000000+00:00",
            ],
            cli.StdoutLines);
        Assert.DoesNotContain(WorkspaceFixtures.UntrustedTxtValue, cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_that_may_not_read_domains_gets_the_read_domains_message()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        Forbid(cli, HttpMethod.Get, WorkspaceFixtures.DomainsPath);

        int exit = await cli.RunAsync("domains", "list");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([ReadDomainsMessage, WhoamiHint], cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task With_verbose_the_refusal_shows_the_refused_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        Forbid(cli, HttpMethod.Get, WorkspaceFixtures.DomainsPath);

        int exit = await cli.RunAsync("domains", "list", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Contains(ReadDomainsMessage, cli.StderrLines);
        Assert.Contains(
            "  The server answered GET /api/v1/domains with HTTP 403 (problem type https://tools.ietf.org/html/rfc9110).",
            cli.StderrLines);
        Assert.Contains(WhoamiHint, cli.StderrLines);
    }
}
