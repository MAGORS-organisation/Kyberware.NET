using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Workspaces;

public sealed class WorkspacesEditTests
{
    private const string Question =
        "Suspend workspace acme? Its API keys, SDK keys and sign-ins stop working and its links answer 404 until it is made active again.";

    private const string SuspendedWarning =
        "! The API keys, SDK keys and sign-ins of acme stop working now, and its links answer 404. Make it active again with"
        + " `kyberware workspaces edit acme --activate`.";

    private const string OperatorProtected = "✗ Workspace acme operates this Kyberware server, so it cannot be suspended.";

    private const string OperatorHint =
        "  To suspend it, let another workspace operate the server first: set KYBERWARE_INSTANCE_TENANT_ID (Helm:"
        + " control.config.instanceTenantId) to that workspace's id and restart the server.";

    private const string LastWorkspace =
        "✗ Workspace acme is the only workspace of this server that is not deleted, so it cannot be suspended: no key or sign-in would"
        + " work afterwards, and nobody could manage the server.";

    private const string LastWorkspaceHint =
        "  Keep it: a Kyberware server needs one working workspace. Create its successor first with `kyberware workspaces create"
        + " <new-slug>`.";

    private const string ListDecides = "Could not read the workspace of this key, so the list of workspaces decides.";

    private static readonly string AcmePath = WorkspaceJson.TenantPath(WorkspaceJson.AcmeId);

