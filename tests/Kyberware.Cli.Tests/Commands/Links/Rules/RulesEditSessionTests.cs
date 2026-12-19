using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Links.Rules;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Rules;

namespace Kyberware.Cli.Tests.Commands.Links.Rules;

public sealed class RulesEditSessionTests
{
    private const string OpeningLine = "· Opening the rules in fake-editor --wait. Save and close it to apply them.";

    private const string CzeProblem =
        "\"CZE\" is not an ISO 3166-1 alpha-2 country code such as \"SK\". Use CZ.";

    [Fact]
    public async Task The_editor_shows_the_header_and_the_rules_and_an_unchanged_file_saves_nothing()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        cli.Editor.Unchanged();

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.Success, exit);
        string shown = Assert.Single(cli.Editor.Shown);
        Assert.StartsWith(string.Join('\n', RuleCommandSupport.Header) + "\nrules:\n  - id: ios\n", shown, StringComparison.Ordinal);
        Assert.Equal(RuleCommandSupport.ThreeRules().Count, RulesYaml.Read(shown).Rules!.Count);
        Assert.EndsWith("rules-" + LinkFixtures.LinkId + ".yaml", Assert.Single(cli.Editor.Paths), StringComparison.Ordinal);
        Assert.Equal(new[] { OpeningLine, "· Nothing changed, so nothing was saved." }, cli.StdoutLines);
        Assert.Empty(cli.Stderr);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
        Assert.False(Directory.Exists(RuleCommandSupport.TempDirectory(cli)));
    }

    [Fact]
    public async Task An_editor_that_returns_at_once_without_changes_gets_the_hint()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        cli.Editor.Unchanged(elapsed: TimeSpan.FromMilliseconds(200));

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            new[] { OpeningLine, "· Nothing changed, so nothing was saved.", "· " + RulesEditSession.FastReturnHint },
            cli.StdoutLines);
    }

    [Fact]
    public async Task An_unchanged_file_in_json_prints_the_link_as_it_is()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        cli.Editor.Unchanged();

        int exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--json");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(LinkFixtures.LinkId, JsonNode.Parse(cli.Stdout)!["id"]!.GetValue<string>());
        Assert.Contains("· Nothing changed, so nothing was saved.", cli.StderrLines);
    }

    [Fact]
    public async Task A_valid_change_is_saved_with_the_note_the_changes_and_the_test_command()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        RuleCommandSupport.EchoPatch(cli);
        cli.Editor.Edit(text => text.Replace("- SK", "- CZ", StringComparison.Ordinal));

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.Success, exit);
        JsonObject body = RuleCommandSupport.PatchBody(cli);
        Assert.Equal("CZ", RuleCommandSupport.SentRule(body, "android-sk")["when"]!["country"]![0]!.GetValue<string>());
        Assert.Equal(RuleEditCommand.DefaultNote, RuleCommandSupport.Note(body));
        Assert.Single(cli.RequestsTo(HttpMethod.Get, LinkFixtures.LinkPath));
        Assert.Equal(
            new[]
            {
                OpeningLine,
                "✓ Routing rules of go.example.com/autumn saved, now version 4.",
                "· Changed rule \"android-sk\".",
                "· Check them: `kyberware links test autumn --preset android-chrome --country CZ`",
            },
            cli.StdoutLines);
        Assert.Empty(cli.Stderr);
        Assert.False(Directory.Exists(RuleCommandSupport.TempDirectory(cli)));
        cli.AssertBearerOnEveryRequest();
        cli.AssertNoSecretLeaked();
    }

    [Fact]
    public async Task The_note_option_replaces_the_default_note()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        RuleCommandSupport.EchoPatch(cli);
        cli.Editor.Edit(text => text.Replace("- SK", "- CZ", StringComparison.Ordinal));

        int exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--note", "Czech instead of Slovak");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal("Czech instead of Slovak", RuleCommandSupport.Note(RuleCommandSupport.PatchBody(cli)));
    }

    [Fact]
    public async Task Problems_are_written_into_the_file_with_matching_line_numbers_and_the_fixed_rules_are_saved()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        RuleCommandSupport.EchoPatch(cli);
        cli.Prompt.Confirmations.Enqueue(true);
        string? firstSave = null;
        cli.Editor
            .Edit(text => firstSave = text.Replace("- SK", "- CZE", StringComparison.Ordinal))
            .Edit(text => text.Replace("- CZE", "- CZ", StringComparison.Ordinal));

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.Success, exit);
        int originalLine = LineOf(firstSave!, "- CZE");
        int reopenedLine = originalLine - RuleCommandSupport.Header.Length + 4;
        string formatted = "Rule 2 \"android-sk\" · when.country[0] (line "
            + reopenedLine.ToString(CultureInfo.InvariantCulture) + "): " + CzeProblem;

        string reopened = cli.Editor.Shown[1];
        string[] lines = reopened.Split('\n');
        Assert.Equal(RuleCommandSupport.Header[0], lines[0]);
        Assert.Equal("# " + RulesEditSession.ProblemsIntroduction, lines[1]);
        Assert.Equal("#   ✗ " + formatted, lines[2]);
        Assert.Equal("# " + RulesEditSession.GiveUpLine, lines[3]);
        Assert.Equal("rules:", lines[4]);
        Assert.Contains("- CZE", lines[reopenedLine - 1], StringComparison.Ordinal);

        Assert.Equal(new[] { "✗ The rules have 1 problem:", "  " + formatted }, cli.StderrLines);
        Assert.Equal(new[] { "Open the editor again to fix them?" }, cli.Prompt.Questions);
        Assert.Equal(new[] { OpeningLine }, cli.StdoutLines.Where(line => line.StartsWith("· Opening", StringComparison.Ordinal)));
        Assert.Contains("✓ Routing rules of go.example.com/autumn saved, now version 4.", cli.StdoutLines);
        Assert.Equal("CZ", RuleCommandSupport.SentRule(RuleCommandSupport.PatchBody(cli), "android-sk")["when"]!["country"]![0]!.GetValue<string>());
        Assert.False(Directory.Exists(RuleCommandSupport.TempDirectory(cli)));
    }

    [Fact]
    public async Task Closing_the_reopened_file_without_changes_keeps_it_and_saves_nothing()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        cli.Prompt.Confirmations.Enqueue(true);
        cli.Editor
            .Edit(text => text.Replace("- SK", "- CZE", StringComparison.Ordinal))
            .Unchanged();

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.InvalidData, exit);
        string file = RuleCommandSupport.TempFile(cli);
        Assert.Equal(cli.Editor.Shown[1], await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
        Assert.Contains("✗ The rules still have problems, so nothing was saved.", cli.StderrLines);
        Assert.Contains(
            "Your edits are in " + file + ". Fix them and run `kyberware links rules edit autumn --file " + LocalFiles.CommandLinePath(file) + "`.",
            RuleCommandSupport.Flat(cli.Stderr),
            StringComparison.Ordinal);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task Declining_to_reopen_keeps_the_file_with_the_numbered_problems()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        cli.Prompt.Confirmations.Enqueue(false);
        cli.Editor.Edit(text => text.Replace("- SK", "- CZE", StringComparison.Ordinal));

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Single(cli.Editor.Shown);
        string file = RuleCommandSupport.TempFile(cli);
        string[] lines = (await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken)).Split('\n');
        Assert.Equal("# " + RulesEditSession.ProblemsIntroduction, lines[1]);
        Assert.StartsWith("#   ✗ Rule 2 \"android-sk\" · when.country[0] (line ", lines[2], StringComparison.Ordinal);
        Assert.Contains("✗ The rules have problems, so nothing was saved.", cli.StderrLines);
        Assert.Contains(
            "Your edits are in " + file + ". Fix them and run `kyberware links rules edit autumn --file " + LocalFiles.CommandLinePath(file) + "`.",
            RuleCommandSupport.Flat(cli.Stderr),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_kept_file_whose_path_holds_a_space_is_quoted_in_the_command_of_the_hint()
    {
        using CliHarness cli = new() { Interactive = true, TempParentName = "Jana Novak temp" };
        await SeedAsync(cli);
        cli.Prompt.Confirmations.Enqueue(false);
        cli.Editor.Edit(text => text.Replace("- SK", "- CZE", StringComparison.Ordinal));

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.InvalidData, exit);
        string file = RuleCommandSupport.TempFile(cli);
        Assert.Contains("Jana Novak temp", file, StringComparison.Ordinal);
        Assert.Contains(
            "Your edits are in " + file + ". Fix them and run `kyberware links rules edit autumn --file \"" + file + "\"`.",
            RuleCommandSupport.Flat(cli.Stderr),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_temporary_directory_that_cannot_be_created_is_named_with_exit_2()
    {
        using CliHarness cli = new()
        {
            Interactive = true,
            TempDirectoryFailure = new DirectoryNotFoundException("Could not find a part of the path '/missing/tmp'."),
        };
        await SeedAsync(cli);

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ Cannot create a private temporary directory: Could not find a part of the path '/missing/tmp'.",
                "  Point TMPDIR, or TEMP on Windows, at a directory you can write to.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Editor.Shown);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task The_kept_file_applies_with_edit_file_once_fixed()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        RuleCommandSupport.EchoPatch(cli);
        cli.Prompt.Confirmations.Enqueue(false);
        cli.Editor.Edit(text => text.Replace("- SK", "- CZE", StringComparison.Ordinal));
        await cli.RunAsync(Edit);
        string file = RuleCommandSupport.TempFile(cli);
        await File.WriteAllTextAsync(
            file,
            (await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken)).Replace("- CZE", "- CZ", StringComparison.Ordinal),
            TestContext.Current.CancellationToken);
        cli.ClearOutput();

        int exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--file", file);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("✓ Routing rules of go.example.com/autumn saved, now version 4.", cli.StdoutLines);
    }

    [Fact]
    public async Task After_the_last_attempt_the_session_gives_up_and_keeps_the_file()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        cli.Editor.Edit(text => text.Replace("- SK", "- CZE", StringComparison.Ordinal));
        for (int round = 1; round < RulesEditSession.MaxAttempts; round++)
        {
            cli.Editor.Edit(text => text + "# again\n");
        }

        int exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--yes");

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(RulesEditSession.MaxAttempts, cli.Editor.Shown.Count);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Equal(RulesEditSession.MaxAttempts, cli.StderrLines.Count(line => line == "✗ The rules have 1 problem:"));
        Assert.Contains("✗ Too many attempts; nothing was saved.", cli.StderrLines);
        Assert.True(File.Exists(RuleCommandSupport.TempFile(cli)));
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task An_emptied_file_saves_nothing()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        cli.Editor.Edit(_ => "# nothing left\n");

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("· The file was empty, so nothing was saved.", cli.StdoutLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
        Assert.False(Directory.Exists(RuleCommandSupport.TempDirectory(cli)));
    }

    [Fact]
    public async Task Rules_equal_to_the_links_after_reformatting_save_nothing()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        cli.Editor.Edit(text => text.Replace("        - SK", "        - \"SK\"", StringComparison.Ordinal));

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("· The rules did not change, so nothing was saved.", cli.StdoutLines);
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task An_empty_rule_list_is_a_problem_in_the_file()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        cli.Prompt.Confirmations.Enqueue(false);
        cli.Editor.Edit(text => string.Join('\n', RuleCommandSupport.Header) + "\nrules: []\n");

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal("✗ The rules have 1 problem:", cli.StderrLines[0]);
        Assert.Equal("  Rules (line 5): " + RulesValidator.EmptyListMessage, cli.StderrLines[1]);
        Assert.Equal("rules: []", (await File.ReadAllTextAsync(RuleCommandSupport.TempFile(cli), TestContext.Current.CancellationToken)).Split('\n')[4]);
    }

    [Fact]
    public async Task A_file_that_is_not_utf8_is_kept_with_the_hint()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        cli.Editor.WriteBytes([.. Encoding.ASCII.GetBytes("rules:\n  - id: "), 0xC3, 0x28, (byte)'\n']);

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.InvalidData, exit);
        string file = RuleCommandSupport.TempFile(cli);
        Assert.True(File.Exists(file));
        Assert.Contains("✗ The file " + file + " is not valid UTF-8. Save it as UTF-8.", RuleCommandSupport.Flat(cli.Stderr), StringComparison.Ordinal);
        Assert.Contains(
            "Your edits are in " + file + ". Fix them and run `kyberware links rules edit autumn --file " + LocalFiles.CommandLinePath(file) + "`.",
            RuleCommandSupport.Flat(cli.Stderr),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_editor_that_fails_without_edits_exits_130_and_deletes_the_file()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        cli.Editor.Unchanged(exitCode: 1);

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Contains("· The editor exited with code 1, so nothing was saved.", cli.StdoutLines);
        Assert.Empty(cli.Stderr);
        Assert.False(Directory.Exists(RuleCommandSupport.TempDirectory(cli)));
    }

    [Fact]
    public async Task An_editor_that_fails_with_edits_keeps_the_file()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        cli.Editor.Edit(text => text.Replace("- SK", "- CZ", StringComparison.Ordinal), exitCode: 2);

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.Cancelled, exit);
        string file = RuleCommandSupport.TempFile(cli);
        Assert.Contains("- CZ", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal(
            "! Your edits are kept in " + file + ". Apply them with `kyberware links rules edit autumn --file " + LocalFiles.CommandLinePath(file) + "`.",
            RuleCommandSupport.Flat(cli.Stderr));
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task An_editor_that_fails_after_an_invalid_round_keeps_the_file()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        cli.Prompt.Confirmations.Enqueue(true);
        cli.Editor
            .Edit(text => text.Replace("- SK", "- CZE", StringComparison.Ordinal))
            .Unchanged(exitCode: 1);

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.Cancelled, exit);
        string file = RuleCommandSupport.TempFile(cli);
        Assert.Equal(cli.Editor.Shown[1], await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
        Assert.Contains("! Your edits are kept in " + file + ".", RuleCommandSupport.Flat(cli.Stderr), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ctrl_c_while_the_editor_runs_is_left_to_the_editor()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        RuleCommandSupport.EchoPatch(cli);
        cli.Editor.Edit(text => text.Replace("- SK", "- CZ", StringComparison.Ordinal), pressCtrlC: true);

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(new[] { InterruptAction.Ignore }, cli.Editor.InterruptActions);
        Assert.True(cli.Interrupts.InterruptedWhileSuppressed);
        Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task Ctrl_c_after_the_editor_cancels_and_keeps_the_edits()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        using CancellationTokenSource cancellation = new();
        cli.Cancellation = cancellation;
        cli.Editor.Edit(text =>
        {
            cancellation.Cancel();
            return text.Replace("- SK", "- CZ", StringComparison.Ordinal);
        });

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.Cancelled, exit);
        string file = RuleCommandSupport.TempFile(cli);
        Assert.Contains("- CZ", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken), StringComparison.Ordinal);
        Assert.Equal("! Your edits are kept in " + file + ". ✗ The command was cancelled.", RuleCommandSupport.Flat(cli.Stderr));
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task A_rule_problem_from_the_server_reopens_the_file()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        cli.Prompt.Confirmations.Enqueue(true);
        cli.AnswerSequence(
            HttpMethod.Patch,
            LinkFixtures.LinkPath,
            () => CliHarness.ProblemResponse(
                HttpStatusCode.BadRequest,
                "validation-failed",
                "The request is not valid.",
                new Dictionary<string, string[]> { ["routing_rules[1].then.store_url"] = ["The store URL is not allowed."] }),
            () => RuleCommandSupport.Echo(cli, 4));
        cli.Editor
            .Edit(text => text.Replace(RuleCommandSupport.PlayStore, "http://play.example.com/shop", StringComparison.Ordinal))
            .Edit(text => text.Replace("http://play.example.com/shop", RuleCommandSupport.PlayStore + "2", StringComparison.Ordinal));

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath).Count);
        Assert.Equal("✗ The rules have 1 problem:", cli.StderrLines[0]);
        Assert.StartsWith("  Rule 2 \"android-sk\" · then.store_url (line ", cli.StderrLines[1], StringComparison.Ordinal);
        Assert.EndsWith("): The store URL is not allowed.", cli.StderrLines[1], StringComparison.Ordinal);
        Assert.Contains("#   ✗ " + cli.StderrLines[1].Trim(), cli.Editor.Shown[1], StringComparison.Ordinal);
        Assert.Contains("✓ Routing rules of go.example.com/autumn saved, now version 4.", cli.StdoutLines);
    }

    [Fact]
    public async Task A_refused_stored_target_does_not_reopen_and_keeps_the_file()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        cli.AnswerSequence(
            HttpMethod.Patch,
            LinkFixtures.LinkPath,
            () => CliHarness.ProblemResponse(
                HttpStatusCode.UnprocessableEntity,
                "unsafe-target",
                "The target is not safe.",
                new Dictionary<string, string[]> { ["target_url"] = ["The target is on a blocklist."] }));
        cli.Editor.Edit(text => text.Replace("- SK", "- CZ", StringComparison.Ordinal));

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Single(cli.Editor.Shown);
        string file = RuleCommandSupport.TempFile(cli);
        Assert.True(File.Exists(file));
        Assert.StartsWith("! Your edits are kept in " + file + ". ✗ ", RuleCommandSupport.Flat(cli.Stderr), StringComparison.Ordinal);
        Assert.Contains(
            "  The link's stored target URL no longer passes the safety check. Change it with `kyberware links edit autumn --target-url <url>`.",
            cli.StderrLines);
    }

    [Fact]
    public async Task A_change_on_the_server_meanwhile_is_saved_over_when_the_user_agrees()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli, changedOnServer: true);
        RuleCommandSupport.EchoPatch(cli, version: 6);
        cli.Prompt.Confirmations.Enqueue(true);
        cli.Editor.Edit(text => text.Replace("- SK", "- CZ", StringComparison.Ordinal));

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            new[] { "The rules of go.example.com/autumn were changed on the server while you edited them (now version 5). Save yours over them?" },
            cli.Prompt.Questions);
        Assert.Equal(new[] { "ios", "android-sk", "default" }, RuleCommandSupport.RuleIds(RuleCommandSupport.PatchBody(cli)));
        Assert.Contains("✓ Routing rules of go.example.com/autumn saved, now version 6.", cli.StdoutLines);
    }

    [Fact]
    public async Task A_change_on_the_server_meanwhile_saves_nothing_when_the_user_declines()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli, changedOnServer: true);
        cli.Prompt.Confirmations.Enqueue(false);
        cli.Editor.Edit(text => text.Replace("- SK", "- CZ", StringComparison.Ordinal));

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.InvalidData, exit);
        string file = RuleCommandSupport.TempFile(cli);
        Assert.Equal(
            "✗ Nothing was saved. Your edits are in " + file + ". Compare with `kyberware links rules show autumn`, then apply them with "
                + "`kyberware links rules edit autumn --file " + LocalFiles.CommandLinePath(file) + "`.",
            RuleCommandSupport.Flat(cli.Stderr));
        Assert.True(File.Exists(file));
        Assert.Empty(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task Yes_saves_over_a_change_on_the_server_without_asking()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli, changedOnServer: true);
        RuleCommandSupport.EchoPatch(cli, version: 6);
        cli.Editor.Edit(text => text.Replace("- SK", "- CZ", StringComparison.Ordinal));

        int exit = await cli.RunAsync("links", "rules", "edit", "autumn", "--yes");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task Advice_is_printed_and_does_not_stop_the_save()
    {
        using CliHarness cli = new() { Interactive = true };
        await SeedAsync(cli);
        RuleCommandSupport.EchoPatch(cli);
        cli.Editor.Edit(text => text.Replace("        - SK\n", "        - SK\n      language:\n        - sk-SK\n", StringComparison.Ordinal));

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.Success, exit);
        string warning = Assert.Single(cli.StderrLines);
        Assert.StartsWith("! Rule 2 \"android-sk\" · when.language[0] (line ", warning, StringComparison.Ordinal);
        Assert.Contains("Only the language part counts", warning, StringComparison.Ordinal);
        Assert.Single(cli.RequestsTo(HttpMethod.Patch, LinkFixtures.LinkPath));
    }

    [Fact]
    public async Task Without_a_terminal_the_editor_is_refused_with_the_file_route()
    {
        using CliHarness cli = new();
        await RuleCommandSupport.SeedLinkAsync(cli);

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            new[]
            {
                "✗ Editing rules needs a terminal for the editor.",
                "  Use `kyberware links rules show autumn --output yaml > rules.yaml`, edit the file, then "
                    + "`kyberware links rules edit autumn --file rules.yaml`.",
            },
            cli.StderrLines);
        Assert.Empty(cli.Editor.Shown);
    }

    [Fact]
    public async Task A_quarantined_link_is_refused_before_the_editor_opens()
    {
        using CliHarness cli = new();
        cli.Interactive = true;
        JsonObject link = RuleCommandSupport.Link();
        link["quarantined_at"] = "2026-11-30T10:00:00+00:00";
        await RuleCommandSupport.SeedLinkAsync(cli, link);

        int exit = await cli.RunAsync(Edit);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Empty(cli.Editor.Shown);
        Assert.Empty(cli.TempDirectories);
    }

    [Fact]
    public void The_body_loses_only_its_leading_comment_block()
    {
        (string body, int removed) = RulesEditSession.StripLeadingComments("# one\r\n\n  # two\nrules: []\n# trailing\n");

        Assert.Equal(3, removed);
        Assert.Equal("rules: []\n# trailing\n", body);
    }

    [Fact]
    public void Reopened_text_shifts_line_numbers_by_the_new_header()
    {
        string text = "# a\n# b\n# c\nrules:\n  - id: x\n";
        RuleProblem problem = new("rules[0].id", "Bad id.", 5, 9, RuleProblemSource.Validator);

        (string reopened, List<string> formatted) = RulesEditSession.Reopened("Routing rules of x.", text, [problem], null);

        string expected = "Rule 1 · id (line 6): Bad id.";
        Assert.Equal(new[] { expected }, formatted);
        Assert.Equal(
            "# Routing rules of x.\n# " + RulesEditSession.ProblemsIntroduction + "\n#   ✗ " + expected + "\n# "
                + RulesEditSession.GiveUpLine + "\nrules:\n  - id: x\n",
            reopened);
        Assert.Equal("  - id: x", reopened.Split('\n')[5]);
    }

    [Fact]
    public void The_file_name_uses_the_link_id_only()
    {
        Assert.Equal("rules-7319422148110589953.yaml", RulesEditSession.FileName(LinkFixtures.LinkId));
        Assert.Equal("rules-con.yaml", RulesEditSession.FileName("../con"));
        Assert.Equal("rules-link.yaml", RulesEditSession.FileName("/.."));
    }

    private static readonly string[] Edit = ["links", "rules", "edit", "autumn"];

    /// <summary>Signs in with the three-rule link; the read by id answers a newer version with other rules when asked.</summary>
    private static Task SeedAsync(CliHarness cli, bool changedOnServer = false)
    {
        JsonObject? byId = null;
        if (changedOnServer)
        {
            JsonArray rules = RuleCommandSupport.ThreeRules();
            rules.RemoveAt(0);
            byId = RuleCommandSupport.Link(rules, version: 5);
        }

        return RuleCommandSupport.SeedLinkAsync(cli, byId: byId);
    }

    /// <summary>The 1-based line of the first line that contains a text.</summary>
    private static int LineOf(string text, string part) =>
        Array.FindIndex(text.Split('\n'), line => line.Contains(part, StringComparison.Ordinal)) + 1;
}
