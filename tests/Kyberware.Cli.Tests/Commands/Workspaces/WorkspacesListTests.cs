using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Workspaces;
using Kyberware.Cli.Tests.Infrastructure;

namespace Kyberware.Cli.Tests.Commands.Workspaces;

public sealed class WorkspacesListTests
{
    private const string CapWarning = "! The server lists at most 500 workspaces, oldest first, so newer ones may be missing.";

    [Fact]
    public async Task The_table_lists_the_workspaces_oldest_first_and_marks_the_current_one()
    {
        using CliHarness cli = new() { LocalTimeZone = FixedTimeProvider.CentralTestZone() };
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme(), WorkspaceJson.OldShop());
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Default());

        int exit = await cli.RunAsync("workspaces", "list");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(5, lines.Length);
        Assert.Equal(["Slug", "Name", "Status", "Consent mode", "Created", "ID"], WorkspaceJson.Cells(lines[0]));
        Assert.Equal(
            ["default (current)", "Default", "active", "aggregate_only", "2026-11-30 11:00", "567890ab"],
            WorkspaceJson.Cells(lines[1]));
        Assert.Equal(["acme", "Acme Corp", "active", "full", "2026-12-01 10:12", "0a31c9d2"], WorkspaceJson.Cells(lines[2]));
        Assert.Equal(["old-shop", "Old Shop", "suspended", "off", "2026-12-02 16:40", "7e9f1a2b"], WorkspaceJson.Cells(lines[3]));
        Assert.Equal("· 3 workspaces · new one: kyberware workspaces create <slug> · for scripts: --json", lines[4]);
        Assert.Empty(cli.StderrLines);

        Assert.Equal([WorkspaceJson.TenantsPath, WorkspaceJson.OwnPath], cli.Requests.Select(request => request.Uri.AbsolutePath).ToArray());
        Assert.False(WorkspaceJson.IncludesDeleted(cli.Requests[0].Uri));
        WorkspaceJson.AssertOnlyReads(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task All_asks_for_the_deleted_workspaces_and_shows_them()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerLists(cli, [WorkspaceJson.Default(), WorkspaceJson.Closed()], [WorkspaceJson.Default()]);

        int exit = await cli.RunAsync("workspaces", "list", "--all");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.True(WorkspaceJson.IncludesDeleted(WorkspaceJson.ListRequests(cli).Single().Uri));
        Assert.Equal(["closed-shop", "Closed Shop", "deleted", "off", "2026-12-01 09:12", "0000c105"], WorkspaceJson.Cells(cli.StdoutLines[2]));
        Assert.Equal("· 2 workspaces · new one: kyberware workspaces create <slug> · for scripts: --json", cli.StdoutLines[^1]);
    }

    [Fact]
    public async Task Ids_of_the_same_minute_have_different_short_ids()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(
            cli,
            WorkspaceJson.Acme(),
            WorkspaceJson.Workspace(WorkspaceJson.AcmeTwinId, "acme-eu", "Acme EU"));

        int exit = await cli.RunAsync("workspaces", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("0a31c9d2", WorkspaceJson.Cells(cli.StdoutLines[1])[^1]);
        Assert.Equal("11112222", WorkspaceJson.Cells(cli.StdoutLines[2])[^1]);
        Assert.Equal("acme", WorkspaceJson.Cells(cli.StdoutLines[1])[0]);
    }

    [Fact]
    public async Task One_workspace_is_counted_in_the_singular()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default());

        int exit = await cli.RunAsync("workspaces", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("· 1 workspace · new one: kyberware workspaces create <slug> · for scripts: --json", cli.StdoutLines[^1]);
    }

    [Fact]
    public void The_footer_counts_with_thousands_separators()
    {
        Assert.Equal("1,204 workspaces · new one: kyberware workspaces create <slug> · for scripts: --json", WorkspacesListCommand.Footer(1204));
        Assert.Equal("1 workspace · new one: kyberware workspaces create <slug> · for scripts: --json", WorkspacesListCommand.Footer(1));
    }

    [Fact]
    public async Task An_empty_list_says_how_to_create_a_workspace()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli);

        int exit = await cli.RunAsync("workspaces", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["· There are no workspaces yet. Create one with `kyberware workspaces create <slug>`."], cli.StdoutLines);
    }

    [Fact]
    public async Task Json_is_the_wire_list_without_a_mark_or_a_read_of_the_own_workspace()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject[] workspaces = [WorkspaceJson.Default(), WorkspaceJson.Acme()];
        WorkspaceJson.AnswerList(cli, workspaces);
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Default());

        int exit = await cli.RunAsync("workspaces", "list", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.True(JsonNode.DeepEquals(new JsonArray([.. workspaces.Select(item => item.DeepClone())]), JsonNode.Parse(cli.Stdout)), cli.Stdout);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WorkspaceJson.OwnPath));
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Yaml_carries_the_wire_members_without_a_mark()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme());
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Default());

        int exit = await cli.RunAsync("workspaces", "list", "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("slug: default", cli.Stdout, StringComparison.Ordinal);
        Assert.Contains("consent_mode: full", cli.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(WorkspaceColumns.Current, cli.Stdout, StringComparison.Ordinal);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WorkspaceJson.OwnPath));
    }

    [Fact]
    public async Task An_empty_table_reads_no_own_workspace()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli);
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Default());

        int exit = await cli.RunAsync("workspaces", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([WorkspaceJson.TenantsPath], cli.Requests.Select(request => request.Uri.AbsolutePath).ToArray());
    }

    [Fact]
    public async Task Csv_has_the_wire_columns_without_a_mark()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.OldShop());
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Default());

        int exit = await cli.RunAsync("workspaces", "list", "--all", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "id,slug,name,status,consent_mode,created_at",
                WorkspaceJson.DefaultId + ",default,Default,active,aggregate_only,2026-11-30T10:00:00.0000000+00:00",
                WorkspaceJson.OldShopId + ",old-shop,Old Shop,suspended,off,2026-12-02T15:40:00.0000000+00:00",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WorkspaceJson.OwnPath));
    }

    [Fact]
    public async Task A_list_at_the_cap_warns_in_the_table()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Many(500));

        int exit = await cli.RunAsync("workspaces", "list");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([CapWarning], cli.StderrLines);
        Assert.Equal("· 500 workspaces · new one: kyberware workspaces create <slug> · for scripts: --json", cli.StdoutLines[^1]);
    }

    [Fact]
    public async Task A_list_at_the_cap_warns_in_json_too()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Many(500));

        int exit = await cli.RunAsync("workspaces", "list", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([CapWarning], cli.StderrLines);
        Assert.Equal(500, JsonNode.Parse(cli.Stdout)!.AsArray().Count);
    }

    [Fact]
    public async Task A_caller_that_is_not_the_instance_operator_is_pointed_to_workspace_show()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.TenantsPath);
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Default());

        int exit = await cli.RunAsync("workspaces", "list");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(
            [
                WorkspaceJson.OperatorRefusal("list workspaces"),
                "  `kyberware workspace show` shows your own workspace. `kyberware whoami` shows the key in use.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, WorkspaceJson.OwnPath));
        Assert.Equal(string.Empty, cli.Stdout);
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task The_refusal_shows_the_refused_request_with_verbose()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.TenantsPath);

        int exit = await cli.RunAsync("workspaces", "list", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        string[] lines = cli.StderrLines;
        int error = Array.IndexOf(lines, WorkspaceJson.OperatorRefusal("list workspaces"));
        Assert.True(error >= 0, cli.Stderr);
        Assert.StartsWith("  The server answered GET " + WorkspaceJson.TenantsPath + " with HTTP 403", lines[error + 1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_that_may_not_read_its_own_workspace_gets_no_mark()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerList(cli, WorkspaceJson.Default(), WorkspaceJson.Acme());
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.OwnPath);

        int exit = await cli.RunAsync("workspaces", "list", "--verbose");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("default", WorkspaceJson.Cells(cli.StdoutLines[1])[0]);
        Assert.DoesNotContain(WorkspaceColumns.Current, cli.Stdout, StringComparison.Ordinal);
        Assert.Contains("Could not read the workspace of this key, so none is marked as current.", cli.StderrLines);
    }

    [Fact]
    public async Task A_rate_limited_list_is_read_again()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerSequence(
            HttpMethod.Get,
            WorkspaceJson.TenantsPath,
            () => CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromSeconds(2)),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, WorkspaceJson.List(WorkspaceJson.Default())));

        int exit = await cli.RunAsync("workspaces", "list", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(2, WorkspaceJson.ListRequests(cli).Count);
        Assert.Contains(TimeSpan.FromSeconds(2), cli.Delays);
    }
}
