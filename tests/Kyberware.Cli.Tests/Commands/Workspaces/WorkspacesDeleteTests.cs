using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Workspaces;

public sealed class WorkspacesDeleteTests
{
    private const string Question =
        "Type acme to delete workspace acme for good (its keys, sign-ins and links stop working, its data stays on the server for the"
        + " audit trail, and its slug is never used again; this cannot be undone):";

    private const string DeletedInfo = "· Its data stays on the server for the audit trail, and the slug acme cannot be used again.";

    private const string OperatorProtected = "✗ Workspace acme operates this Kyberware server, so it cannot be deleted.";

    private const string OperatorHint =
        "  To delete it, let another workspace operate the server first: set KYBERWARE_INSTANCE_TENANT_ID (Helm:"
        + " control.config.instanceTenantId) to that workspace's id and restart the server.";

    private const string LastWorkspace =
        "✗ Workspace acme is the only workspace of this server that is not deleted, so it cannot be deleted: no key or sign-in would"
        + " work afterwards, and nobody could manage the server.";

    private const string LastWorkspaceHint =
        "  Keep it: a Kyberware server needs one working workspace. Create its successor first with `kyberware workspaces create"
        + " <new-slug>`.";

    private static readonly string AcmePath = WorkspaceJson.TenantPath(WorkspaceJson.AcmeId);

    [Fact]
    public async Task Typing_the_slug_deletes_the_workspace()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        SetUp(cli);
        AnswerDeleted(cli);
        cli.Prompt.Answers.Enqueue(" ACME ");

        int exit = await cli.RunAsync("workspaces", "delete", "acme");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([Question], cli.Prompt.Questions.ToArray());
        CapturedRequest delete = Assert.Single(cli.RequestsTo(HttpMethod.Delete, AcmePath));
        Assert.Null(delete.Body);
        WorkspaceJson.AssertFreshKey(delete);
        Assert.Equal(["✓ Workspace acme deleted.", DeletedInfo], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Theory]
    [InlineData("acm")]
    [InlineData("")]
    public async Task Another_answer_keeps_the_workspace(string answer)
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        SetUp(cli);
        cli.Prompt.Answers.Enqueue(answer);

