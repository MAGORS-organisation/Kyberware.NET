using Kyberware.Cli.Commands.Keys;
using Kyberware.Cli.Completion;
using Kyberware.Cli.Output;
using Kyberware.Cli.Tests.Completion;

namespace Kyberware.Cli.Tests.Commands.Completion;

/// <summary>
/// The <c>[complete:v1]</c> directive end to end, on the real tree. Expected descriptions are never literals: each is
/// <see cref="CompletionProtocol.Describe"/> of the symbol's help text in the tree, so the help texts of any area may
/// change without touching these tests. Every run also checks that no request was sent and no store was asked for.
/// </summary>
public sealed class CompletionDirectiveTests
{
    /// <summary>The root commands in the order of the approved design tree (part 7 index §1.1).</summary>
    private static readonly string[] RootOrder =
    [
        "login", "logout", "whoami", "profile", "status", "setup", "links", "domains", "apps",
        "webhooks", "stats", "watch", "abuse", "keys",
        "workspace", "workspaces", "privacy", "export", "completion",
    ];

    /// <summary>The root options in declaration order: help and version, then the globals.</summary>
    private static readonly string[] RootOptions =
        ["--help", "--version", "--profile", "--server", "--output", "--json", "--no-color", "--verbose", "--yes"];

    /// <summary>The options every command inherits from the root, in order.</summary>
    private static readonly string[] InheritedOptions =
        ["--help", "--profile", "--server", "--output", "--json", "--no-color", "--verbose", "--yes"];

    [Fact]
    public async Task The_empty_word_after_the_program_offers_the_root_commands_in_help_order_with_their_descriptions()
    {
        using CliHarness cli = new();

        int exit = await Complete(cli, "kyberware ");

        Assert.Equal(ExitCodes.Success, exit);
        Command root = Root(cli);
        Assert.Equal(RootOrder.Select(name => Line(name, Sub(root, name).Description)), CompletionFixtures.AnswerLines(cli.Stdout));
        Assert.Empty(cli.Stderr);
        AssertOffline(cli);
    }

    [Fact]
    public async Task A_prefix_offers_the_root_commands_that_start_with_it()
    {
        using CliHarness cli = new();
        Command root = Root(cli);

        await Complete(cli, "kyberware l");
        Assert.Equal(
            new[] { "login", "logout", "links" }.Select(name => Line(name, Sub(root, name).Description)),
            CompletionFixtures.AnswerLines(cli.Stdout));

        cli.ClearOutput();
        await Complete(cli, "kyberware LI");
        Assert.Equal(["links"], CompletionFixtures.AnswerValues(cli.Stdout));
        AssertOffline(cli);
    }

    [Fact]
    public async Task A_dash_offers_the_root_options()
    {
        using CliHarness cli = new();

        await Complete(cli, "kyberware -");

        Assert.Equal(RootOptions, CompletionFixtures.AnswerValues(cli.Stdout));
        AssertOffline(cli);
    }

    [Fact]
    public async Task A_command_offers_its_own_options_first_then_help_and_the_globals_without_version()
    {
        using CliHarness cli = new();
        Command list = Find(cli, "links", "list");

        await Complete(cli, "kyberware links list --");

        string[] expected = list.Options.Where(option => !option.Hidden).Select(option => option.Name).Concat(InheritedOptions).ToArray();
        Assert.Equal(expected, CompletionFixtures.AnswerValues(cli.Stdout));
        Assert.DoesNotContain("--version", CompletionFixtures.AnswerValues(cli.Stdout));
        Option status = list.Options.Single(option => option.Name == "--status");
        Assert.Contains(Line("--status", status.Description), CompletionFixtures.AnswerLines(cli.Stdout));
        AssertOffline(cli);
    }

    [Fact]
    public async Task Output_offers_the_four_formats_in_lower_case()
    {
        using CliHarness cli = new();

        await Complete(cli, "kyberware --output ");
        Assert.Equal("table\njson\nyaml\ncsv\n", cli.Stdout);

        cli.ClearOutput();
        await Complete(cli, "kyberware --output j");
        Assert.Equal("json\n", cli.Stdout);
        AssertOffline(cli);
    }

