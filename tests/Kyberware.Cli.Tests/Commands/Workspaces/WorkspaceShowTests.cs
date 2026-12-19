using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Infrastructure;

namespace Kyberware.Cli.Tests.Commands.Workspaces;

public sealed class WorkspaceShowTests
{
    private const string ReadWorkspaceError = "✗ This API key may not read the workspace: that needs a key with the tenants:read scope.";

    [Fact]
    public async Task The_detail_block_shows_name_slug_whole_id_status_consent_mode_and_creation_in_the_local_zone()
    {
        using CliHarness cli = new() { LocalTimeZone = FixedTimeProvider.CentralTestZone() };
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme(consentMode: "aggregate_only"));

        int exit = await cli.RunAsync("workspace", "show");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "Name          Acme Corp",
                "Slug          acme",
                "ID            " + WorkspaceJson.AcmeId,
                "Status        active",
                "Consent mode  aggregate_only · " + WorkspaceJson.AggregateMeaning,
                "Created       2026-12-01 10:12",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        Assert.Single(cli.Requests);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, WorkspaceJson.OwnPath));
        WorkspaceJson.AssertOnlyReads(cli);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Theory]
    [InlineData("off", "off · " + WorkspaceJson.OffMeaning)]
    [InlineData("aggregate_only", "aggregate_only · " + WorkspaceJson.AggregateMeaning)]
    [InlineData("full", "full · " + WorkspaceJson.FullMeaning)]
    [InlineData("strict", "strict")]
    public async Task Each_consent_mode_is_shown_with_its_meaning_and_an_unknown_one_as_sent(string mode, string shown)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme(consentMode: mode));

        int exit = await cli.RunAsync("workspace", "show");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(shown, cli.DetailValue("Consent mode"));
    }

    [Fact]
    public async Task Json_is_the_wire_document()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        JsonObject acme = WorkspaceJson.Acme();
        WorkspaceJson.AnswerOwn(cli, acme);

        int exit = await cli.RunAsync("workspace", "show", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.True(JsonNode.DeepEquals(acme, JsonNode.Parse(cli.Stdout)), cli.Stdout);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Yaml_carries_the_wire_members()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme());

        int exit = await cli.RunAsync("workspace", "show", "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("slug: acme", cli.StdoutLines);
        Assert.Contains("consent_mode: full", cli.StdoutLines);
    }

    [Fact]
    public async Task Csv_is_a_header_and_one_row()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme());

        int exit = await cli.RunAsync("workspace", "show", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "id,slug,name,status,consent_mode,created_at",
                WorkspaceJson.AcmeId + ",acme,Acme Corp,active,full,2026-12-01T09:12:00.0000000+00:00",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task A_hostile_name_is_shown_with_its_override_marked_and_its_markup_as_text()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.AnswerOwn(cli, WorkspaceJson.Acme(name: WorkspaceJson.HostileName));

        int exit = await cli.RunAsync("workspace", "show");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(WorkspaceJson.HostileNameShown, cli.DetailValue("Name"));
        Assert.DoesNotContain("‮", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_that_may_not_read_the_workspace_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.OwnPath);

        int exit = await cli.RunAsync("workspace", "show", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        string[] lines = cli.StderrLines;
        int error = Array.IndexOf(lines, ReadWorkspaceError);
        Assert.True(error >= 0, cli.Stderr);
        Assert.StartsWith("  The server answered GET " + WorkspaceJson.OwnPath + " with HTTP 403", lines[error + 1], StringComparison.Ordinal);
        Assert.Equal(WorkspaceJson.WhoamiHint, lines[error + 2]);
        Assert.Equal(string.Empty, cli.Stdout);
    }

    [Fact]
    public async Task The_refusal_speaks_of_the_workspace_and_names_only_the_scope()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.Forbid(cli, HttpMethod.Get, WorkspaceJson.OwnPath);

        int exit = await cli.RunAsync("workspace", "show");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal([ReadWorkspaceError, WorkspaceJson.WhoamiHint], cli.StderrLines);
        WorkspaceJson.AssertNoTenantWord(cli);
    }

    [Fact]
    public async Task A_workspace_the_server_no_longer_has_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceJson.Problem(cli, HttpMethod.Get, WorkspaceJson.OwnPath, HttpStatusCode.NotFound, "not-found", "The tenant no longer exists.");

        int exit = await cli.RunAsync("workspace", "show");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            ["✗ The server no longer has the workspace of this key.", "  Check the sign-in with `kyberware whoami`."],
            cli.StderrLines);
        WorkspaceJson.AssertNoTenantWord(cli);
    }
}
