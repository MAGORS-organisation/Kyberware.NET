using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Apps.SdkKeys;

public sealed class SdkKeyCreateTests
{
    private const string Note =
        "· Put it in the Kyberware SDK configuration of the app. It can only call the SDK endpoints (install and link resolution,"
        + " events, login hints); it cannot read or change the workspace, so it may ship inside the app.";

    private const string CopyWarning = "! Copy the key now: Kyberware shows it only this once and keeps only a hash of it.";

    private static readonly string KeysPath = WorkspaceFixtures.SdkKeysPath();

    [Fact]
    public async Task The_secret_is_shown_once_on_a_line_of_its_own()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        AnswerCreated(cli);

        int exit = await cli.RunAsync("apps", "sdk-keys", "create", "com.example.shop");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest post = Assert.Single(cli.RequestsTo(HttpMethod.Post, KeysPath));
        Assert.Null(post.Body);
        AppTestData.AssertFreshKey(post);
        Assert.Equal(
            ["✓ SDK key created for iOS · com.example.shop.", "  Key  " + WorkspaceFixtures.SdkSecret, Note],
            cli.StdoutLines);
        Assert.Equal([CopyWarning], cli.StderrLines);
        cli.AssertSecretShownOnce(WorkspaceFixtures.SdkSecret);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task Verbose_output_does_not_repeat_the_secret()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        AnswerCreated(cli);

        int exit = await cli.RunAsync("apps", "sdk-keys", "create", "com.example.shop", "--verbose");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.NotEmpty(cli.StderrLines);
        cli.AssertSecretShownOnce(WorkspaceFixtures.SdkSecret);
    }

    [Fact]
    public async Task Json_carries_the_secret_in_the_document_only()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        AnswerCreated(cli);

        int exit = await cli.RunAsync("apps", "sdk-keys", "create", "com.example.shop", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonNode created = JsonNode.Parse(cli.Stdout)!;
        Assert.Equal(WorkspaceFixtures.SdkSecret, created["secret"]!.GetValue<string>());
        Assert.Equal(WorkspaceFixtures.SdkPrefix, created["prefix"]!.GetValue<string>());
        Assert.Equal(WorkspaceFixtures.IosAppId, created["app_id"]!.GetValue<string>());
        Assert.Equal(["✓ SDK key created for iOS · com.example.shop.", Note], cli.StderrLines);
        cli.AssertSecretShownOnce(WorkspaceFixtures.SdkSecret);
    }

    [Fact]
    public async Task Csv_carries_the_secret_in_the_last_column()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        AnswerCreated(cli);

        int exit = await cli.RunAsync("apps", "sdk-keys", "create", "com.example.shop", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        string[] expected =
        [
            "id,app_id,prefix,created_at,secret",
            WorkspaceFixtures.SdkKeyId + "," + WorkspaceFixtures.IosAppId + ",SdKy1234,2026-12-01T12:00:00.0000000+00:00,"
                + WorkspaceFixtures.SdkSecret,
        ];
        Assert.Equal(expected, cli.StdoutLines);
        cli.AssertSecretShownOnce(WorkspaceFixtures.SdkSecret);
    }

    [Fact]
    public async Task A_lost_secret_names_the_command_that_revokes_the_key()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        cli.AnswerWith(
            HttpMethod.Post,
            KeysPath,
            _ => WorkspaceFixtures.LostSecretResponse(WorkspaceFixtures.SdkKeyId, WorkspaceFixtures.SdkPrefix));

        int exit = await cli.RunAsync("apps", "sdk-keys", "create", "com.example.shop");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ The SDK key was created, but the answer that carried its secret was lost on the way, and the server shows a secret"
                    + " only once. Its prefix is SdKy1234.",
                "  Revoke it with `kyberware apps sdk-keys revoke com.example.shop SdKy1234` and create a new one.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_request_without_an_answer_says_how_to_find_a_key_that_may_exist()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AppTestData.AnswerApp(cli, WorkspaceFixtures.IosAppObject());
        cli.AnswerWith(HttpMethod.Post, KeysPath, _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection."));

        int exit = await cli.RunAsync("apps", "sdk-keys", "create", WorkspaceFixtures.IosAppId);

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.StartsWith("✗ Cannot reach the Kyberware server at ", cli.StderrLines[0], StringComparison.Ordinal);
        Assert.Equal(
            "  A key may have been created without its secret reaching you; `kyberware apps sdk-keys list ios:com.example.shop` shows it,"
                + " and `kyberware apps sdk-keys revoke ios:com.example.shop <prefix>` removes it.",
            cli.StderrLines[^1]);
        List<CapturedRequest> posts = cli.RequestsTo(HttpMethod.Post, KeysPath);
        Assert.Equal(3, posts.Count);
        Assert.Single(posts.Select(request => request.Headers["Idempotency-Key"]).Distinct());
    }

    [Fact]
    public async Task A_key_that_may_not_change_apps_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        AppTestData.Forbid(cli, HttpMethod.Post, KeysPath);

        int exit = await cli.RunAsync("apps", "sdk-keys", "create", "com.example.shop", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AppTestData.AssertRefused(cli, AppTestData.ChangeAppsError, "POST " + KeysPath);
    }

    [Fact]
    public async Task A_key_that_may_not_read_apps_is_refused_with_the_change_message()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AppTestData.Forbid(cli, HttpMethod.Get, WorkspaceFixtures.AppsPath);

        int exit = await cli.RunAsync("apps", "sdk-keys", "create", "com.example.shop");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AppTestData.AssertRefused(cli, AppTestData.ChangeAppsError);
        AppTestData.AssertOnlyReads(cli);
    }

    private static void AnswerCreated(CliHarness cli) =>
        cli.Answer(HttpMethod.Post, KeysPath, HttpStatusCode.Created, WorkspaceFixtures.SdkKeyCreatedObject().ToJsonString());
}
