using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Apps;

public sealed class AppRemoveTests
{
    private const string Consequences =
        "(this deletes its SDK keys and the installs and attributions recorded for it, and unpairs its domains; this cannot be undone)";

    private const string Question = "Type com.example.shop to remove the iOS app com.example.shop " + Consequences + ":";

    private static readonly string IosPath = WorkspaceFixtures.AppPath();

    [Fact]
    public async Task Typing_the_bundle_id_removes_the_app()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        cli.Answer(HttpMethod.Delete, IosPath, HttpStatusCode.NoContent, string.Empty);
        cli.Prompt.Answers.Enqueue(" COM.example.shop ");

        int exit = await cli.RunAsync("apps", "remove", "com.example.shop");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([Question], cli.Prompt.Questions.ToArray());
        CapturedRequest delete = Assert.Single(cli.RequestsTo(HttpMethod.Delete, IosPath));
        Assert.Null(delete.Body);
        AppTestData.AssertFreshKey(delete);
        Assert.Equal(["✓ App com.example.shop removed."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Another_answer_keeps_the_app()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, AppTestData.BothPlatforms());
        cli.Prompt.Answers.Enqueue("com.example");

        int exit = await cli.RunAsync("apps", "remove", "ios:com.example.shop");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, IosPath));
        Assert.Equal(["· App ios:com.example.shop was kept."], cli.StdoutLines);
    }

    [Fact]
    public async Task A_bundle_id_that_cannot_be_typed_is_shown_revealed_and_the_id_is_asked_for()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        string path = WorkspaceFixtures.AppPath(WorkspaceFixtures.InjectionAppId);
        AppTestData.AnswerApp(cli, WorkspaceFixtures.InjectionAppObject(), WorkspaceFixtures.InjectionAppId);
        cli.Answer(HttpMethod.Delete, path, HttpStatusCode.NoContent, string.Empty);
        cli.Prompt.Answers.Enqueue(WorkspaceFixtures.InjectionAppId);

        int exit = await cli.RunAsync("apps", "remove", WorkspaceFixtures.InjectionAppId);

        Assert.Equal(ExitCodes.Success, exit);
        string question = Assert.Single(cli.Prompt.Questions);
        Assert.Equal(
            "Type " + WorkspaceFixtures.InjectionAppId + " to remove the iOS app \"" + WorkspaceFixtures.InjectionBundleRevealed
                + "\", whose bundle id cannot be typed " + Consequences + ":",
            question);
        Assert.DoesNotContain("\u202E", question, StringComparison.Ordinal);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, path));
        Assert.Equal(["✓ App " + WorkspaceFixtures.InjectionAppId + " removed."], cli.StdoutLines);
    }

    [Fact]
    public async Task A_kept_app_is_reported_as_not_removed_for_scripts()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        cli.Prompt.Answers.Enqueue("no");

        int exit = await cli.RunAsync("apps", "remove", "com.example.shop", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, IosPath));
        Assert.Equal(
            "{\"id\":\"" + WorkspaceFixtures.IosAppId + "\",\"platform\":\"ios\",\"bundle_id\":\"com.example.shop\",\"removed\":false}",
            JsonNode.Parse(cli.Stdout)!.ToJsonString());
        Assert.Equal(["· App com.example.shop was kept."], cli.StderrLines);
    }

    [Fact]
    public async Task Yes_removes_without_asking_and_reports_it_for_scripts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        cli.Answer(HttpMethod.Delete, IosPath, HttpStatusCode.NoContent, string.Empty);

        int exit = await cli.RunAsync("apps", "remove", "com.example.shop", "--yes", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, IosPath));
        Assert.Equal(["id,platform,bundle_id,removed", WorkspaceFixtures.IosAppId + ",ios,com.example.shop,true"], cli.StdoutLines);
        Assert.Equal(["✓ App com.example.shop removed."], cli.StderrLines);
    }

    [Fact]
    public async Task Without_a_terminal_yes_is_required()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());

        int exit = await cli.RunAsync("apps", "remove", "com.example.shop");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ Removing app iOS · com.example.shop needs a confirmation, and there is no terminal to ask in.",
                "  Add --yes to remove it without asking.",
            ],
            cli.StderrLines);
        AppTestData.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_key_that_may_not_change_apps_is_refused_when_it_removes()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        AppTestData.Forbid(cli, HttpMethod.Delete, IosPath);

        int exit = await cli.RunAsync("apps", "remove", "com.example.shop", "--yes", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AppTestData.AssertRefused(cli, AppTestData.ChangeAppsError, "DELETE " + IosPath);
    }

    [Fact]
    public async Task A_key_that_may_not_read_apps_is_refused_with_the_change_message()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AppTestData.Forbid(cli, HttpMethod.Get, WorkspaceFixtures.AppsPath);

        int exit = await cli.RunAsync("apps", "remove", "com.example.shop", "--yes");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AppTestData.AssertRefused(cli, AppTestData.ChangeAppsError);
        AppTestData.AssertOnlyReads(cli);
    }
}
