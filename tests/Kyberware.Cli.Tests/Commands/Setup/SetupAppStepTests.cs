using System.Net;

using Kyberware.Cli.Tests.Http;

using static Kyberware.Cli.Tests.Commands.Setup.SetupWorkspace;

namespace Kyberware.Cli.Tests.Commands.Setup;

/// <summary>Step 3 of <c>kyberware setup</c>: registering apps, pairing existing ones with the domain, their problems.</summary>
public sealed class SetupAppStepTests
{
    private const string IosRegistered = "✓ App registered: iOS · com.example.shop, paired with go.example.com.";

    private const string AndroidRegistered = "✓ App registered: Android · com.example.shop, paired with go.example.com.";

    private const string FingerprintNote =
        "· The fingerprint must belong to the app signing key from Play Console (Protected with Play, Play app signing), not to your"
        + " upload key.";

    private const string PairAndroidQuestion =
        "Pair Android · com.example.shop with go.example.com, so links on go.example.com open them?";

    private const string PairBothQuestion =
        "Pair iOS · com.example.shop and Android · com.example.shop with go.example.com, so links on go.example.com open them?";

    private const string IosBody =
        """{"platform":"ios","bundle_id":"com.example.shop","team_id":"ABCDE12345","cert_fingerprints":[],"store_id":"123456789","domain_ids":["0193a7c2-0000-7000-8000-00000000d001"]}""";

    [Fact]
    public async Task Apps_are_added_one_after_another_and_the_association_files_are_checked_after()
    {
        using SetupWorkspace workspace = await StartWithDomainAndLinkAsync();
        workspace.Answer(
            "ios",
            WorkspaceFixtures.Bundle,
            WorkspaceFixtures.TeamId,
            WorkspaceFixtures.StoreId,
            "android",
            WorkspaceFixtures.Bundle,
            WorkspaceFixtures.FingerprintHex);
        workspace.Confirm(true, true, false, true, false, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                AddAppQuestion,
                PlatformQuestion,
                BundleIdQuestion,
                TeamIdQuestion,
                AppStoreIdQuestion,
                AnotherAppQuestion,
                PlatformQuestion,
                PackageNameQuestion,
                FingerprintQuestion,
                AnotherAppQuestion,
                CheckAppFilesQuestion,
                IosSdkKeyQuestion,
                AndroidSdkKeyQuestion,
            ],
            workspace.Questions);
        Assert.Equal(
            [
                .. Intro,
                DomainDone,
                DnsDone,
                IosRegistered,
                AndroidRegistered,
                FingerprintNote,
                .. AllOkChecks,
                Passed,
                LinkDone,
                string.Empty,
                "Setup  4 of 5 done",
                "  ✓ Domain       go.example.com, default",
                "  ✓ DNS check    https://go.example.com answers · checked 2026-12-01 11:59",
                "  ✓ App          iOS · com.example.shop, and 1 more",
                "  ✓ First link   go.example.com/autumn",
                "  · SDK key      optional · needed by the Kyberware SDK in your app",
                Detail("next", "kyberware apps sdk-keys create ios:com.example.shop", 6),
                StatusLine,
            ],
            workspace.Cli.StdoutLines);
        Assert.Empty(workspace.Cli.StderrLines);

