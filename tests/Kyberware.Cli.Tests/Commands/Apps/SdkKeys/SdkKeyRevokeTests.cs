using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Apps.SdkKeys;

public sealed class SdkKeyRevokeTests
{
    private const string Question =
        "Type SdKy1234 to revoke SDK key SdKy1234 of iOS · com.example.shop (apps that ship it can no longer use the Kyberware SDK"
        + " endpoints; this cannot be undone):";

    private const string WholeKeyWarning =
        "! Name keys by their prefix (SdKy1234): a whole key on a command line can end up in the shell history.";

    private const string HistoryWarning = "! The whole key is now in your shell history; if it still works anywhere, revoke it there.";

    private static readonly string KeysPath = WorkspaceFixtures.SdkKeysPath();

    private static readonly string KeyPath = WorkspaceFixtures.SdkKeyPath();

    [Fact]
    public async Task Typing_the_prefix_revokes_the_key_without_a_further_note()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerAppAndKeys(cli);
        AnswerRevoked(cli);
        cli.Prompt.Answers.Enqueue("SdKy1234");

        int exit = await cli.RunAsync("apps", "sdk-keys", "revoke", "com.example.shop", "SdKy1234");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([Question], cli.Prompt.Questions.ToArray());
        CapturedRequest delete = Assert.Single(cli.RequestsTo(HttpMethod.Delete, KeyPath));
        Assert.Null(delete.Body);
        AppTestData.AssertFreshKey(delete);
        Assert.Equal(["✓ SDK key SdKy1234 of com.example.shop revoked."], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_key_can_be_named_by_its_id()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerAppAndKeys(cli);
        AnswerRevoked(cli);

        int exit = await cli.RunAsync("apps", "sdk-keys", "revoke", "com.example.shop", WorkspaceFixtures.SdkKeyId, "--yes", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, KeyPath));
        Assert.Equal(
            "{\"id\":\"" + WorkspaceFixtures.SdkKeyId + "\",\"app_id\":\"" + WorkspaceFixtures.IosAppId
                + "\",\"prefix\":\"SdKy1234\",\"revoked\":true}",
            JsonNode.Parse(cli.Stdout)!.ToJsonString());
        Assert.Equal(["✓ SDK key SdKy1234 of com.example.shop revoked."], cli.StderrLines);
    }

    [Fact]
    public async Task A_whole_key_is_used_as_its_prefix_with_a_warning()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerAppAndKeys(cli);
        AnswerRevoked(cli);

        int exit = await cli.RunAsync("apps", "sdk-keys", "revoke", "com.example.shop", WorkspaceFixtures.SdkSecret, "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, KeyPath));
        Assert.Equal([WholeKeyWarning], cli.StderrLines);
        Assert.Equal(["✓ SDK key SdKy1234 of com.example.shop revoked."], cli.StdoutLines);
        Assert.DoesNotContain(WorkspaceFixtures.SdkSecretPart, cli.Stdout + cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_whole_key_that_is_kept_is_followed_by_the_history_warning()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerAppAndKeys(cli);
        cli.Prompt.Answers.Enqueue("no");

        int exit = await cli.RunAsync("apps", "sdk-keys", "revoke", "com.example.shop", WorkspaceFixtures.SdkSecret);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, KeyPath));
        Assert.Equal([WholeKeyWarning, HistoryWarning], cli.StderrLines);
        Assert.Equal(["· SDK key SdKy1234 was kept."], cli.StdoutLines);
        Assert.DoesNotContain(WorkspaceFixtures.SdkSecretPart, cli.Stdout + cli.Stderr + string.Join("\n", cli.Prompt.Questions), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_whole_key_that_is_not_found_gets_the_history_warning_before_the_error()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerAppAndKeys(cli, WorkspaceFixtures.RevokedSdkKeyObject());

        int exit = await cli.RunAsync("apps", "sdk-keys", "revoke", "com.example.shop", WorkspaceFixtures.SdkSecret, "--yes");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            [
                WholeKeyWarning,
                HistoryWarning,
                "✗ App com.example.shop has no SDK key SdKy1234.",
                "  `kyberware apps sdk-keys list com.example.shop` shows its keys.",
            ],
            cli.StderrLines);
        AppTestData.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_whole_key_refused_by_the_server_gets_the_history_warning_before_the_error()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerAppAndKeys(cli);
        AppTestData.Forbid(cli, HttpMethod.Delete, KeyPath);

        int exit = await cli.RunAsync("apps", "sdk-keys", "revoke", "com.example.shop", WorkspaceFixtures.SdkSecret, "--yes");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(WholeKeyWarning, cli.StderrLines[0]);
        Assert.Equal(HistoryWarning, cli.StderrLines[1]);
        Assert.Equal(AppTestData.ChangeAppsError, cli.StderrLines[2]);
    }

    [Fact]
    public async Task Part_of_a_key_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerAppAndKeys(cli);

        int exit = await cli.RunAsync("apps", "sdk-keys", "revoke", "com.example.shop", "kybsdk_SdKy1234_sDkSeCrEt0123456789sDkSe", "--yes");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ This looks like part of a key, not a whole key or a prefix.",
                "  Name the key by its prefix; `kyberware apps sdk-keys list com.example.shop` shows the prefixes.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, KeysPath));
        Assert.DoesNotContain("sDkSeCrEt", cli.Stdout + cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_key_is_not_found()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerAppAndKeys(cli);

        int exit = await cli.RunAsync("apps", "sdk-keys", "revoke", "com.example.shop", "NoSuch12", "--yes");

        Assert.Equal(ExitCodes.NotFound, exit);
        Assert.Equal(
            [
                "✗ App com.example.shop has no SDK key NoSuch12.",
                "  `kyberware apps sdk-keys list com.example.shop` shows its keys.",
            ],
            cli.StderrLines);
        AppTestData.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_key_that_is_already_revoked_is_left_alone()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerAppAndKeys(cli);

        int exit = await cli.RunAsync("apps", "sdk-keys", "revoke", "com.example.shop", "SdKy5678");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
        AppTestData.AssertOnlyReads(cli);
        Assert.Equal(["· SDK key SdKy5678 of com.example.shop is already revoked."], cli.StdoutLines);
    }

    [Fact]
    public async Task A_key_that_is_already_revoked_is_reported_as_revoked_for_scripts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerAppAndKeys(cli);

        int exit = await cli.RunAsync("apps", "sdk-keys", "revoke", "com.example.shop", WorkspaceFixtures.OtherSdkKeyId, "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["id,app_id,prefix,revoked", WorkspaceFixtures.OtherSdkKeyId + "," + WorkspaceFixtures.IosAppId + ",SdKy5678,true"],
            cli.StdoutLines);
        Assert.Equal(["· SDK key SdKy5678 of com.example.shop is already revoked."], cli.StderrLines);
        AppTestData.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_kept_key_is_reported_as_not_revoked_for_scripts()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        AnswerAppAndKeys(cli);
        cli.Prompt.Answers.Enqueue("SdKy");

        int exit = await cli.RunAsync("apps", "sdk-keys", "revoke", "com.example.shop", "SdKy1234", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, KeyPath));
        Assert.False(JsonNode.Parse(cli.Stdout)!["revoked"]!.GetValue<bool>());
        Assert.Equal(["· SDK key SdKy1234 was kept."], cli.StderrLines);
    }

    [Fact]
    public async Task Without_a_terminal_yes_is_required()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerAppAndKeys(cli);

        int exit = await cli.RunAsync("apps", "sdk-keys", "revoke", "com.example.shop", "SdKy1234");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ Revoking SDK key SdKy1234 needs a confirmation, and there is no terminal to ask in.",
                "  Add --yes to revoke it without asking.",
            ],
            cli.StderrLines);
        AppTestData.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_key_that_may_not_change_apps_is_refused_when_the_keys_are_read()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        AppTestData.Forbid(cli, HttpMethod.Get, KeysPath);

        int exit = await cli.RunAsync("apps", "sdk-keys", "revoke", "com.example.shop", "SdKy1234", "--yes", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AppTestData.AssertRefused(cli, AppTestData.ChangeAppsError, "GET " + KeysPath);
        AppTestData.AssertOnlyReads(cli);
    }

    [Fact]
    public async Task A_key_that_may_not_change_apps_is_refused_when_it_revokes()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AnswerAppAndKeys(cli);
        AppTestData.Forbid(cli, HttpMethod.Delete, KeyPath);

        int exit = await cli.RunAsync("apps", "sdk-keys", "revoke", "com.example.shop", "SdKy1234", "--yes", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AppTestData.AssertRefused(cli, AppTestData.ChangeAppsError, "DELETE " + KeyPath);
    }

    [Fact]
    public async Task A_key_that_may_not_read_apps_is_refused_with_the_change_message()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AppTestData.Forbid(cli, HttpMethod.Get, WorkspaceFixtures.AppsPath);

        int exit = await cli.RunAsync("apps", "sdk-keys", "revoke", "com.example.shop", "SdKy1234", "--yes");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        AppTestData.AssertRefused(cli, AppTestData.ChangeAppsError);
        Assert.Single(cli.Requests);
    }

    private static void AnswerAppAndKeys(CliHarness cli, params JsonObject[] keys)
    {
        WorkspaceFixtures.AnswerApps(cli, WorkspaceFixtures.IosAppObject());
        JsonObject[] listed = keys.Length > 0 ? keys : [WorkspaceFixtures.SdkKeyObject(), WorkspaceFixtures.RevokedSdkKeyObject()];
        cli.Answer(HttpMethod.Get, KeysPath, HttpStatusCode.OK, WorkspaceFixtures.SdkKeys(listed));
    }

    private static void AnswerRevoked(CliHarness cli) =>
        cli.Answer(HttpMethod.Delete, KeyPath, HttpStatusCode.NoContent, string.Empty);
}