        int exit = await cli.RunAsync("workspaces", "delete", "acme");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, AcmePath));
        Assert.Equal(["· Workspace acme was kept."], cli.StdoutLines);
    }

    [Fact]
    public async Task A_kept_workspace_is_reported_as_not_deleted_for_scripts()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        SetUp(cli);
        cli.Prompt.Answers.Enqueue("no");

        int exit = await cli.RunAsync("workspaces", "delete", "acme", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "{\"id\":\"" + WorkspaceJson.AcmeId + "\",\"slug\":\"acme\",\"deleted\":false}",
            JsonNode.Parse(cli.Stdout)!.ToJsonString());
        Assert.Equal(["· Workspace acme was kept."], cli.StderrLines);
        WorkspaceJson.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task Yes_deletes_without_asking_and_reports_it_for_scripts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        SetUp(cli);
        AnswerDeleted(cli);

        int exit = await cli.RunAsync("workspaces", "delete", "acme", "--yes", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, AcmePath));
        Assert.Equal(["id,slug,deleted", WorkspaceJson.AcmeId + ",acme,true"], cli.StdoutLines);
        Assert.Equal(["✓ Workspace acme deleted.", DeletedInfo], cli.StderrLines);
    }

    [Fact]
    public async Task Yaml_reports_the_deletion()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        SetUp(cli);
        AnswerDeleted(cli);

        int exit = await cli.RunAsync("workspaces", "delete", "acme", "--yes", "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("deleted: true", cli.StdoutLines);
        Assert.Contains("slug: acme", cli.StdoutLines);
    }

    [Fact]
    public async Task Without_a_terminal_yes_is_required()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        SetUp(cli);

        int exit = await cli.RunAsync("workspaces", "delete", "acme");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ Deleting workspace acme needs a confirmation, and there is no terminal to ask in.",
                "  Add --yes to delete it without asking.",
            ],
            cli.StderrLines);
        WorkspaceJson.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task An_already_deleted_workspace_is_reported_without_a_request()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Closed());

        int exit = await cli.RunAsync("workspaces", "delete", "closed-shop", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "{\"id\":\"" + WorkspaceJson.ClosedId + "\",\"slug\":\"closed-shop\",\"deleted\":true}",
            JsonNode.Parse(cli.Stdout)!.ToJsonString());
        Assert.Equal(["· Workspace closed-shop is already deleted."], cli.StderrLines);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Single(cli.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_own_workspace_is_never_deleted_and_nothing_is_asked(bool yes)
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme());
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme());

        int exit = yes
            ? await cli.RunAsync("workspaces", "delete", "acme", "--yes")
            : await cli.RunAsync("workspaces", "delete", "acme");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal([OperatorProtected, OperatorHint], cli.StderrLines);
        Assert.Empty(cli.Prompt.Questions);
        WorkspaceJson.AssertOnlyReads(cli);
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_key_that_cannot_read_its_workspace_never_deletes_the_only_workspace_that_is_not_deleted(bool yes)
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerLists(cli, [WorkspaceJson.Closed(), WorkspaceJson.Acme()], [WorkspaceJson.Acme()]);
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.OwnPath);

        int exit = yes
            ? await cli.RunAsync("workspaces", "delete", "acme", "--yes")
            : await cli.RunAsync("workspaces", "delete", "acme");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal([LastWorkspace, LastWorkspaceHint], cli.StderrLines);
        Assert.Empty(cli.Prompt.Questions);
        WorkspaceJson.AssertOnlyReads(cli);
        Assert.Equal(2, WorkspaceJson.ListRequests(cli).Count);
        Assert.False(WorkspaceJson.IncludesDeleted(WorkspaceJson.ListRequests(cli)[^1].Uri));
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task The_same_key_with_another_workspace_left_is_asked_to_type_the_slug()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerLists(cli, [WorkspaceJson.Default(), WorkspaceJson.Acme()], [WorkspaceJson.Default(), WorkspaceJson.Acme()]);
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.OwnPath);
        AnswerDeleted(cli);
        cli.Prompt.Answers.Enqueue("acme");

        int exit = await cli.RunAsync("workspaces", "delete", "acme", "--verbose");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([Question], cli.Prompt.Questions.ToArray());
        Assert.Contains("Could not read the workspace of this key, so the list of workspaces decides.", cli.StderrLines);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, AcmePath));
    }

    [Fact]
    public async Task The_operator_workspace_refused_by_the_server_cannot_be_deleted()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        SetUp(cli);
        WorkspaceJson.Problem(cli, HttpMethod.Delete, AcmePath, HttpStatusCode.Conflict, "write-conflict", "The instance tenant cannot be deleted.");

        int exit = await cli.RunAsync("workspaces", "delete", "acme", "--yes");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal([OperatorProtected, OperatorHint], cli.StderrLines);
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task A_workspace_gone_meanwhile_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        SetUp(cli);
        WorkspaceJson.Problem(cli, HttpMethod.Delete, AcmePath, HttpStatusCode.NotFound, "not-found");

        int exit = await cli.RunAsync("workspaces", "delete", "acme", "--yes");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(["✗ Workspace acme is no longer there; it may have been deleted meanwhile.", WorkspaceJson.ListHint], cli.StderrLines);
    }

    [Fact]
    public async Task A_caller_that_is_not_the_instance_operator_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        SetUp(cli);
        WorkspaceJson.Forbid(cli, HttpMethod.Delete, AcmePath);

        int exit = await cli.RunAsync("workspaces", "delete", "acme", "--yes", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        string[] lines = cli.StderrLines;
        int error = Array.IndexOf(lines, WorkspaceJson.OperatorRefusal("delete workspaces"));
        Assert.True(error >= 0, cli.Stderr);
        Assert.StartsWith("  The server answered DELETE " + AcmePath + " with HTTP 403", lines[error + 1], StringComparison.Ordinal);
        Assert.Equal(WorkspaceJson.WhoamiHint, lines[error + 2]);
    }

    [Fact]
    public async Task A_refused_lookup_is_the_delete_refusal()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.TenantsPath);

        int exit = await cli.RunAsync("workspaces", "delete", "acme", "--yes");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([WorkspaceJson.OperatorRefusal("delete workspaces"), WorkspaceJson.WhoamiHint], cli.StderrLines);
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task A_deletion_retried_after_a_503_carries_the_same_key()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        SetUp(cli);
        cli.AnswerSequence(
            HttpMethod.Delete,
            AcmePath,
            () => WorkspaceFixtures.StatusResponse(HttpStatusCode.ServiceUnavailable),
            () => new HttpResponseMessage(HttpStatusCode.NoContent));

        int exit = await cli.RunAsync("workspaces", "delete", "acme", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        List<CapturedRequest> deletes = cli.RequestsTo(HttpMethod.Delete, AcmePath);
        Assert.Equal(2, deletes.Count);
        Assert.Equal(deletes[0].Headers["Idempotency-Key"], deletes[1].Headers["Idempotency-Key"]);
        WorkspaceJson.AssertFreshKey(deletes[0]);
        Assert.Equal("✓ Workspace acme deleted.", cli.StdoutLines[0]);
    }

    /// <summary>The server's workspaces <c>default</c> (the caller's) and <c>acme</c>.</summary>
    private static void SetUp(CliHarness cli)
    {
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme());
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Default());
    }

    private static void AnswerDeleted(CliHarness cli) => cli.Answer(HttpMethod.Delete, AcmePath, HttpStatusCode.NoContent, string.Empty);
}