        List<CapturedRequest> writes = workspace.Writes();
        Assert.Equal(3, writes.Count);
        AssertBody(IosBody, writes[0]);
        AssertBody(
            $$"""
            {"platform":"android","bundle_id":"com.example.shop","cert_fingerprints":["{{WorkspaceFixtures.Fingerprint}}"],
             "domain_ids":["{{WorkspaceFixtures.DomainId}}"]}
            """,
            writes[1]);
        Assert.Equal(WorkspaceFixtures.VerifyPath(), writes[2].Uri.AbsolutePath);
        workspace.AssertKeys();
    }

    [Fact]
    public async Task A_taken_app_shows_the_command_that_changes_it_and_every_app_question_is_asked_again()
    {
        using SetupWorkspace workspace = await StartWithDomainAndLinkAsync();
        int posts = 0;
        workspace.Cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.AppsPath, _ =>
        {
            posts++;
            return posts == 1 ? CliHarness.ProblemResponse(HttpStatusCode.Conflict, "app-taken") : workspace.CreateApp();
        });
        workspace.Answer("ios", WorkspaceFixtures.Bundle, WorkspaceFixtures.TeamId, string.Empty, "ios", "com.example.store", "ABCDE12345", string.Empty);
        workspace.Confirm(true, false, false, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                AddAppQuestion,
                PlatformQuestion,
                BundleIdQuestion,
                TeamIdQuestion,
                AppStoreIdQuestion,
                PlatformQuestion,
                BundleIdQuestion,
                TeamIdQuestion,
                AppStoreIdQuestion,
                AnotherAppQuestion,
                CheckAppFilesQuestion,
                "Create an SDK key for iOS · com.example.store? The Kyberware SDK in your app needs it.",
            ],
            workspace.Questions);
        Assert.Equal(
            [
                "✗ An app with this platform and bundle identifier is already registered in this workspace.",
                "  Change the existing app with `kyberware apps edit ios:com.example.shop` instead of adding a second one.",
                "! Links cannot send iPhone users to the App Store yet: the app has neither a store URL nor a numeric App Store id."
                    + " Set one with `kyberware apps edit com.example.store --store-url <url>`.",
            ],
            workspace.Cli.StderrLines);
        Assert.Contains("✓ App registered: iOS · com.example.store, paired with go.example.com.", workspace.Cli.StdoutLines);
        Assert.Contains(CheckLater, workspace.Cli.StdoutLines);

        List<CapturedRequest> posted = workspace.Cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.AppsPath);
        Assert.Equal(2, posted.Count);
        AssertBody(
            """{"platform":"ios","bundle_id":"com.example.shop","team_id":"ABCDE12345","cert_fingerprints":[],"domain_ids":["0193a7c2-0000-7000-8000-00000000d001"]}""",
            posted[0]);
        AssertBody(
            """{"platform":"ios","bundle_id":"com.example.store","team_id":"ABCDE12345","cert_fingerprints":[],"domain_ids":["0193a7c2-0000-7000-8000-00000000d001"]}""",
            posted[1]);
        workspace.AssertKeys();
    }

    [Fact]
    public async Task An_app_the_server_rejects_shows_its_field_errors_and_every_app_question_is_asked_again()
    {
        using SetupWorkspace workspace = await StartWithDomainAndLinkAsync();
        int posts = 0;
        workspace.Cli.AnswerWith(HttpMethod.Post, WorkspaceFixtures.AppsPath, _ =>
        {
            posts++;
            return posts == 1
                ? CliHarness.ProblemResponse(
                    HttpStatusCode.BadRequest,
                    "validation-failed",
                    errors: new Dictionary<string, string[]>(StringComparer.Ordinal) { ["team_id"] = ["The team id is not valid."] })
                : workspace.CreateApp();
        });
        workspace.Answer(
            "ios",
            WorkspaceFixtures.Bundle,
            WorkspaceFixtures.TeamId,
            WorkspaceFixtures.StoreId,
            "ios",
            WorkspaceFixtures.Bundle,
            WorkspaceFixtures.TeamId,
            WorkspaceFixtures.StoreId);
        workspace.Confirm(true, false, false, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(PlatformQuestion, workspace.Questions[5]);
        Assert.Equal(
            [
                "✗ The server rejected the request because some values are not valid.",
                "  team_id: The team id is not valid.",
                "  Correct the listed values and run the command again.",
            ],
            workspace.Cli.StderrLines);
        Assert.Contains(IosRegistered, workspace.Cli.StdoutLines);
        Assert.Equal(2, workspace.Cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.AppsPath).Count);
        workspace.AssertKeys();
    }

    [Fact]
    public async Task Answers_that_do_not_parse_are_refused_with_a_warning_and_asked_again()
    {
        using SetupWorkspace workspace = await StartWithDomainAndLinkAsync();
        workspace.Answer("windows", " iOS ", "com example", WorkspaceFixtures.Bundle, "ABC", "abcde12345", "abc", "id123456789");
        workspace.Confirm(true, false, false, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                AddAppQuestion,
                PlatformQuestion,
                PlatformQuestion,
                BundleIdQuestion,
                BundleIdQuestion,
                TeamIdQuestion,
                TeamIdQuestion,
                AppStoreIdQuestion,
                AppStoreIdQuestion,
                AnotherAppQuestion,
                CheckAppFilesQuestion,
                IosSdkKeyQuestion,
            ],
            workspace.Questions);
        Assert.Equal(
            [
                "! The platform must be ios or android.",
                "! \"com example\" is not an iOS bundle id. It looks like com.example.shop: letters, digits and hyphens in parts joined"
                    + " by dots.",
                "! \"ABC\" is not an Apple team id. It has 10 letters and digits, for example ABCDE12345; developer.apple.com shows it"
                    + " under Membership.",
                "! Type only the digits, for example 123456789.",
            ],
            workspace.Cli.StderrLines);
        AssertBody(IosBody, Assert.Single(workspace.Cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.AppsPath)));
    }

    [Fact]
    public async Task An_android_package_name_and_fingerprint_that_do_not_parse_are_asked_again()
    {
        using SetupWorkspace workspace = await StartWithDomainAndLinkAsync();
        workspace.Answer("android", "1com.example", WorkspaceFixtures.Bundle, "not-a-fingerprint", WorkspaceFixtures.FingerprintHex);
        workspace.Confirm(true, false, false, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "! \"1com.example\" is not an Android package name. It looks like com.example.shop: parts that start with a letter,"
                    + " joined by dots.",
                "! \"not-a-fingerprint\" is not a SHA-256 fingerprint. It has 64 hexadecimal digits, with or without colons.",
            ],
            workspace.Cli.StderrLines);
        Assert.Equal(
            [(FingerprintQuestion, string.Empty), (FingerprintQuestion, string.Empty)],
            workspace.Cli.Prompt.OptionalQuestions);
        AssertBody(
            $$"""
            {"platform":"android","bundle_id":"com.example.shop","cert_fingerprints":["{{WorkspaceFixtures.Fingerprint}}"],
             "domain_ids":["{{WorkspaceFixtures.DomainId}}"]}
            """,
            Assert.Single(workspace.Cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.AppsPath)));
    }

    [Fact]
    public async Task An_android_app_whose_fingerprint_was_skipped_is_registered_without_one_and_shows_the_server_warning()
    {
        using SetupWorkspace workspace = await StartWithDomainAndLinkAsync();
        workspace.Answer("Android", WorkspaceFixtures.Bundle, string.Empty);
        workspace.Confirm(true, false, false, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([(FingerprintQuestion, string.Empty)], workspace.Cli.Prompt.OptionalQuestions);
        Assert.Equal(["! " + WorkspaceFixtures.NoFingerprintWarning], workspace.Cli.StderrLines);
        Assert.Equal(
            [.. Intro, DomainDone, DnsDone, AndroidRegistered, CheckLater, LinkDone],
            workspace.Cli.StdoutLines[..8]);
        Assert.DoesNotContain(FingerprintNote, workspace.Cli.StdoutLines);
        Assert.Contains("  ! App          Android · com.example.shop: " + WorkspaceFixtures.NoFingerprintWarning, workspace.Cli.StdoutLines);
        AssertBody(
            """{"platform":"android","bundle_id":"com.example.shop","cert_fingerprints":[],"domain_ids":["0193a7c2-0000-7000-8000-00000000d001"]}""",
            Assert.Single(workspace.Cli.RequestsTo(HttpMethod.Post, WorkspaceFixtures.AppsPath)));
    }

    [Fact]
    public async Task Only_the_platform_without_an_app_on_the_domain_is_offered_for_pairing()
    {
        using SetupWorkspace workspace = await StartWithDomainAndLinkAsync();
        workspace.Apps.Add(WorkspaceFixtures.AndroidAppObject(domainIds: []));
        workspace.Apps.Add(WorkspaceFixtures.IosAppObject());
        workspace.SdkKeys[WorkspaceFixtures.IosAppId] = [WorkspaceFixtures.SdkKeyObject()];
        workspace.Confirm(true, false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([PairAndroidQuestion, CheckAppFilesQuestion], workspace.Questions);
        Assert.Equal(
            [
                .. Intro,
                DomainDone,
                DnsDone,
                "✓ App: Android · com.example.shop, and 1 more",
                "✓ Android · com.example.shop is paired with go.example.com.",
                CheckLater,
                LinkDone,
                SdkKeyDone,
                string.Empty,
                "Setup  5 of 5 done",
            ],
            workspace.Cli.StdoutLines[..12]);
        Assert.Empty(workspace.Cli.StderrLines);
        CapturedRequest patch = Assert.Single(workspace.Writes());
        Assert.Equal(HttpMethod.Patch, patch.Method);
        Assert.Equal(WorkspaceFixtures.AppPath(WorkspaceFixtures.AndroidAppId), patch.Uri.AbsolutePath);
        AssertBody("""{"domain_ids":["0193a7c2-0000-7000-8000-00000000d001"]}""", patch);
        workspace.AssertKeys();
    }

    [Fact]
    public async Task Pairing_declined_writes_nothing_and_skips_the_association_check()
    {
        using SetupWorkspace workspace = await StartWithDomainAndLinkAsync();
        workspace.Apps.Add(WorkspaceFixtures.AndroidAppObject(domainIds: []));
        workspace.Apps.Add(WorkspaceFixtures.IosAppObject(domainIds: []));
        workspace.SdkKeys[WorkspaceFixtures.IosAppId] = [WorkspaceFixtures.SdkKeyObject()];
        workspace.Confirm(false);

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([PairBothQuestion], workspace.Questions);
        Assert.Empty(workspace.Writes());
        Assert.Contains("  ! App          iOS · com.example.shop is not paired with go.example.com", workspace.Cli.StdoutLines);
    }

    [Fact]
    public async Task The_problems_of_every_existing_app_are_named()
    {
        using SetupWorkspace workspace = await StartWithDomainAndLinkAsync();
        workspace.Apps.Add(WorkspaceFixtures.AndroidAppObject(warnings: [WorkspaceFixtures.UploadKeyWarning]));
        workspace.Apps.Add(WorkspaceFixtures.IosAppObject(storeId: null));
        workspace.SdkKeys[WorkspaceFixtures.IosAppId] = [WorkspaceFixtures.SdkKeyObject()];

        int exit = await workspace.RunAsync();

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(workspace.Questions);
        // The server's warning is longer than a console line, so the console may wrap it.
        Assert.Equal(
            "! " + WorkspaceFixtures.UploadKeyWarning
                + " ! Links cannot send iPhone users to the App Store yet: the app has neither a store URL nor a numeric App Store id."
                + " Set one with `kyberware apps edit ios:com.example.shop --store-url <url>`.",
            Flat(workspace.Cli.StderrLines));
        Assert.StartsWith("! The registered fingerprint", workspace.Cli.StderrLines[0], StringComparison.Ordinal);
        Assert.Empty(workspace.Writes());
    }

    [Fact]
    public async Task A_refused_pairing_stops_with_exit_4()
    {
        using SetupWorkspace workspace = await StartWithDomainAndLinkAsync();
        workspace.Apps.Add(WorkspaceFixtures.IosAppObject(domainIds: []));
        workspace.Forbid(HttpMethod.Patch, WorkspaceFixtures.AppPath());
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

    /// <summary>A workspace with the fixture domain, active and checked, and the fixture link, but no app.</summary>
    private static async Task<SetupWorkspace> StartWithDomainAndLinkAsync()
    {
        SetupWorkspace workspace = await StartAsync();
        workspace.Domains.Add(WorkspaceFixtures.DomainObject());
        workspace.Links.Add(LinkFixtures.LinkObject());
        return workspace;
    }
}
