using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Privacy;
using Kyberware.Cli.Configuration;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands.Abuse;
using Kyberware.Cli.Tests.Credentials;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Privacy;

public sealed class PrivacyEraseCommandTests
{
    private const string InstallId = AbuseFixtures.InstallId;

    private const string ErasePath = AbuseFixtures.ErasePath;

    private const string Question =
        "Type " + InstallId + " to erase every install, attribution and SDK event of this install id in workspace Acme Corp "
        + "(this cannot be undone):";

    private const string Erased = "✓ Erased 1 install, 2 attributions and 14 SDK events of install id " + InstallId + ".";

    private const string AuditInfo = "· The audit log records only these counts, never the install id.";

    private const string CopiesInfo =
        "· The stored webhook deliveries on this server show \"[erased]\" instead of the install id. Copies elsewhere are not "
        + "erased: webhooks that your endpoints received, earlier exports, and SDK events copied to ClickHouse.";

    private const string Refusal = "✗ This API key may not erase install data: that needs an owner key with the keys:write scope.";

    [Fact]
    public async Task Typing_the_install_id_erases_its_data_in_the_named_workspace()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        cli.Answer(HttpMethod.Delete, ErasePath, HttpStatusCode.OK, AbuseFixtures.Erasure(1, 2, 14));
        cli.Prompt.Answers.Enqueue(InstallId);