    [Theory]
    [InlineData("ACME")]
    [InlineData("ＡＣＭＥ")]
    [InlineData(" acme ")]
    public async Task A_slug_in_any_spelling_the_server_folds_is_found_in_one_list_with_the_deleted_workspaces(string reference)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme());
        AnswerPatch(cli, WorkspaceJson.Acme(name: "Acme Group"));

        int exit = await cli.RunAsync("workspaces", "edit", reference, "--name", "Acme Group");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest list = Assert.Single(WorkspaceJson.ListRequests(cli));
        Assert.True(WorkspaceJson.IncludesDeleted(list.Uri));
        CapturedRequest patch = Assert.Single(cli.RequestsTo(HttpMethod.Patch, AcmePath));
        WorkspaceJson.AssertBody("""{"name":"Acme Group"}""", patch);
        WorkspaceJson.AssertFreshKey(patch);
        Assert.Equal(["✓ Workspace acme updated.", "· Changed: name."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task A_whole_id_is_read_directly()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOne(cli, WorkspaceJson.Acme());
        AnswerPatch(cli, WorkspaceJson.Acme(consentMode: "off"));

        int exit = await cli.RunAsync("workspaces", "edit", WorkspaceJson.AcmeId.ToUpperInvariant(), "--consent-mode", "off");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, AcmePath));
        Assert.Empty(WorkspaceJson.ListRequests(cli));
        Assert.Equal(
            ["✓ Workspace acme updated.", "· Changed: consent mode.", "· Consent mode off applies from now on: " + WorkspaceJson.OffMeaning + "."],
            cli.StdoutLines);
    }

    [Fact]
    public async Task An_unknown_whole_id_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("workspaces", "edit", WorkspaceJson.AcmeId, "--name", "x");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(["✗ There is no workspace with the id " + WorkspaceJson.AcmeId + ".", WorkspaceJson.ListHint], cli.StderrLines);
    }

    [Theory]
    [InlineData("0a31c9d2")]
    [InlineData("4e7f0a31c9d2")]
    [InlineData("4E7F-0A31C9D2")]
    public async Task The_last_hex_digits_of_an_id_name_the_workspace(string reference)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme(), WorkspaceJson.Workspace(WorkspaceJson.AcmeTwinId, "acme-eu", "Acme EU"));
        AnswerPatch(cli, WorkspaceJson.Acme(name: "Acme Group"));

        int exit = await cli.RunAsync("workspaces", "edit", reference, "--name", "Acme Group");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Patch, AcmePath));
    }

    [Fact]
    public async Task Two_ids_that_end_alike_are_listed_whole()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        const string Other = "0193b115-0000-7000-8000-00000a31c9d2";
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Acme(), WorkspaceJson.Workspace(Other, "acme-us", "Acme US"));

        int exit = await cli.RunAsync("workspaces", "edit", "0a31c9d2", "--name", "x");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ Several workspaces have ids that end with 0a31c9d2: " + WorkspaceJson.AcmeId + ", " + Other + ".",
                "  Name the workspace by its whole id.",
            ],
            cli.StderrLines);
        WorkspaceJson.AssertOnlyReads(cli);
    }

    [Theory]
    [InlineData("0193b114")]
    [InlineData("c9d20")]
    [InlineData("shop")]
    public async Task A_text_that_matches_no_slug_and_no_end_of_an_id_is_not_found(string reference)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme());

        int exit = await cli.RunAsync("workspaces", "edit", reference, "--name", "x");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(["✗ There is no workspace " + reference + " on this server.", WorkspaceJson.ListHint], cli.StderrLines);
        WorkspaceJson.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_slug_that_looks_like_a_short_id_wins_over_the_end_of_an_id()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        const string HexId = "0193b6a0-2c4d-7e5f-8a1b-0000000000aa";
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Acme(), WorkspaceJson.Workspace(HexId, "0a31c9d2", "Hex"));
        cli.AnswerWith(
            HttpMethod.Patch,
            WorkspaceJson.TenantPath(HexId),
            _ => CliHarness.JsonResponse(HttpStatusCode.OK, WorkspaceJson.Workspace(HexId, "0a31c9d2", "Hex Two").ToJsonString()));

        int exit = await cli.RunAsync("workspaces", "edit", "0a31c9d2", "--name", "Hex Two");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Patch, WorkspaceJson.TenantPath(HexId)));
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, AcmePath));
    }

    [Fact]
    public async Task An_unknown_slug_in_a_list_at_the_cap_says_to_name_newer_workspaces_by_id()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Many(500));

        int exit = await cli.RunAsync("workspaces", "edit", "acme", "--name", "x");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            [
                "✗ There is no workspace acme on this server.",
                WorkspaceJson.ListHint + " The server lists only its 500 oldest workspaces; name a newer one by its id.",
            ],
            cli.StderrLines);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task An_empty_reference_is_a_usage_error_before_any_request(string reference)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("workspaces", "edit", reference, "--name", "x");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ Name the workspace by its slug or id, for example acme."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_deleted_workspace_cannot_be_changed()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Closed());

        int exit = await cli.RunAsync("workspaces", "edit", "closed-shop", "--activate");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                "✗ Workspace closed-shop is deleted, so it cannot be changed.",
                "  A deleted workspace cannot be restored; create a new one with `kyberware workspaces create <new-slug>`.",
            ],
            cli.StderrLines);
        WorkspaceJson.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task Suspend_and_activate_together_are_refused_before_any_request()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("workspaces", "edit", "acme", "--suspend", "--activate");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ Use either --suspend or --activate, not both."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task No_option_is_a_usage_error_before_any_request()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("workspaces", "edit", "acme");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ Nothing to change. Name at least one option, for example --consent-mode full."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Suspending_a_suspended_workspace_sends_nothing_and_asks_nothing()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme(status: "suspended"));

        int exit = await cli.RunAsync("workspaces", "edit", "acme", "--suspend");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· Workspace acme already has these values, so nothing was saved."], cli.StdoutLines);
        Assert.Empty(cli.Prompt.Questions);
        WorkspaceJson.AssertOnlyReads(cli);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WorkspaceJson.OwnPath));
    }

    [Fact]
    public async Task A_confirmed_suspension_sends_the_status_and_warns_what_stops()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme());
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Default());
        AnswerPatch(cli, WorkspaceJson.Acme(status: "suspended"));
        cli.Prompt.Confirmations.Enqueue(true);

        int exit = await cli.RunAsync("workspaces", "edit", "acme", "--suspend");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([Question], cli.Prompt.Questions.ToArray());
        WorkspaceJson.AssertBody("""{"status":"suspended"}""", Assert.Single(cli.RequestsTo(HttpMethod.Patch, AcmePath)));
        Assert.Equal(["✓ Workspace acme updated.", "· Changed: status."], cli.StdoutLines);
        Assert.Equal([SuspendedWarning], cli.StderrLines);
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task A_declined_suspension_changes_nothing_and_prints_the_current_document_for_scripts()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        JsonObject acme = WorkspaceJson.Acme();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), acme);
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Default());
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync("workspaces", "edit", "acme", "--suspend", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.True(JsonNode.DeepEquals(acme, JsonNode.Parse(cli.Stdout)), cli.Stdout);
        Assert.Equal(["· Workspace acme was not changed."], cli.StderrLines);
        WorkspaceJson.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task Yes_suspends_without_asking()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme());
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Default());
        AnswerPatch(cli, WorkspaceJson.Acme(status: "suspended"));

        int exit = await cli.RunAsync("workspaces", "edit", "acme", "--suspend", "--yes", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Equal(
            [
                "id,slug,name,status,consent_mode,created_at",
                WorkspaceJson.AcmeId + ",acme,Acme Corp,suspended,full,2026-12-01T09:12:00.0000000+00:00",
            ],
            cli.StdoutLines);
        Assert.Equal(["✓ Workspace acme updated.", "· Changed: status.", SuspendedWarning], cli.StderrLines);
    }

    [Fact]
    public async Task Without_a_terminal_a_suspension_needs_yes()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme());
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Default());

        int exit = await cli.RunAsync("workspaces", "edit", "acme", "--suspend");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ Suspending workspace acme needs a confirmation, and there is no terminal to ask in.",
                "  Add --yes to suspend it without asking.",
            ],
            cli.StderrLines);
        WorkspaceJson.AssertOnlyReads(cli);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_own_workspace_is_never_suspended_and_nothing_is_asked(bool yes)
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme());
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme());

        int exit = yes
            ? await cli.RunAsync("workspaces", "edit", "acme", "--suspend", "--yes")
            : await cli.RunAsync("workspaces", "edit", "acme", "--suspend");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal([OperatorProtected, OperatorHint], cli.StderrLines);
        Assert.Empty(cli.Prompt.Questions);
        WorkspaceJson.AssertOnlyReads(cli);
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Theory]
    [InlineData(false, "acme")]
    [InlineData(true, "acme")]
    [InlineData(true, WorkspaceJson.AcmeId)]
    public async Task A_key_that_cannot_read_its_workspace_never_suspends_the_only_workspace(bool yes, string reference)
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerLists(cli, [WorkspaceJson.Acme(), WorkspaceJson.Closed()], [WorkspaceJson.Acme()]);
        WorkspaceJson.AnswerOne(cli, WorkspaceJson.Acme());
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.OwnPath);

        int exit = yes
            ? await cli.RunAsync("workspaces", "edit", reference, "--suspend", "--yes", "--verbose")
            : await cli.RunAsync("workspaces", "edit", reference, "--suspend", "--verbose");

        Assert.Equal(ExitCodes.InvalidData, exit);
        string[] lines = cli.StderrLines;
        Assert.Contains(ListDecides, lines);
        Assert.Equal([LastWorkspace, LastWorkspaceHint], lines[^2..]);
        Assert.Empty(cli.Prompt.Questions);
        WorkspaceJson.AssertOnlyReads(cli);
        CapturedRequest guardList = WorkspaceJson.ListRequests(cli)[^1];
        Assert.False(WorkspaceJson.IncludesDeleted(guardList.Uri));
        Assert.True(
            cli.Requests.FindIndex(request => request.Uri.AbsolutePath == WorkspaceJson.OwnPath)
                < cli.Requests.IndexOf(guardList));
    }

    [Fact]
    public async Task The_last_workspace_refusal_speaks_of_workspaces()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerLists(cli, [WorkspaceJson.Acme()], [WorkspaceJson.Acme()]);
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.OwnPath);

        int exit = await cli.RunAsync("workspaces", "edit", "acme", "--suspend", "--yes");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal([LastWorkspace, LastWorkspaceHint], cli.StderrLines);
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task With_another_workspace_in_the_list_the_question_follows_and_the_server_decides()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerLists(cli, [WorkspaceJson.Acme(), WorkspaceJson.OldShop()], [WorkspaceJson.Acme(), WorkspaceJson.OldShop()]);
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.OwnPath);
        WorkspaceJson.Problem(cli, HttpMethod.Patch, AcmePath, HttpStatusCode.Conflict, "write-conflict", "The instance tenant cannot be suspended.");
        cli.Prompt.Confirmations.Enqueue(true);

        int exit = await cli.RunAsync("workspaces", "edit", "acme", "--suspend");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal([Question], cli.Prompt.Questions.ToArray());
        Assert.Single(cli.RequestsTo(HttpMethod.Patch, AcmePath));
        Assert.Equal([OperatorProtected, OperatorHint], cli.StderrLines);
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task A_failed_fallback_list_ends_the_command_without_a_change()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        cli.AnswerWith(
            HttpMethod.Get,
            WorkspaceJson.TenantsPath,
            request => WorkspaceJson.IncludesDeleted(request.RequestUri!)
                ? CliHarness.JsonResponse(HttpStatusCode.OK, WorkspaceJson.List(WorkspaceJson.Default(), WorkspaceJson.Acme()))
                : WorkspaceFixtures.StatusResponse(HttpStatusCode.InternalServerError));
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.OwnPath);

        int exit = await cli.RunAsync("workspaces", "edit", "acme", "--suspend", "--yes");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Empty(cli.Prompt.Questions);
        WorkspaceJson.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_refused_fallback_list_is_the_operator_refusal()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(
            HttpMethod.Get,
            WorkspaceJson.TenantsPath,
            request => WorkspaceJson.IncludesDeleted(request.RequestUri!)
                ? CliHarness.JsonResponse(HttpStatusCode.OK, WorkspaceJson.List(WorkspaceJson.Default(), WorkspaceJson.Acme()))
                : WorkspaceFixtures.StatusResponse(HttpStatusCode.Forbidden));
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.OwnPath);

        int exit = await cli.RunAsync("workspaces", "edit", "acme", "--suspend", "--yes");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([WorkspaceJson.OperatorRefusal("change workspaces"), WorkspaceJson.WhoamiHint], cli.StderrLines);
        WorkspaceJson.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task Activate_sends_the_status_without_asking_and_says_what_works_again()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme(status: "suspended"));
        AnswerPatch(cli, WorkspaceJson.Acme());

        int exit = await cli.RunAsync("workspaces", "edit", "acme", "--activate");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WorkspaceJson.OwnPath));
        WorkspaceJson.AssertBody("""{"status":"active"}""", Assert.Single(cli.RequestsTo(HttpMethod.Patch, AcmePath)));
        Assert.Equal(
            ["✓ Workspace acme updated.", "· Changed: status.", "· The API keys, SDK keys, sign-ins and links of acme work again."],
            cli.StdoutLines);
    }

    [Fact]
    public async Task Name_consent_mode_and_status_are_sent_together_and_named_in_order()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme(status: "suspended", consentMode: "off"));
        AnswerPatch(cli, WorkspaceJson.Acme(name: "Acme Group"));

        int exit = await cli.RunAsync("workspaces", "edit", "acme", "--activate", "--consent-mode", "full", "--name", "Acme Group");

        Assert.Equal(ExitCodes.Success, exit);
        WorkspaceJson.AssertBody(
            """{"name":"Acme Group","consent_mode":"full","status":"active"}""",
            Assert.Single(cli.RequestsTo(HttpMethod.Patch, AcmePath)));
        Assert.Equal(
            [
                "✓ Workspace acme updated.",
                "· Changed: name, consent mode, status.",
                "· Consent mode full applies from now on: " + WorkspaceJson.FullMeaning + ".",
                "· The API keys, SDK keys, sign-ins and links of acme work again.",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WorkspaceJson.DomainsPath));
    }

    [Fact]
    public async Task A_workspace_gone_meanwhile_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme());
        WorkspaceJson.Problem(cli, HttpMethod.Patch, AcmePath, HttpStatusCode.NotFound, "not-found");

        int exit = await cli.RunAsync("workspaces", "edit", "acme", "--name", "Acme Group");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(["✗ Workspace acme is no longer there; it may have been deleted meanwhile.", WorkspaceJson.ListHint], cli.StderrLines);
    }

    [Fact]
    public async Task A_refused_lookup_is_the_operator_refusal()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.TenantsPath);

        int exit = await cli.RunAsync("workspaces", "edit", "acme", "--name", "Acme Group");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([WorkspaceJson.OperatorRefusal("change workspaces"), WorkspaceJson.WhoamiHint], cli.StderrLines);
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task A_refused_change_is_the_operator_refusal_with_the_request_line()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme());
        WorkspaceJson.Forbid(cli, HttpMethod.Patch, AcmePath);

        int exit = await cli.RunAsync("workspaces", "edit", "acme", "--name", "Acme Group", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        string[] lines = cli.StderrLines;
        int error = Array.IndexOf(lines, WorkspaceJson.OperatorRefusal("change workspaces"));
        Assert.True(error >= 0, cli.Stderr);
        Assert.StartsWith("  The server answered PATCH " + AcmePath + " with HTTP 403", lines[error + 1], StringComparison.Ordinal);
        Assert.Equal(WorkspaceJson.WhoamiHint, lines[error + 2]);
    }

    private static void AnswerPatch(CliHarness cli, JsonObject answer) =>
        cli.AnswerWith(HttpMethod.Patch, AcmePath, _ => CliHarness.JsonResponse(HttpStatusCode.OK, answer.ToJsonString()));
}
