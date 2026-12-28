using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Workspaces;

public sealed class WorkspacesCreateTests
{
    private const string SlugRule =
        "\" is not a workspace slug. Use 3 to 64 lower-case letters, digits, hyphens or underscores, for example acme.";

    private const string NoKeyInfo =
        "· acme has no API key yet, and none can be made from here: an API key creates keys only in its own workspace.";

    private const string SignInInfo =
        "· People sign in to acme with single sign-on (`kyberware login --sso`): the identity provider's tokens must name acme or its id"
        + " in the workspace claim and a role in the role claim (kyberware_tenant and kyberware_role unless the server sets other names).";

    private const string MaybeCreatedHint =
        "  The workspace may have been created all the same; `kyberware workspaces list` shows whether acme exists.";

    [Theory]
    [InlineData("ac")]
    [InlineData("acme!")]
    [InlineData("аcme")]
    [InlineData("")]
    [InlineData(null)]
    public async Task A_text_that_is_not_a_workspace_slug_is_refused_before_any_request(string? slug)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        string typed = slug ?? new string('a', 65);

        int exit = await cli.RunAsync("workspaces", "create", typed);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ \"" + typed + SlugRule], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("ACME")]
    [InlineData("ａｃｍｅ")]
    [InlineData(" acme ")]
    public async Task A_slug_is_folded_as_the_server_folds_it(string typed)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, WorkspaceJson.Acme());

        int exit = await cli.RunAsync("workspaces", "create", typed);

        Assert.Equal(ExitCodes.Success, exit);
        WorkspaceJson.AssertBody("""{"slug":"acme","name":"acme"}""", Assert.Single(cli.RequestsTo(HttpMethod.Post, WorkspaceJson.TenantsPath)));
        bool storedAs = cli.StdoutLines.Contains("· The slug is stored as acme.");
        Assert.Equal(typed.Trim() != "acme", storedAs);
    }

    [Theory]
    [InlineData("7e9f1a2b")]
    [InlineData("admin")]
    [InlineData("api_v1")]
    public async Task Link_slug_rules_do_not_apply_to_workspaces(string slug)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, WorkspaceJson.Workspace(WorkspaceJson.AcmeId, slug, slug));

        int exit = await cli.RunAsync("workspaces", "create", slug, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        WorkspaceJson.AssertBody(
            "{\"slug\":\"" + slug + "\",\"name\":\"" + slug + "\"}",
            Assert.Single(cli.RequestsTo(HttpMethod.Post, WorkspaceJson.TenantsPath)));
    }

    [Fact]
    public async Task The_table_shows_the_workspace_and_how_people_sign_in_to_it()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, WorkspaceJson.Acme());

        int exit = await cli.RunAsync("workspaces", "create", "acme", "--name", "Acme Corp", "--consent-mode", "Full");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest post = Assert.Single(cli.RequestsTo(HttpMethod.Post, WorkspaceJson.TenantsPath));
        WorkspaceJson.AssertBody("""{"slug":"acme","name":"Acme Corp","consent_mode":"full"}""", post);
        WorkspaceJson.AssertFreshKey(post);
        Assert.Equal(
            [
                "✓ Workspace acme created.",
                "Name          Acme Corp",
                "Slug          acme",
                "ID            " + WorkspaceJson.AcmeId,
                "Status        active",
                "Consent mode  full · " + WorkspaceJson.FullMeaning,
                "Created       2026-12-01 09:12",
                NoKeyInfo,
                SignInInfo,
            ],
            cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        Assert.DoesNotContain("OIDC", cli.Stdout, StringComparison.OrdinalIgnoreCase);
        Assert.Single(cli.Requests);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task Without_a_consent_mode_the_server_decides()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerCreated(cli, WorkspaceJson.Acme(consentMode: "aggregate_only"));

        int exit = await cli.RunAsync("workspaces", "create", "acme", "--name", " Acme Corp ");

        Assert.Equal(ExitCodes.Success, exit);
        WorkspaceJson.AssertBody("""{"slug":"acme","name":"Acme Corp"}""", Assert.Single(cli.RequestsTo(HttpMethod.Post, WorkspaceJson.TenantsPath)));
    }

    [Fact]
    public async Task Json_is_the_created_workspace_without_the_table_lines()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject acme = WorkspaceJson.Acme();
        AnswerCreated(cli, acme);

        int exit = await cli.RunAsync("workspaces", "create", "ACME", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.True(JsonNode.DeepEquals(acme, JsonNode.Parse(cli.Stdout)), cli.Stdout);
        Assert.Equal(["✓ Workspace acme created.", "· The slug is stored as acme."], cli.StderrLines);
    }

    [Fact]
    public async Task A_blank_name_is_refused_before_any_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("workspaces", "create", "acme", "--name", " ");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ The workspace name must be 1 to 200 characters."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task An_unknown_consent_mode_is_refused_before_any_request()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("workspaces", "create", "acme", "--consent-mode", "none");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ --consent-mode must be off, aggregate_only or full."], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_taken_slug_says_that_slugs_are_never_used_again()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.Problem(
            cli,
            HttpMethod.Post,
            WorkspaceJson.TenantsPath,
            HttpStatusCode.Conflict,
            "tenant-slug-taken",
            "A tenant with that slug already exists.");

        int exit = await cli.RunAsync("workspaces", "create", "acme");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                "✗ The slug acme is taken: workspace slugs are unique on the server and are never used again, even after a workspace is"
                    + " deleted.",
                "  Choose another slug; `kyberware workspaces list --all` shows the slugs in use.",
            ],
            cli.StderrLines);
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task A_server_in_single_workspace_mode_refuses_a_second_workspace()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.Problem(
            cli,
            HttpMethod.Post,
            WorkspaceJson.TenantsPath,
            HttpStatusCode.Conflict,
            "single-tenant-limit",
            "This instance allows a single tenant.");

        int exit = await cli.RunAsync("workspaces", "create", "acme");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [
                "✗ This server runs in single-workspace mode, which allows only one workspace (deleted ones aside).",
                "  To run several workspaces, set KYBERWARE_INSTANCE_TENANT_ID (Helm: control.config.instanceTenantId) on the server to the"
                    + " id that `kyberware workspace show` prints, and restart the server.",
            ],
            cli.StderrLines);
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task A_caller_that_is_not_the_instance_operator_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.Forbid(cli, HttpMethod.Post, WorkspaceJson.TenantsPath);

        int exit = await cli.RunAsync("workspaces", "create", "acme");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([WorkspaceJson.OperatorRefusal("create workspaces"), WorkspaceJson.WhoamiHint], cli.StderrLines);
        Assert.Single(cli.RequestsTo(HttpMethod.Post, WorkspaceJson.TenantsPath));
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task Field_errors_of_the_server_exit_with_5_without_the_server_detail()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(
            HttpMethod.Post,
            WorkspaceJson.TenantsPath,
            _ => CliHarness.ProblemResponse(
                HttpStatusCode.BadRequest,
                "validation-failed",
                "The tenant cannot be provisioned as described.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["name"] = ["A display name has 1 to 200 characters and no control characters."],
                }));

        int exit = await cli.RunAsync("workspaces", "create", "acme");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Contains("  name: A display name has 1 to 200 characters and no control characters.", cli.StderrLines);
        Assert.DoesNotContain("provisioned", cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task No_answer_after_the_retries_may_have_created_the_workspace()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(
            HttpMethod.Post,
            WorkspaceJson.TenantsPath,
            _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection."));

        int exit = await cli.RunAsync("workspaces", "create", "acme");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.StartsWith("✗ Cannot reach the Kyberware server at ", cli.StderrLines[0], StringComparison.Ordinal);
        Assert.Equal(MaybeCreatedHint, cli.StderrLines[^1]);
        List<CapturedRequest> posts = cli.RequestsTo(HttpMethod.Post, WorkspaceJson.TenantsPath);
        Assert.Equal(3, posts.Count);
        Assert.Single(posts.Select(post => post.Headers["Idempotency-Key"]).Distinct());
    }

    [Fact]
    public async Task Ctrl_c_while_the_workspace_is_created_exits_with_130_and_says_how_to_find_it()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        using CancellationTokenSource interrupt = new();
        cli.Cancellation = interrupt;
        cli.AnswerWith(HttpMethod.Post, WorkspaceJson.TenantsPath, _ =>
        {
            interrupt.Cancel();
            throw new OperationCanceledException(interrupt.Token);
        });

        int exit = await cli.RunAsync("workspaces", "create", "acme");

        Assert.Equal(ExitCodes.Cancelled, exit);
        string[] lines = cli.StderrLines;
        int error = Array.IndexOf(lines, "✗ The command was cancelled.");
        Assert.True(error >= 0, cli.Stderr);
        Assert.Equal(MaybeCreatedHint, lines[error + 1]);
        Assert.Equal(string.Empty, cli.Stdout);
    }

    [Fact]
    public async Task A_create_retried_after_a_503_carries_the_same_key_and_body()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerSequence(
            HttpMethod.Post,
            WorkspaceJson.TenantsPath,
            () => WorkspaceFixtures.StatusResponse(HttpStatusCode.ServiceUnavailable),
            () => CliHarness.JsonResponse(HttpStatusCode.Created, WorkspaceJson.Acme().ToJsonString()));

        int exit = await cli.RunAsync("workspaces", "create", "acme", "--name", "Acme Corp");

        Assert.Equal(ExitCodes.Success, exit);
        List<CapturedRequest> posts = cli.RequestsTo(HttpMethod.Post, WorkspaceJson.TenantsPath);
        Assert.Equal(2, posts.Count);
        Assert.Equal(posts[0].Headers["Idempotency-Key"], posts[1].Headers["Idempotency-Key"]);
        Assert.Equal(posts[0].Body, posts[1].Body);
        WorkspaceJson.AssertFreshKey(posts[0]);
    }

    [Fact]
    public async Task The_operator_refusal_shows_the_refused_request_with_verbose()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.Forbid(cli, HttpMethod.Post, WorkspaceJson.TenantsPath);

        int exit = await cli.RunAsync("workspaces", "create", "acme", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        string[] lines = cli.StderrLines;
        int error = Array.IndexOf(lines, WorkspaceJson.OperatorRefusal("create workspaces"));
        Assert.True(error >= 0, cli.Stderr);
        Assert.StartsWith(
            "  The server answered POST " + WorkspaceJson.TenantsPath + " with HTTP 403",
            lines[error + 1],
            StringComparison.Ordinal);
        Assert.Equal(WorkspaceJson.WhoamiHint, lines[error + 2]);
    }

    private static void AnswerCreated(CliHarness cli, JsonObject workspace) =>
        cli.AnswerWith(
            HttpMethod.Post,
            WorkspaceJson.TenantsPath,
            _ => CliHarness.JsonResponse(HttpStatusCode.Created, workspace.ToJsonString()));
}