        int exit = await cli.RunAsync("privacy", "erase", InstallId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([Question], cli.Prompt.Questions.ToArray());
        Assert.Equal(
            [AbuseFixtures.OwnTenantPath, ErasePath],
            cli.Requests.Select(request => request.Uri.AbsolutePath).ToArray());
        Assert.Equal(HttpMethod.Get, cli.Requests[0].Method);
        Assert.False(cli.Requests[0].Headers.ContainsKey("Idempotency-Key"), "The read carries an idempotency key.");
        CapturedRequest delete = cli.Requests[1];
        Assert.Equal(HttpMethod.Delete, delete.Method);
        Assert.Null(delete.Body);
        AbuseFixtures.AssertFreshKey(delete);
        Assert.Equal([Erased, AuditInfo, CopiesInfo], cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task The_install_id_is_kept_nowhere_but_the_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Delete, ErasePath, HttpStatusCode.OK, AbuseFixtures.Erasure(1, 2, 14));

        int exit = await cli.RunAsync("privacy", "erase", InstallId, "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        foreach (string file in Directory.EnumerateFiles(cli.ConfigDirectory, "*", SearchOption.AllDirectories))
        {
            string text = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
            Assert.DoesNotContain(InstallId, text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(1, cli.Store.Count);
        Assert.Equal(0, cli.FileStore.Count);
        SecretAssert.Same(CliHarness.ApiKey, await cli.Store.ReadAsync(ProfileNames.Default, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_id_typed_in_another_case_is_accepted_and_the_argument_is_sent()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        cli.Answer(HttpMethod.Delete, "/api/v1/privacy/installs/Device-ABC", HttpStatusCode.OK, AbuseFixtures.Erasure(0, 0, 0));
        cli.Prompt.Answers.Enqueue(" device-abc ");

        int exit = await cli.RunAsync("privacy", "erase", "Device-ABC");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, "/api/v1/privacy/installs/Device-ABC"));
        Assert.Equal(
            [
                "· No installs, attributions or SDK events are stored for install id Device-ABC in this workspace.",
                "· Install ids are matched exactly, upper and lower case included.",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task A_workspace_name_that_cannot_be_read_names_the_server_instead()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.OwnTenantPath, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));
        cli.Answer(HttpMethod.Delete, ErasePath, HttpStatusCode.OK, AbuseFixtures.Erasure(1, 2, 14));
        cli.Prompt.Answers.Enqueue(InstallId);

        int exit = await cli.RunAsync("privacy", "erase", InstallId, "--verbose");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "Type " + InstallId + " to erase every install, attribution and SDK event of this install id in the workspace of this "
                    + "credential on go.example.test (this cannot be undone):",
            ],
            cli.Prompt.Questions.ToArray());
        Assert.Contains("Could not read the workspace name (HTTP 403).", cli.StderrLines);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, ErasePath));
    }

    [Fact]
    public async Task A_401_on_the_workspace_name_ends_the_command()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Get, AbuseFixtures.OwnTenantPath, _ => AbuseFixtures.Status(HttpStatusCode.Unauthorized));

        int exit = await cli.RunAsync("privacy", "erase", InstallId);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, ErasePath));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Yes_reads_no_workspace_name_and_asks_nothing(bool interactive)
    {
        using CliHarness cli = new() { Interactive = interactive };
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        cli.Answer(HttpMethod.Delete, ErasePath, HttpStatusCode.OK, AbuseFixtures.Erasure(1, 2, 14));

        int exit = await cli.RunAsync("privacy", "erase", InstallId, "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
        CapturedRequest delete = Assert.Single(cli.Requests);
        Assert.Equal(HttpMethod.Delete, delete.Method);
        Assert.Equal([Erased, AuditInfo, CopiesInfo], cli.StdoutLines);
    }

    [Theory]
    [InlineData("abc\u202Edef", "abc\uFFFDdef")]
    [InlineData(":fire:", ":fire:")]
    public async Task An_id_that_cannot_be_typed_as_shown_is_confirmed_by_typing_erase(string installId, string shown)
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        cli.Answer(HttpMethod.Delete, PathOf(installId), HttpStatusCode.OK, AbuseFixtures.Erasure(1, 2, 14));
        cli.Prompt.Answers.Enqueue("erase");

        int exit = await cli.RunAsync("privacy", "erase", installId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "Type erase to erase every install, attribution and SDK event of install id \"" + shown
                    + "\", which cannot be typed as shown, in workspace Acme Corp (this cannot be undone):",
            ],
            cli.Prompt.Questions.ToArray());
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, PathOf(installId)));
        Assert.Equal("✓ Erased 1 install, 2 attributions and 14 SDK events of install id " + shown + ".", cli.StdoutLines[0]);
        Assert.DoesNotContain("\u202E", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Typing_something_else_erases_nothing()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        cli.Prompt.Answers.Enqueue("3f9c2a7e");

        int exit = await cli.RunAsync("privacy", "erase", InstallId);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.RequestsTo(HttpMethod.Delete, ErasePath));
        Assert.Equal(["· Nothing was erased."], cli.StdoutLines);
    }

    [Fact]
    public async Task Typing_something_else_writes_the_unerased_result_for_scripts()
    {
        using CliHarness cli = new() { Interactive = true };
        await cli.SeedSignedInAsync();
        cli.AnswerTenant();
        cli.Prompt.Answers.Enqueue("no");

        int exit = await cli.RunAsync("privacy", "erase", InstallId, "--json");

        Assert.Equal(ExitCodes.Success, exit);
        AbuseFixtures.AssertOnlyReads(cli);
        Assert.Equal(
            "{\"install_id\":\"" + InstallId + "\",\"erased_installs\":0,\"erased_attributions\":0,\"erased_sdk_events\":0,\"erased\":false}",
            JsonNode.Parse(cli.Stdout)!.ToJsonString());
        Assert.Equal(["· Nothing was erased."], cli.StderrLines);
    }

    [Fact]
    public async Task Without_a_terminal_yes_is_required_before_any_request()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("privacy", "erase", InstallId);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ Erasing the data of install id " + InstallId + " needs a confirmation, and there is no terminal to ask in.",
                "  Add --yes to erase it without asking.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("a%b", "/api/v1/privacy/installs/a%25b")]
    [InlineData("a?b", "/api/v1/privacy/installs/a%3Fb")]
    [InlineData("a#b", "/api/v1/privacy/installs/a%23b")]
    [InlineData("caf\u00E9", "/api/v1/privacy/installs/caf%C3%A9")]
    public async Task The_install_id_travels_escaped_in_the_path(string installId, string path)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Delete, path, HttpStatusCode.OK, AbuseFixtures.Erasure(1, 0, 0));

        int exit = await cli.RunAsync("privacy", "erase", installId, "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        CapturedRequest delete = Assert.Single(cli.Requests);
        Assert.Equal(HttpMethod.Delete, delete.Method);
        Assert.Equal(path, delete.Uri.AbsolutePath);
    }

    [Fact]
    public async Task Counts_are_grouped_and_singular_for_one()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Delete, ErasePath, HttpStatusCode.OK, AbuseFixtures.Erasure(2, 1, 1204));

        int exit = await cli.RunAsync("privacy", "erase", InstallId, "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["✓ Erased 2 installs, 1 attribution and 1,204 SDK events of install id " + InstallId + ".", AuditInfo, CopiesInfo],
            cli.StdoutLines);
    }

    [Fact]
    public async Task Nothing_stored_for_an_upper_case_guid_suggests_its_lower_case_form()
    {
        const string UpperId = "3F9C2A7E-51D0-4C8E-9A61-0B7D2E4F8C13";
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Delete, "/api/v1/privacy/installs/" + UpperId, HttpStatusCode.OK, AbuseFixtures.Erasure(0, 0, 0));

        int exit = await cli.RunAsync("privacy", "erase", UpperId, "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, "/api/v1/privacy/installs/" + UpperId));
        Assert.Equal(
            [
                "· No installs, attributions or SDK events are stored for install id " + UpperId + " in this workspace.",
                "· The Kyberware SDKs report install ids in lower case; try `kyberware privacy erase " + InstallId + "`.",
            ],
            cli.StdoutLines);
        Assert.Empty(cli.StderrLines);
    }

    [Fact]
    public async Task Nothing_stored_for_another_id_says_that_ids_are_matched_exactly()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Delete, ErasePath, HttpStatusCode.OK, AbuseFixtures.Erasure(0, 0, 0));

        int exit = await cli.RunAsync("privacy", "erase", InstallId, "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            [
                "· No installs, attributions or SDK events are stored for install id " + InstallId + " in this workspace.",
                "· Install ids are matched exactly, upper and lower case included.",
            ],
            cli.StdoutLines);
    }

    [Fact]
    public async Task Json_carries_the_counts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Delete, ErasePath, HttpStatusCode.OK, AbuseFixtures.Erasure(1, 2, 14));

        int exit = await cli.RunAsync("privacy", "erase", InstallId, "--yes", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "{\"install_id\":\"" + InstallId + "\",\"erased_installs\":1,\"erased_attributions\":2,\"erased_sdk_events\":14,\"erased\":true}",
            JsonNode.Parse(cli.Stdout)!.ToJsonString());
        Assert.Equal([Erased, AuditInfo, CopiesInfo], cli.StderrLines);
    }

    [Fact]
    public async Task Json_says_erased_also_when_nothing_was_stored()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Delete, ErasePath, HttpStatusCode.OK, AbuseFixtures.Erasure(0, 0, 0));

        int exit = await cli.RunAsync("privacy", "erase", InstallId, "--yes", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject result = Assert.IsType<JsonObject>(JsonNode.Parse(cli.Stdout));
        Assert.True((bool)result["erased"]!);
        Assert.Equal(0, (int)result["erased_installs"]!);
    }

    [Fact]
    public async Task Yaml_carries_the_counts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Delete, ErasePath, HttpStatusCode.OK, AbuseFixtures.Erasure(1, 2, 14));

        int exit = await cli.RunAsync("privacy", "erase", InstallId, "--yes", "--output", "yaml");

        Assert.Equal(ExitCodes.Success, exit);
        string[] lines = cli.StdoutLines;
        Assert.Equal(5, lines.Length);
        Assert.StartsWith("install_id: ", lines[0], StringComparison.Ordinal);
        Assert.Contains(InstallId, lines[0], StringComparison.Ordinal);
        Assert.Equal(["erased_installs: 1", "erased_attributions: 2", "erased_sdk_events: 14", "erased: true"], lines[1..]);
    }

    [Fact]
    public async Task Csv_carries_the_counts()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.Answer(HttpMethod.Delete, ErasePath, HttpStatusCode.OK, AbuseFixtures.Erasure(1, 2, 14));

        int exit = await cli.RunAsync("privacy", "erase", InstallId, "--yes", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            "install_id,erased_installs,erased_attributions,erased_sdk_events,erased\r\n" + InstallId + ",1,2,14,true\r\n",
            cli.Stdout);
    }

    [Fact]
    public async Task A_key_that_may_not_erase_install_data_is_refused()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Delete, ErasePath, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));

        int exit = await cli.RunAsync("privacy", "erase", InstallId, "--yes", "--verbose");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(Refusal, cli.StderrLines.First(line => line.StartsWith('✗')));
        Assert.Contains(cli.StderrLines, line => line.StartsWith("  The server answered DELETE " + ErasePath + " with HTTP 403", StringComparison.Ordinal));
        Assert.Contains(AbuseFixtures.WhoamiHint, cli.StderrLines);
        Assert.Single(cli.Requests);
    }

    [Fact]
    public async Task A_token_session_gets_the_refusal_worded_for_it()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInWithTokensAsync();
        cli.AnswerWith(HttpMethod.Delete, ErasePath, _ => AbuseFixtures.Status(HttpStatusCode.Forbidden));
        using IDisposable wording = AccessDenied.ReplaceTokenWording(
            access => ("This sign-in may not " + access.Action + ".", "Ask an owner of the workspace."),
            forTokenStatus: null);

        int exit = await cli.RunAsync("privacy", "erase", InstallId, "--yes");

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(["✗ This sign-in may not erase install data.", "  Ask an owner of the workspace."], cli.StderrLines);
        cli.AssertBearerOnEveryRequest(FakeTokenSource.AccessToken);
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task A_refused_id_keeps_the_servers_detail_and_says_how_to_copy_it()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        const string Detail = "An install_id has 1 to 512 characters, without white space, control characters and slashes, and it is not '.' or '..'.";
        cli.AnswerWith(HttpMethod.Delete, ErasePath, _ => AbuseFixtures.Invalid(Detail));

        int exit = await cli.RunAsync("privacy", "erase", InstallId, "--yes");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            [AbuseFixtures.ValidationFailedSentence, "  " + Detail, "  Copy the id exactly as the Kyberware SDK reported it."],
            cli.StderrLines);
    }

    [Theory]
    [InlineData(InstallId, InstallId)]
    [InlineData("a;b", "<install-id>")]
    public async Task Ctrl_C_during_the_erasure_says_that_the_outcome_is_unknown(string installId, string reference)
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        using CancellationTokenSource interrupt = new();
        cli.Cancellation = interrupt;
        cli.AnswerWith(HttpMethod.Delete, PathOf(installId), _ =>
        {
            interrupt.Cancel();
            throw new OperationCanceledException(interrupt.Token);
        });

        int exit = await cli.RunAsync("privacy", "erase", installId, "--yes");

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal(
            [
                "✗ The command was cancelled while the erasure was under way, so it is not known whether anything was erased.",
                "  Run `kyberware privacy erase " + reference + "` again: it erases whatever is left.",
            ],
            cli.StderrLines);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, PathOf(installId)));
        Assert.Empty(cli.Stdout);
    }

    [Fact]
    public async Task A_server_that_is_too_old_is_not_worth_another_run()
    {
        using CliHarness cli = new() { ServerNamesItsApi = false };
        await cli.SeedSignedInAsync();
        cli.AnswerWith(HttpMethod.Delete, ErasePath, _ => CliHarness.ProblemResponse(HttpStatusCode.BadRequest, "validation-failed"));

        int exit = await cli.RunAsync("privacy", "erase", InstallId, "--yes");

        Assert.Equal(ExitCodes.ServerError, exit);
        Assert.Contains("✗ This server is too old for this CLI client.", cli.StderrLines);
        Assert.DoesNotContain("again is safe", cli.Stderr, StringComparison.Ordinal);
        Assert.Single(cli.RequestsTo(HttpMethod.Delete, ErasePath));
    }

    [Fact]
    public async Task No_answer_after_the_retries_keeps_the_message_and_says_that_running_again_is_safe()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        cli.AnswerWith(
            HttpMethod.Delete,
            ErasePath,
            _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection."));

        int exit = await cli.RunAsync("privacy", "erase", InstallId, "--yes");

        Assert.Equal(ExitCodes.ServerError, exit);
        string[] lines = cli.StderrLines;
        int error = Array.FindIndex(lines, line => line.StartsWith('✗'));
        Assert.True(error >= 0, "The failure is missing: " + cli.Stderr);
        Assert.Equal(
            [
                "✗ Cannot reach the Kyberware server at " + CliHarness.Server + ": the connection could not be established.",
                "  Check the server address and the network connection, then try again. Running `kyberware privacy erase "
                    + InstallId + "` again is safe: it erases whatever is left.",
            ],
            lines[error..]);
        List<CapturedRequest> deletes = cli.RequestsTo(HttpMethod.Delete, ErasePath);
        Assert.Single(deletes);
        Assert.False(string.IsNullOrEmpty(deletes[0].Headers["Idempotency-Key"]));
    }

    [Theory]
    [InlineData("✗ Name the install id, for example 3f9c2a7e-51d0-4c8e-9a61-0b7d2e4f8c13.", " ")]
    [InlineData("✗ An install id has no spaces or control characters.", "a b")]
    [InlineData(
        "✗ The CLI cannot erase an install id that contains / or is . or ..: the API reads the id from the URL path, where these change its meaning.",
        "a/b")]
    public async Task Usage_errors_need_no_profile(string message, string installId)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("privacy", "erase", installId, "--yes");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(message, cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
        Assert.False(cli.ConfigExists);
    }

    [Fact]
    public async Task A_key_given_as_the_install_id_is_not_echoed()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("privacy", "erase", CliHarness.ApiKey);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ This looks like a Kyberware key, not an install id, so it was not sent.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
        cli.AssertNoSecretLeaked();
    }

    /// <summary>The path of the erasure as the client sends it, escaped and canonicalized the way <see cref="Uri"/> does.</summary>
    private static string PathOf(string installId) =>
        new Uri(CliHarness.Server + PrivacyApi.Install(installId), UriKind.Absolute).AbsolutePath;
}