    [Fact]
    public async Task A_flag_takes_no_value_so_the_root_commands_follow_it()
    {
        using CliHarness cli = new();

        await Complete(cli, "kyberware --json ");
        Assert.Equal(RootOrder, CompletionFixtures.AnswerValues(cli.Stdout));

        cli.ClearOutput();
        await Complete(cli, "kyberware --json -");
        Assert.Equal(RootOptions.Where(option => option != "--json"), CompletionFixtures.AnswerValues(cli.Stdout));
        AssertOffline(cli);
    }

    [Theory]
    [InlineData("kyberware --profile ")]
    [InlineData("kyberware profile use ")]
    [InlineData("kyberware links list --profile ")]
    public async Task Profiles_are_offered_with_their_servers_and_the_current_one_marked(string line)
    {
        using CliHarness cli = new();
        await CompletionFixtures.SeedProfilesAsync(cli);

        int exit = await Complete(cli, line);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(
            ["default\t" + CliHarness.Server + ", current", "staging\t" + CompletionFixtures.StagingServer],
            CompletionFixtures.AnswerLines(cli.Stdout));
        AssertOffline(cli);
    }

    [Fact]
    public async Task Profile_remove_completes_profile_names_by_prefix()
    {
        using CliHarness cli = new();
        await CompletionFixtures.SeedProfilesAsync(cli);

        await Complete(cli, "kyberware profile remove st");

        Assert.Equal(["staging"], CompletionFixtures.AnswerValues(cli.Stdout));
        AssertOffline(cli);
    }

    [Fact]
    public async Task After_the_profile_name_the_options_of_use_and_the_globals_follow()
    {
        using CliHarness cli = new();
        await CompletionFixtures.SeedProfilesAsync(cli);
        Command use = Find(cli, "profile", "use");

        await Complete(cli, "kyberware profile use default ");

        string[] expected = use.Options.Where(option => !option.Hidden).Select(option => option.Name).Concat(InheritedOptions).ToArray();
        Assert.Equal(expected, CompletionFixtures.AnswerValues(cli.Stdout));
        AssertOffline(cli);
    }

    [Fact]
    public async Task Server_offers_each_distinct_server_with_the_profiles_that_use_it()
    {
        using CliHarness cli = new();
        await CompletionFixtures.SeedProfilesAsync(cli);
        await cli.SeedProfileAsync("prod", CliHarness.Server, withKey: false, current: false);

        await Complete(cli, "kyberware --server ");

        Assert.Equal(
            [CliHarness.Server + "\tprofiles default, prod", CompletionFixtures.StagingServer + "\tprofile staging"],
            CompletionFixtures.AnswerLines(cli.Stdout));
        AssertOffline(cli);
    }

