using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Workspaces;

public sealed class WorkspaceEditTests
{
    private const string NothingToChange = "✗ Nothing to change. Name at least one option, for example --consent-mode full.";

    private const string NotChecked = "Could not read the domains, so their own consent modes were not checked.";

    private const string Refusal =
        "✗ This API key may not change the workspace: that needs an owner key with the tenants:read and tenants:write scopes.";

    [Fact]
    public async Task No_option_is_a_usage_error_before_any_request_or_profile()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("workspace", "edit");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal([NothingToChange], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task A_blank_or_too_long_name_is_refused_before_any_request(string? name)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("workspace", "edit", "--name", name ?? new string('a', 201));

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ The workspace name must be 1 to 200 characters."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task An_unknown_consent_mode_is_refused_before_any_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("workspace", "edit", "--consent-mode", "aggregate-only");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ --consent-mode must be off, aggregate_only or full."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_consent_mode_in_any_case_is_sent_in_lower_case_to_the_own_workspace()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme(consentMode: "full"));
        AnswerPatch(cli, WorkspaceJson.Acme(consentMode: "off"));

        int exit = await cli.RunAsync("workspace", "edit", "--consent-mode", " OFF ");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest patch = Assert.Single(cli.RequestsTo(HttpMethod.Patch, WorkspaceJson.OwnPath));
        WorkspaceJson.AssertBody("""{"consent_mode":"off"}""", patch);
        WorkspaceJson.AssertFreshKey(patch);
        Assert.DoesNotContain(cli.Requests, request => request.Uri.AbsolutePath == WorkspaceJson.TenantPath(WorkspaceJson.AcmeId));
        Assert.Equal(
            [
                "✓ Workspace acme updated.",
                "· Changed: consent mode.",
                "· Consent mode off applies from now on: " + WorkspaceJson.OffMeaning + ".",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WorkspaceJson.DomainsPath));
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task A_consent_mode_in_upper_case_is_sent_in_lower_case()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme(consentMode: "aggregate_only"));
        AnswerPatch(cli, WorkspaceJson.Acme(consentMode: "full"));
        WorkspaceFixtures.AnswerDomains(cli);

        int exit = await cli.RunAsync("workspace", "edit", "--consent-mode", "FULL");

        Assert.Equal(ExitCodes.Success, exit);
        WorkspaceJson.AssertBody("""{"consent_mode":"full"}""", Assert.Single(cli.RequestsTo(HttpMethod.Patch, WorkspaceJson.OwnPath)));
        Assert.Equal(
            [
                "✓ Workspace acme updated.",
                "· Changed: consent mode.",
                "· Consent mode full applies from now on: " + WorkspaceJson.FullMeaning + ".",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Only_the_name_is_sent_when_only_the_name_changes()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme());
        AnswerPatch(cli, WorkspaceJson.Acme(name: "Acme Group"));

        int exit = await cli.RunAsync("workspace", "edit", "--name", "  Acme Group ", "--consent-mode", "full");

        Assert.Equal(ExitCodes.Success, exit);
        WorkspaceJson.AssertBody("""{"name":"Acme Group"}""", Assert.Single(cli.RequestsTo(HttpMethod.Patch, WorkspaceJson.OwnPath)));
        Assert.Equal(["✓ Workspace acme updated.", "· Changed: name."], cli.StdoutLines);
    }

    [Fact]
    public async Task Name_and_consent_mode_are_sent_together_and_named_in_order()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme(consentMode: "off"));
        AnswerPatch(cli, WorkspaceJson.Acme(consentMode: "aggregate_only", name: "Acme Group"));
        WorkspaceFixtures.AnswerDomains(cli);

        int exit = await cli.RunAsync("workspace", "edit", "--consent-mode", "aggregate_only", "--name", "Acme Group");

        Assert.Equal(ExitCodes.Success, exit);
        WorkspaceJson.AssertBody(
            """{"name":"Acme Group","consent_mode":"aggregate_only"}""",
            Assert.Single(cli.RequestsTo(HttpMethod.Patch, WorkspaceJson.OwnPath)));
        Assert.Equal(
            [
                "✓ Workspace acme updated.",
                "· Changed: name, consent mode.",
                "· Consent mode aggregate_only applies from now on: " + WorkspaceJson.AggregateMeaning + ".",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task The_same_values_send_nothing()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme());

        int exit = await cli.RunAsync("workspace", "edit", "--name", " Acme Corp ", "--consent-mode", "FULL");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· Workspace acme already has these values, so nothing was saved."], cli.StdoutLines);
        WorkspaceJson.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task The_same_values_print_the_current_document_for_scripts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject acme = WorkspaceJson.Acme();
        WorkspaceJson.AnswerOwn(cli, acme);

        int exit = await cli.RunAsync("workspace", "edit", "--consent-mode", "full", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.True(JsonNode.DeepEquals(acme, JsonNode.Parse(cli.Stdout)), cli.Stdout);
        Assert.Equal(["· Workspace acme already has these values, so nothing was saved."], cli.StderrLines);
        WorkspaceJson.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task Json_carries_the_answer_of_the_change()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme());
        JsonObject renamed = WorkspaceJson.Acme(name: "Acme Group");
        AnswerPatch(cli, renamed);

        int exit = await cli.RunAsync("workspace", "edit", "--name", "Acme Group", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.True(JsonNode.DeepEquals(renamed, JsonNode.Parse(cli.Stdout)), cli.Stdout);
        Assert.Equal(["✓ Workspace acme updated.", "· Changed: name."], cli.StderrLines);
    }

    [Fact]
    public async Task A_change_retried_after_a_503_carries_the_same_key_and_body()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme());
        cli.AnswerSequence(
            HttpMethod.Patch,
            WorkspaceJson.OwnPath,
            () => WorkspaceFixtures.StatusResponse(HttpStatusCode.ServiceUnavailable),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, WorkspaceJson.Acme(name: "Acme Group").ToJsonString()));

        int exit = await cli.RunAsync("workspace", "edit", "--name", "Acme Group");

        Assert.Equal(ExitCodes.Success, exit);
        List<CapturedRequest> patches = cli.RequestsTo(HttpMethod.Patch, WorkspaceJson.OwnPath);
        Assert.Equal(2, patches.Count);
        Assert.Equal(patches[0].Headers["Idempotency-Key"], patches[1].Headers["Idempotency-Key"]);
        Assert.Equal(patches[0].Body, patches[1].Body);
    }

    [Fact]
    public async Task A_key_that_may_not_read_the_workspace_is_refused_before_the_change()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.OwnPath);

        int exit = await cli.RunAsync("workspace", "edit", "--consent-mode", "full");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(
            ["✗ This API key may not read the workspace: that needs a key with the tenants:read scope.", WorkspaceJson.WhoamiHint],
            cli.StderrLines);
        WorkspaceJson.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_key_that_may_not_change_the_workspace_is_told_which_key_can()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme());
        WorkspaceJson.Forbid(cli, HttpMethod.Patch, WorkspaceJson.OwnPath);

        int exit = await cli.RunAsync("workspace", "edit", "--consent-mode", "off");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([Refusal, WorkspaceJson.WhoamiHint], cli.StderrLines);
        Assert.Equal(string.Empty, cli.Stdout);
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task The_refusal_shows_the_refused_request_with_verbose()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme());
        WorkspaceJson.Forbid(cli, HttpMethod.Patch, WorkspaceJson.OwnPath);

        int exit = await cli.RunAsync("workspace", "edit", "--consent-mode", "off", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        string[] lines = cli.StderrLines;
        int error = Array.IndexOf(lines, Refusal);
        Assert.True(error >= 0, cli.Stderr);
        Assert.StartsWith("  The server answered PATCH " + WorkspaceJson.OwnPath + " with HTTP 403", lines[error + 1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_workspace_gone_meanwhile_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme());
        WorkspaceJson.Problem(cli, HttpMethod.Patch, WorkspaceJson.OwnPath, HttpStatusCode.NotFound, "not-found");

        int exit = await cli.RunAsync("workspace", "edit", "--name", "Acme Group");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            ["✗ The server no longer has the workspace of this key.", "  Check the sign-in with `kyberware whoami`."],
            cli.StderrLines);
    }

    [Fact]
    public async Task Field_errors_of_the_server_exit_with_5_without_repeating_the_detail()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme());
        const string Message = "A display name may be at most 200 characters.";
        cli.AnswerWith(
            HttpMethod.Patch,
            WorkspaceJson.OwnPath,
            _ => CliHarness.ProblemResponse(
                HttpStatusCode.BadRequest,
                "validation-failed",
                Message,
                new Dictionary<string, string[]>(StringComparer.Ordinal) { ["name"] = [Message] }));

        int exit = await cli.RunAsync("workspace", "edit", "--name", "Acme Group");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Contains("  name: " + Message, cli.StderrLines);
        Assert.Single(cli.StderrLines, line => line.Contains(Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Widening_to_full_names_the_one_domain_that_stays_tighter()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme(consentMode: "aggregate_only"));
        AnswerPatch(cli, WorkspaceJson.Acme(consentMode: "full"));
        WorkspaceFixtures.AnswerDomains(
            cli,
            WorkspaceFixtures.DomainObject(consentMode: "aggregate_only"),
            WorkspaceFixtures.DomainObject(WorkspaceFixtures.OtherHost, WorkspaceFixtures.OtherDomainId, isDefault: false));

        int exit = await cli.RunAsync("workspace", "edit", "--consent-mode", "full");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "! go.example.com keeps its own consent mode aggregate_only, because a domain can only tighten the workspace's consent"
                    + " mode. `kyberware domains edit go.example.com --consent-mode inherit` makes it follow the workspace.",
            ],
            cli.StderrLines);
        Assert.Equal("· Consent mode full applies from now on: " + WorkspaceJson.FullMeaning + ".", cli.StdoutLines[^1]);
        CapturedRequest domains = Assert.Single(cli.RequestsTo(HttpMethod.Get, WorkspaceJson.DomainsPath));
        Assert.False(domains.Headers.ContainsKey("Idempotency-Key"));
    }

    [Fact]
    public async Task Several_tighter_domains_are_listed_with_their_modes()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme(consentMode: "off"));
        AnswerPatch(cli, WorkspaceJson.Acme(consentMode: "full"));
        WorkspaceFixtures.AnswerDomains(
            cli,
            Domain("a.example.com", 1, "aggregate_only"),
            Domain("b.example.com", 2, "off"),
            Domain("c.example.com", 3, null),
            Domain("d.example.com", 4, "aggregate_only"));

        int exit = await cli.RunAsync("workspace", "edit", "--consent-mode", "full");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "! 3 domains keep a tighter consent mode of their own: a.example.com (aggregate_only), b.example.com (off), d.example.com"
                    + " (aggregate_only). A domain can only tighten the workspace's consent mode; `kyberware domains edit a.example.com"
                    + " --consent-mode inherit` makes a.example.com follow the workspace.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public async Task More_than_five_tighter_domains_are_counted_after_the_fifth()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme(consentMode: "aggregate_only"));
        AnswerPatch(cli, WorkspaceJson.Acme(consentMode: "full"));
        WorkspaceFixtures.AnswerDomains(
            cli,
            [
                .. Enumerable.Range(1, 7)
                    .Select(index => Domain(string.Create(CultureInfo.InvariantCulture, $"d{index}.example.com"), index, "off")),
            ]);

        int exit = await cli.RunAsync("workspace", "edit", "--consent-mode", "full", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(
            "! 7 domains keep a tighter consent mode of their own: d1.example.com (off), d2.example.com (off), d3.example.com (off),"
                + " d4.example.com (off), d5.example.com (off), and 2 more. A domain can only tighten the workspace's consent mode;"
                + " `kyberware domains edit d1.example.com --consent-mode inherit` makes d1.example.com follow the workspace.",
            cli.StderrLines);
    }

    [Fact]
    public async Task An_unknown_override_of_a_domain_is_ignored()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme(consentMode: "off"));
        AnswerPatch(cli, WorkspaceJson.Acme(consentMode: "full"));
        WorkspaceFixtures.AnswerDomains(cli, Domain("a.example.com", 1, "strict"), Domain("b.example.com", 2, "off"));

        int exit = await cli.RunAsync("workspace", "edit", "--consent-mode", "full");

        Assert.Equal(ExitCodes.Success, exit);
        string warning = Assert.Single(cli.StderrLines);
        Assert.StartsWith("! b.example.com keeps its own consent mode off, ", warning, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tightening_reads_no_domains()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme(consentMode: "full"));
        AnswerPatch(cli, WorkspaceJson.Acme(consentMode: "aggregate_only"));
        WorkspaceFixtures.AnswerDomains(cli, Domain("a.example.com", 1, "off"));

        int exit = await cli.RunAsync("workspace", "edit", "--consent-mode", "aggregate_only");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WorkspaceJson.DomainsPath));
        Assert.Empty(cli.StderrLines);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Domains_that_cannot_be_read_give_no_warning_and_a_verbose_line(HttpStatusCode status)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme(consentMode: "aggregate_only"));
        AnswerPatch(cli, WorkspaceJson.Acme(consentMode: "full"));
        cli.AnswerWith(HttpMethod.Get, WorkspaceJson.DomainsPath, _ => WorkspaceFixtures.StatusResponse(status));

        int exit = await cli.RunAsync("workspace", "edit", "--consent-mode", "full", "--verbose");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(NotChecked, cli.StderrLines);
        Assert.DoesNotContain(cli.StderrLines, line => line.StartsWith('!'));
        Assert.Equal("✓ Workspace acme updated.", cli.StdoutLines[0]);
    }

    [Fact]
    public async Task Without_verbose_a_failed_domain_read_is_silent()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme(consentMode: "aggregate_only"));
        AnswerPatch(cli, WorkspaceJson.Acme(consentMode: "full"));
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.DomainsPath);

        int exit = await cli.RunAsync("workspace", "edit", "--consent-mode", "full");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.StderrLines);
    }

    private static void AnswerPatch(CliHarness cli, JsonObject answer) =>
        cli.AnswerWith(HttpMethod.Patch, WorkspaceJson.OwnPath, _ => CliHarness.JsonResponse(HttpStatusCode.OK, answer.ToJsonString()));

    private static JsonObject Domain(string host, int index, string? consentMode) =>
        WorkspaceFixtures.DomainObject(
            host,
            "0193a7c2-0000-7000-8000-0000000d" + index.ToString("0000", CultureInfo.InvariantCulture),
            isDefault: index == 1,
            consentMode: consentMode);
}
