using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

using static Kyberware.Cli.Tests.Commands.Domains.DomainTestSupport;

namespace Kyberware.Cli.Tests.Commands.Domains;

public sealed class DomainAddTests
{
    private const string PointLine =
        "· Point go.example.com at your Kyberware edge in DNS, then check it: `kyberware domains verify go.example.com`";

    [Fact]
    public async Task The_first_domain_becomes_the_default_without_being_asked()
    {
        using CliHarness cli = await SignedInAsync(false);
        AnswerCreated(cli, WorkspaceFixtures.UncheckedDomainObject());

        int exit = await cli.RunAsync("domains", "add", " go.example.com ");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest post = Assert.Single(cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.DomainsPath));
        AssertBody("""{"host":"go.example.com","is_default":true}""", post);
        AssertKey(post);
        Assert.Equal(
            ["✓ Domain go.example.com added.", "· It is the default domain for new links.", PointLine],
            cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        AssertNoKeyOnReads(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Default_clears_every_other_default_domain_with_a_key_each()
    {
        using CliHarness cli = await SignedInAsync(
            false,
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: true));
        AnswerCreated(cli, WorkspaceFixtures.UncheckedDomainObject());
        cli.Answer(
            HttpMethod.Patch,
            WorkspaceFixtures.DomainPath(WorkspaceFixtures.OtherDomainId),
            HttpStatusCode.OK,
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false).ToJsonString());

        int exit = await cli.RunAsync("domains", "add", "go.example.com", "--default");

        Assert.Equal(ExitCodes.Success, exit);
        List<CapturedRequest> writes = Writes(cli);
        Assert.Equal(2, writes.Count);
        Assert.Equal(HttpMethod.Post, writes[0].Method);
        AssertBody("""{"host":"go.example.com","is_default":true}""", writes[0]);
        Assert.Equal(HttpMethod.Patch, writes[1].Method);
        Assert.Equal(WorkspaceFixtures.DomainPath(WorkspaceFixtures.OtherDomainId), writes[1].Uri.AbsolutePath);
        AssertBody("""{"is_default":false}""", writes[1]);
        Assert.NotEqual(AssertKey(writes[0]), AssertKey(writes[1]));
        Assert.Equal(
            [
                "✓ Domain go.example.com added.",
                "· It is the default domain for new links.",
                "· links.example.org is no longer the default domain.",
                PointLine,
            ],
            cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task A_default_the_server_refuses_to_clear_is_warned_about()
    {
        using CliHarness cli = await SignedInAsync(
            false,
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: true));
        AnswerCreated(cli, WorkspaceFixtures.UncheckedDomainObject());
        cli.AnswerWith(
            HttpMethod.Patch,
            WorkspaceFixtures.DomainPath(WorkspaceFixtures.OtherDomainId),
            _ => CliHarness.ProblemResponse(HttpStatusCode.NotFound, "not-found"));

        int exit = await cli.RunAsync("domains", "add", "go.example.com", "--default");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["✓ Domain go.example.com added.", "· It is the default domain for new links.", PointLine], cli.StdoutLines);
        string warning = Assert.Single(cli.StderrLines);
        Assert.StartsWith("! links.example.org is still marked as default too: ", warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_later_domain_without_default_leaves_the_default_alone()
    {
        using CliHarness cli = await SignedInAsync(
            false,
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: true));
        AnswerCreated(cli, WorkspaceFixtures.UncheckedDomainObject(isDefault: false));

        int exit = await cli.RunAsync("domains", "add", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest post = Assert.Single(Writes(cli));
        AssertBody("""{"host":"go.example.com","is_default":false}""", post);
        Assert.Equal(["✓ Domain go.example.com added.", PointLine], cli.StdoutLines);
    }

    [Theory]
    [InlineData("WWW.Go.Example.COM", true)]
    [InlineData("https://go.example.com/path", true)]
    [InlineData("Go.Example.com.", false)]
    [InlineData("go.example.com", false)]
    public async Task A_host_the_server_stores_differently_is_named(string typed, bool named)
    {
        using CliHarness cli = await SignedInAsync(false);
        AnswerCreated(cli, WorkspaceFixtures.UncheckedDomainObject());

        int exit = await cli.RunAsync("domains", "add", typed);

        Assert.Equal(ExitCodes.Success, exit);
        AssertBody("{\"host\":\"" + typed + "\",\"is_default\":true}", Assert.Single(Writes(cli)));
        if (named)
        {
            Assert.Equal("· The server stores the host as go.example.com.", cli.StdoutLines[1]);
        }
        else
        {
            Assert.DoesNotContain("· The server stores the host as go.example.com.", cli.StdoutLines);
        }
    }

    [Fact]
    public async Task A_domain_waiting_for_dns_shows_the_record_to_publish()
    {
        using CliHarness cli = await SignedInAsync(false);
        AnswerCreated(cli, WorkspaceFixtures.PendingDomainObject());

        int exit = await cli.RunAsync("domains", "add", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "✓ Domain go.example.com added.",
                "· It is the default domain for new links.",
                .. RecordBlock,
                "· Then run: `kyberware domains verify go.example.com`",
                "· Until it is verified, another workspace can take go.example.com: at any time with a DNS record of its own, or without one"
                    + " after 24 hours (the server's default) while the domain has no links and no apps, and no visitor used it.",
            ],
            cli.StdoutLines);
        Assert.Equal(
            ["! go.example.com stays switched off until you prove that you own it. Publish this DNS record at your DNS provider:"],
            cli.StderrLines);
    }

    [Fact]
    public async Task A_record_not_in_the_kyberware_form_fails_after_the_success_line()
    {
        using CliHarness cli = await SignedInAsync(false);
        AnswerCreated(cli, WorkspaceFixtures.UntrustedDomainObject());

        int exit = await cli.RunAsync("domains", "add", "go.example.com");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(["✓ Domain go.example.com added.", "· It is the default domain for new links."], cli.StdoutLines);
        Assert.Equal(
            [
                "✗ The server sent a DNS ownership record that is not in the Kyberware form, so it is not shown.",
                "  Do not publish DNS records the CLI did not show; check with `kyberware whoami` that this is your server.",
            ],
            cli.StderrLines);
        Assert.DoesNotContain(WorkspaceFixtures.UntrustedTxtValue, cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Consent_mode_and_open_graph_defaults_are_sent()
    {
        using CliHarness cli = await SignedInAsync(
            false,
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: true));
        AnswerCreated(cli, WorkspaceFixtures.UncheckedDomainObject(isDefault: false));

        int exit = await cli.RunAsync(
            "domains",
            "add",
            "go.example.com",
            "--consent-mode",
            "Aggregate_Only",
            "--og-title",
            " Example shop ",
            "--og-image",
            "https://example.com/og.png",
            "--og-site-name",
            "");

        Assert.Equal(ExitCodes.Success, exit);
        AssertBody(
            """
            {"host":"go.example.com","is_default":false,"consent_mode_override":"aggregate_only",
             "default_og":{"title":"Example shop","image_url":"https://example.com/og.png"}}
            """,
            Assert.Single(Writes(cli)));
    }

    [Fact]
    public async Task An_invalid_host_stops_before_any_request()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("domains", "add", "not a host");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ \"not a host\" is not a domain name. Use a host such as go.example.com."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task An_unknown_consent_mode_stops_before_any_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("domains", "add", "go.example.com", "--consent-mode", "inherit");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ --consent-mode must be off, aggregate_only or full."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_host_registered_elsewhere_exits_with_5()
    {
        using CliHarness cli = await SignedInAsync(false);
        cli.AnswerWith(
            HttpMethod.Post,
            WorkspaceFixtures.DomainsPath,
            _ => CliHarness.ProblemResponse(
                HttpStatusCode.Conflict,
                "domain-taken",
                "That host is already registered on this instance. A host serves exactly one tenant."));

        int exit = await cli.RunAsync("domains", "add", "go.example.com");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                "✗ That domain is already registered on this Kyberware server.",
                "  Use a different host name. If the domain is yours, ask the server operator.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_taken_host_shows_the_record_that_proves_the_ownership()
    {
        using CliHarness cli = await SignedInAsync(false);
        AnswerTaken(cli, "domain-taken", WorkspaceFixtures.TxtHost, WorkspaceFixtures.TxtValue);

        int exit = await cli.RunAsync("domains", "add", "https://WWW.Go.Example.com/");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(RecordBlock, cli.StdoutLines);
        Assert.Equal(
            [
                "✗ That domain is already registered on this Kyberware server.",
                "  If you own go.example.com, publish the DNS record above at your DNS provider, then run"
                    + " `kyberware domains add go.example.com` again. DNS changes can take minutes, sometimes hours, and a check made before"
                    + " the record existed can be remembered for up to an hour. If you do not own it, use a different host name.",
            ],
            cli.StderrLines);
    }

    [Theory]
    [InlineData("json")]
    [InlineData("yaml")]
    [InlineData("csv")]
    public async Task A_taken_host_names_the_record_in_the_hint_for_scripts(string format)
    {
        using CliHarness cli = await SignedInAsync(false);
        AnswerTaken(cli, "domain-taken", WorkspaceFixtures.TxtHost, WorkspaceFixtures.TxtValue);

        int exit = await cli.RunAsync("domains", "add", "go.example.com", "--output", format);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Empty(cli.Stdout);
        Assert.Equal(
            [
                "✗ That domain is already registered on this Kyberware server.",
                "  If you own go.example.com, publish the TXT record " + WorkspaceFixtures.TxtHost + " with the value "
                    + WorkspaceFixtures.TxtValue + " at your DNS provider, then run `kyberware domains add go.example.com` again. DNS"
                    + " changes can take minutes, sometimes hours, and a check made before the record existed can be remembered for up to"
                    + " an hour. If you do not own it, use a different host name.",
            ],
            cli.StderrLines);
    }

    /// <summary>An answer that asks for another DNS record is not relayed, and only a taken host has one at all.</summary>
    [Theory]
    [InlineData("domain-taken", "_acme-challenge.go.example.com", WorkspaceFixtures.TxtValue)]
    [InlineData("domain-taken", "_kyberware-verify.links.example.org", WorkspaceFixtures.TxtValue)]
    [InlineData("domain-taken", WorkspaceFixtures.TxtHost, WorkspaceFixtures.UntrustedTxtValue)]
    [InlineData("domain-taken", WorkspaceFixtures.TxtHost, null)]
    [InlineData("domain-in-use", WorkspaceFixtures.TxtHost, WorkspaceFixtures.TxtValue)]
    public async Task A_taken_host_with_a_record_in_another_form_keeps_the_general_hint(string type, string txtHost, string? txtValue)
    {
        using CliHarness cli = await SignedInAsync(false);
        AnswerTaken(cli, type, txtHost, txtValue);

        int exit = await cli.RunAsync("domains", "add", "go.example.com");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Empty(cli.Stdout);
        Assert.DoesNotContain(txtHost, cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("DNS", cli.Stderr, StringComparison.Ordinal);
        if (type == "domain-taken")
        {
            Assert.Equal("  Use a different host name. If the domain is yours, ask the server operator.", cli.StderrLines[^1]);
        }
    }

    [Fact]
    public async Task A_key_that_may_not_add_domains_gets_the_change_domains_message()
    {
        using CliHarness cli = await SignedInAsync(false);
        Forbid(cli, HttpMethod.Post, WorkspaceFixtures.DomainsPath);

        int exit = await cli.RunAsync("domains", "add", "go.example.com", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(ChangeDomainsMessage, cli.StderrLines.First(line => line.StartsWith('✗')));
        Assert.Contains(
            "  The server answered POST /api/v1/domains with HTTP 403 (problem type https://tools.ietf.org/html/rfc9110).",
            cli.StderrLines);
        Assert.Contains(WhoamiHint, cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_key_that_may_not_list_domains_adds_without_an_automatic_default()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        Forbid(cli, HttpMethod.Get, WorkspaceFixtures.DomainsPath);
        AnswerCreated(cli, WorkspaceFixtures.UncheckedDomainObject(isDefault: false));

        int exit = await cli.RunAsync("domains", "add", "go.example.com");

        Assert.Equal(ExitCodes.Success, exit);
        AssertBody("""{"host":"go.example.com","is_default":false}""", Assert.Single(Writes(cli)));
        Assert.Equal(["✓ Domain go.example.com added.", PointLine], cli.StdoutLines);
    }

    [Fact]
    public async Task Json_prints_the_domain_and_sends_the_notes_to_standard_error()
    {
        using CliHarness cli = await SignedInAsync(false);
        AnswerCreated(cli, WorkspaceFixtures.PendingDomainObject());

        int exit = await cli.RunAsync("domains", "add", "go.example.com", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode domain = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(WorkspaceFixtures.TxtHost, domain["ownership_txt_host"]!.GetValue<string>());
        Assert.Contains("✓ Domain go.example.com added.", cli.StderrLines);
        Assert.Contains("· Then run: `kyberware domains verify go.example.com`", cli.StderrLines);
        Assert.DoesNotContain("DNS record", cli.StderrLines);
        Assert.DoesNotContain(WorkspaceFixtures.TxtValue, cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Csv_is_one_row_with_the_list_columns()
    {
        using CliHarness cli = await SignedInAsync(false);
        AnswerCreated(cli, WorkspaceFixtures.PendingDomainObject());

        int exit = await cli.RunAsync("domains", "add", "go.example.com", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "id,host,default,active,ownership,txt_name,txt_value,tls,aasa,assetlinks,last_verified_at,created_at",
                WorkspaceFixtures.DomainId + ",go.example.com,true,false,pending," + WorkspaceFixtures.TxtHost + ","
                    + WorkspaceFixtures.TxtValue + ",pending,pending,pending,,2026-11-01T10:00:00.0000000+00:00",
            ],
            cli.StdoutLines);
    }

    /// <summary>Answers <c>POST /api/v1/domains</c> with 409 and the DNS record of the host.</summary>
    private static void AnswerTaken(CliHarness cli, string type, string txtHost, string? txtValue) =>
        cli.AnswerWith(
            HttpMethod.Post,
            WorkspaceFixtures.DomainsPath,
            _ => WorkspaceFixtures.TakenHostResponse(type, txtHost, txtValue));

    /// <summary>Answers <c>POST /api/v1/domains</c> with 201 and the domain.</summary>
    private static void AnswerCreated(CliHarness cli, JsonObject domain) =>
        cli.Answer(HttpMethod.Post, WorkspaceFixtures.DomainsPath, HttpStatusCode.Created, domain.ToJsonString());
}
