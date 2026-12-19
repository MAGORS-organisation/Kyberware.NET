using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

using static Kyberware.Cli.Tests.Commands.Setup.SetupWorkspace;

namespace Kyberware.Cli.Tests.Commands.Setup;

/// <summary>Step 5 of <c>kyberware setup</c>, the optional SDK key: offered per app, its secret shown once.</summary>
public sealed class SetupSdkStepTests
{
    private const string SdkNote =
        "· Put it in the Kyberware SDK configuration of the app. It can only call the SDK endpoints (install and link resolution,"
        + " events, login hints); it cannot read or change the workspace, so it may ship inside the app.";

    private const string CopyWarning = "! Copy the key now: Kyberware shows it only this once and keeps only a hash of it.";

    [Fact]
    public async Task A_new_sdk_key_shows_its_secret_once_and_the_checklist_counts_it()
    {
        using SetupWorkspace workspace = await StartWithAppsAsync(WorkspaceFixtures.IosAppObject());
        workspace.Confirm(true);

        int exit = await workspace.RunAsync("--verbose");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([IosSdkKeyQuestion], workspace.Questions);
        Assert.Equal(
            [
                .. Intro,
                DomainDone,
                DnsDone,
                AppDone,
                LinkDone,
                "✓ SDK key created for iOS · com.example.shop.",
                "  Key  " + WorkspaceFixtures.SdkSecret,
                SdkNote,
                string.Empty,
                "Setup  5 of 5 done",
            ],
            workspace.Cli.StdoutLines[..12]);
        Assert.Contains("  ✓ SDK key      SdKy1234 for iOS · com.example.shop", workspace.Cli.StdoutLines);
        Assert.Contains(CopyWarning, workspace.Cli.StderrLines);
        workspace.Cli.AssertSecretShownOnce(WorkspaceFixtures.SdkSecret);

        CapturedRequest post = Assert.Single(workspace.Writes());
        Assert.Equal(HttpMethod.Post, post.Method);
        Assert.Equal(WorkspaceFixtures.SdkKeysPath(), post.Uri.AbsolutePath);
        Assert.Null(post.Body);
        workspace.AssertKeys();
    }

    [Fact]
    public async Task A_key_is_offered_for_every_app_in_list_order_and_only_the_accepted_ones_are_created()
    {
        using SetupWorkspace workspace = await StartWithAppsAsync(WorkspaceFixtures.AndroidAppObject(), WorkspaceFixtures.IosAppObject());
        workspace.Confirm(false, true);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([AndroidSdkKeyQuestion, IosSdkKeyQuestion], workspace.Questions);
        CapturedRequest post = Assert.Single(workspace.Writes());
        Assert.Equal(WorkspaceFixtures.SdkKeysPath(WorkspaceFixtures.IosAppId), post.Uri.AbsolutePath);
        workspace.Cli.AssertSecretShownOnce(WorkspaceFixtures.SdkSecret);
    }

    [Fact]
    public async Task A_workspace_without_an_app_gets_no_sdk_key_question()
    {
        using SetupWorkspace workspace = await StartWithAppsAsync();
        workspace.Confirm(false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([AddAppQuestion], workspace.Questions);
        Assert.Contains("  · SDK key      optional · after the app", workspace.Cli.StdoutLines);
        Assert.Empty(workspace.Writes());
    }

    [Fact]
    public async Task A_refused_sdk_key_stops_with_exit_4()
    {
        using SetupWorkspace workspace = await StartWithAppsAsync(WorkspaceFixtures.IosAppObject());
        workspace.Forbid(HttpMethod.Post, WorkspaceFixtures.SdkKeysPath());
        workspace.Confirm(true);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(
            [
                "✗ This API key may not change apps or their SDK keys: that needs an admin or owner key with the apps:read and"
                    + " apps:write scopes.",
                WhoamiHint,
            ],
            workspace.Cli.StderrLines);
        Assert.Single(workspace.Writes());
    }

    [Fact]
    public async Task A_lost_secret_stops_with_exit_1_and_the_command_that_revokes_the_key()
    {
        using SetupWorkspace workspace = await StartWithAppsAsync(WorkspaceFixtures.IosAppObject());
        workspace.Cli.AnswerWith(
            HttpMethod.Post,
            WorkspaceFixtures.SdkKeysPath(),
            _ => WorkspaceFixtures.LostSecretResponse(WorkspaceFixtures.SdkKeyId, WorkspaceFixtures.SdkPrefix));
        workspace.Confirm(true);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Equal(
            [
                "✗ The SDK key was created, but the answer that carried its secret was lost on the way, and the server shows a secret"
                    + " only once. Its prefix is SdKy1234.",
                "  Revoke it with `kyberware apps sdk-keys revoke com.example.shop SdKy1234` and create a new one.",
            ],
            workspace.Cli.StderrLines);
        Assert.DoesNotContain(WorkspaceFixtures.SdkSecret, workspace.Cli.Stdout, StringComparison.Ordinal);
    }

    /// <summary>
    /// A workspace with the fixture domain, active and checked, the fixture link and the given apps, none
    /// of them with an SDK key.
    /// </summary>
    private static async Task<SetupWorkspace> StartWithAppsAsync(params JsonObject[] apps)
    {
        SetupWorkspace workspace = await StartAsync();
        workspace.Domains.Add(WorkspaceFixtures.DomainObject());
        workspace.Links.Add(LinkFixtures.LinkObject());
        workspace.Apps.AddRange(apps);
        return workspace;
    }
}