    [Fact]
    public async Task Without_a_config_file_no_profile_is_offered()
    {
        using CliHarness cli = new();

        int exit = await Complete(cli, "kyberware --profile ");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Stdout);
        Assert.Empty(cli.Stderr);
        Assert.False(cli.ConfigExists);
        AssertOffline(cli);
    }

    [Fact]
    public async Task A_corrupt_config_file_offers_no_profile_and_says_nothing()
    {
        using CliHarness cli = new();
        CompletionFixtures.WriteConfig(cli, "{ \"profiles\": ");

        int exit = await Complete(cli, "kyberware profile use ");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Stdout);
        Assert.Empty(cli.Stderr);
        AssertOffline(cli);
    }

    [Fact]
    public async Task Login_offers_its_credential_stores()
    {
        using CliHarness cli = new();

        await Complete(cli, "kyberware login --credential-store ");

        Assert.Equal(["keyring", "file"], CompletionFixtures.AnswerValues(cli.Stdout));
        AssertOffline(cli);
    }

    [Fact]
    public async Task Scopes_complete_after_their_colon_and_again_for_a_repeated_option()
    {
        using CliHarness cli = new();

        await Complete(cli, "kyberware keys create --scope links:");
        Assert.Equal(["links:read", "links:write"], CompletionFixtures.AnswerValues(cli.Stdout));

        cli.ClearOutput();
        await Complete(cli, "kyberware keys create --scope links:read --scope ");
        Assert.Equal(KeyScopes.All, CompletionFixtures.AnswerValues(cli.Stdout));
        AssertOffline(cli);
    }

    [Fact]
    public async Task Apps_add_completes_the_platform_and_nothing_for_the_bundle_id()
    {
        using CliHarness cli = new();

        await Complete(cli, "kyberware apps add ");
        Assert.Equal(["ios", "android"], CompletionFixtures.AnswerValues(cli.Stdout));

        cli.ClearOutput();
        await Complete(cli, "kyberware apps add ios ");
        Assert.Empty(cli.Stdout);
        AssertOffline(cli);
    }

    [Theory]
    [InlineData("kyberware links qr autumn -o ")]
    [InlineData("kyberware links qr autumn --file ")]
    [InlineData("kyberware links import ")]
    [InlineData("kyberware links import x --resume ")]
    [InlineData("kyberware links import x --report ")]
    [InlineData("kyberware links rules edit autumn --file ")]
    [InlineData("kyberware links create --rules-file ")]
    [InlineData("kyberware links qr autumn -o \"my")]
    public async Task A_path_asks_the_shell_for_file_names(string line)
    {
        using CliHarness cli = new();

        int exit = await Complete(cli, line);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(":files\n", cli.Stdout);
        AssertOffline(cli);
    }

    [Theory]
    [InlineData("kyberware links get ")]
    [InlineData("kyberware links create --domain ")]
    [InlineData("kyberware links -- ")]
    [InlineData("kyberware --output=js")]
    [InlineData("kyberware links create --title \"My")]
    [InlineData("kyberware apps add ios x")]
    public async Task Nothing_is_offered_where_the_cli_knows_no_value(string line)
    {
        using CliHarness cli = new();

        int exit = await Complete(cli, line);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Stdout);
        Assert.Empty(cli.Stderr);
        AssertOffline(cli);
    }

    [Fact]
    public async Task Login_offers_its_options_and_never_the_hidden_argument()
    {
        using CliHarness cli = new();
        Command login = Find(cli, "login");

        await Complete(cli, "kyberware login ");

        string[] expected = login.Options.Where(option => !option.Hidden).Select(option => option.Name).Concat(InheritedOptions).ToArray();
        Assert.Equal(expected, CompletionFixtures.AnswerValues(cli.Stdout));
        AssertOffline(cli);
    }

    [Fact]
    public async Task Completion_offers_the_four_shells_with_their_descriptions()
    {
        using CliHarness cli = new();
        Command completion = Find(cli, "completion");

        await Complete(cli, "kyberware completion ");

        Assert.Equal(
            new[] { "powershell", "bash", "zsh", "fish" }.Select(name => Line(name, Sub(completion, name).Description)),
            CompletionFixtures.AnswerLines(cli.Stdout));
        Assert.Contains("bash\tPrint the completion script for bash", CompletionFixtures.AnswerLines(cli.Stdout));
        AssertOffline(cli);
    }

    [Fact]
    public async Task A_response_file_word_is_not_read()
    {
        using CliHarness cli = new();
        string file = cli.WriteFile("args.txt", "links\n").Replace('\\', '/');

        await Complete(cli, "kyberware '@" + file + "' ");
        Assert.Equal(RootOrder, CompletionFixtures.AnswerValues(cli.Stdout));

        // As an argument of its own after the directive, the word is not read either.
        cli.ClearOutput();
        await cli.RunAsync(CompletionDirective.Token, "kyberware", "@" + file, string.Empty);
        Assert.Equal(RootOrder, CompletionFixtures.AnswerValues(cli.Stdout));
        AssertOffline(cli);
    }

    [Fact]
    public async Task A_key_in_the_line_is_never_echoed()
    {
        using CliHarness cli = new();

        await Complete(cli, "kyberware login " + CliHarness.ApiKey);
        await Complete(cli, "kyberware " + CliHarness.ApiKey);
        await Complete(cli, "kyberware links list --status " + CliHarness.ApiKey);

        AssertNoKey(cli);
        AssertOffline(cli);
    }

    [Theory]
    [InlineData("KYBERWARE_API_KEY=" + CliHarness.ApiKey + " kyberware l")]
    [InlineData("env KYBERWARE_API_KEY=" + CliHarness.ApiKey + " kyberware l")]
    public async Task An_inline_key_before_the_program_is_skipped_and_never_echoed(string line)
    {
        using CliHarness cli = new();

        int exit = await Complete(cli, line);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["login", "logout", "links"], CompletionFixtures.AnswerValues(cli.Stdout));
        AssertNoKey(cli);
        AssertOffline(cli);
    }

    [Theory]
    [InlineData("[complete]")]
    [InlineData("[complete:v2]")]
    [InlineData("[complete:]")]
    public async Task A_script_of_another_protocol_version_gets_exit_2_and_the_version_text(string directive)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync(directive, "kyberware l");

        AssertVersionMismatch(cli, exit);
    }

    [Fact]
    public async Task Two_directives_get_exit_2_and_the_version_text()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync(CompletionDirective.Token, CompletionDirective.Token, "kyberware l");

        AssertVersionMismatch(cli, exit);
    }

    [Fact]
    public async Task Several_line_arguments_are_joined_with_spaces()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync(CompletionDirective.Token, "kyberware", "links", "li");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(["list"], CompletionFixtures.AnswerValues(cli.Stdout));
        AssertOffline(cli);
    }

    [Fact]
    public async Task No_line_is_the_empty_line()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync(CompletionDirective.Token);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Stdout);
        Assert.Empty(cli.Stderr);
        AssertOffline(cli);
    }

    [Theory]
    [InlineData("kyberware ")]
    [InlineData("kyberware -")]
    [InlineData("kyberware links list --")]
    [InlineData("kyberware links rules add autumn --channel ")]
    [InlineData("kyberware completion ")]
    public async Task The_answer_is_ascii_with_line_feeds_only(string line)
    {
        using CliHarness cli = new();

        await Complete(cli, line);

        Assert.NotEmpty(cli.Stdout);
        Assert.All(cli.Stdout, character => Assert.True(character < 0x80, "The answer holds a character outside ASCII."));
        Assert.DoesNotContain("\r", cli.Stdout, StringComparison.Ordinal);
        Assert.EndsWith("\n", cli.Stdout, StringComparison.Ordinal);
        AssertOffline(cli);
    }

    private static Task<int> Complete(CliHarness cli, string line) => cli.RunAsync(CompletionDirective.Token, line);

    private static string Line(string value, string? description) =>
        CompletionProtocol.Describe(description) is { } text ? value + "\t" + text : value;

    private static Command Root(CliHarness cli) => cli.CreateContext().Parse.RootCommandResult.Command;

    private static Command Sub(Command command, string name) => command.Subcommands.Single(subcommand => subcommand.Name == name);

    private static Command Find(CliHarness cli, params string[] path)
    {
        Command command = Root(cli);
        foreach (string name in path)
        {
            command = Sub(command, name);
        }

        return command;
    }

    private static void AssertOffline(CliHarness cli)
    {
        Assert.Empty(cli.Requests);
        Assert.Empty(cli.RequestedStoreKinds);
    }

    private static void AssertNoKey(CliHarness cli)
    {
        Assert.DoesNotContain(CliHarness.ApiKey, cli.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(CliHarness.SecretPart, cli.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain(CliHarness.ApiKey, cli.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(CliHarness.SecretPart, cli.Stderr, StringComparison.Ordinal);
    }

    private static void AssertVersionMismatch(CliHarness cli, int exit)
    {
        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Empty(cli.Stdout);
        Assert.Equal(
            [StatusSymbols.Error + " " + CompletionDirectiveAction.VersionMessage, "  " + CompletionDirectiveAction.VersionHint],
            cli.StderrLines);
        Assert.Equal("This completion script was made for another version of the Kyberware CLI.", CompletionDirectiveAction.VersionMessage);
        Assert.Equal("Load the script of this version: `kyberware completion --help` shows how.", CompletionDirectiveAction.VersionHint);
        AssertOffline(cli);
    }
}
