using System.Text.RegularExpressions;

using Kyberware.Cli.Commands.Completion;
using Kyberware.Cli.Completion;
using Kyberware.Cli.Output;
using Kyberware.Cli.Tests.Completion;
using Kyberware.Cli.Tests.Output;

namespace Kyberware.Cli.Tests.Commands.Completion;

public sealed class CompletionScriptCommandTests
{
    /// <summary>The help texts of the four subcommands (part 7 index §1.2), word for word.</summary>
    private static readonly (string Name, string Description)[] Descriptions =
    [
        ("powershell", "Print the completion script for PowerShell. Load it with `kyberware completion powershell | Out-String | Invoke-Expression` in your profile."),
        ("bash", "Print the completion script for bash. Load it with `eval \"$(kyberware completion bash)\"` in ~/.bashrc."),
        ("zsh", "Print the completion script for zsh. Load it with `source <(kyberware completion zsh)` in ~/.zshrc, after compinit."),
        ("fish", "Print the completion script for fish. Save it once with `kyberware completion fish > ~/.config/fish/completions/kyberware.fish`."),
    ];

    [Theory]
    [InlineData("powershell", "# Kyberware CLI {0}: shell completion for PowerShell (Windows PowerShell 5.1 and PowerShell 7).")]
    [InlineData("bash", "# Kyberware CLI {0}: shell completion for bash.")]
    [InlineData("zsh", "# Kyberware CLI {0}: shell completion for zsh.")]
    [InlineData("fish", "# Kyberware CLI {0}: shell completion for fish.")]
    public async Task Each_shell_prints_its_script_with_the_version_line(string shell, string versionLine)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("completion", shell);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(Script(shell).Render(CliApplication.ProductVersion), cli.Stdout);
        string[] lines = cli.Stdout.Split('\n');
        string expected = versionLine.Replace("{0}", CliApplication.ProductVersion, StringComparison.Ordinal);
        if (shell == "zsh")
        {
            Assert.Equal("#compdef kyberware", lines[0]);
            Assert.Equal(expected, lines[1]);
        }
        else
        {
            Assert.Equal(expected, lines[0]);
        }

        Assert.Empty(cli.Stderr);
        Assert.Empty(cli.Requests);
        Assert.Empty(cli.RequestedStoreKinds);
    }

    [Theory]
    [InlineData("powershell")]
    [InlineData("bash")]
    [InlineData("zsh")]
    [InlineData("fish")]
    public async Task Each_script_is_ascii_with_line_feeds_one_final_line_feed_and_the_directive_once(string shell)
    {
        using CliHarness cli = new();

        await cli.RunAsync("completion", shell);

        string script = cli.Stdout;
        Assert.All(script, character => Assert.True(character < 0x80, "The script holds a character outside ASCII."));
        Assert.DoesNotContain("\r", script, StringComparison.Ordinal);
        Assert.EndsWith("\n", script, StringComparison.Ordinal);
        Assert.NotEqual('\n', script[^2]);
        Assert.Single(Regex.Matches(script, Regex.Escape(CompletionDirective.Token)));
        Assert.Equal("[complete:v1]", CompletionDirective.Token);
    }

    [Theory]
    [InlineData("powershell", "Register-ArgumentCompleter -Native -CommandName 'kyberware', 'kyberware.exe'")]
    [InlineData("bash", "complete -o default -F _kyberware kyberware kyberware.exe")]
    [InlineData("bash", "compopt -o nosort 2>/dev/null")]
    [InlineData("zsh", "compdef _kyberware kyberware")]
    [InlineData("zsh", "_describe -V 'kyberware' candidates")]
    [InlineData("fish", "complete -c kyberware -f --keep-order -a '(__kyberware_complete)'")]
    public async Task Each_script_registers_itself_and_keeps_the_order(string shell, string line)
    {
        using CliHarness cli = new();

        await cli.RunAsync("completion", shell);

        Assert.Contains(line, cli.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("powershell")]
    [InlineData("bash")]
    [InlineData("zsh")]
    [InlineData("fish")]
    public async Task Piped_output_is_the_script_alone(string shell)
    {
        using CliHarness cli = new();

        await cli.RunAsync("completion", shell);

        Assert.DoesNotContain(StatusSymbols.Info, cli.Stdout, StringComparison.Ordinal);
        Assert.Equal(Script(shell).Render(CliApplication.ProductVersion), cli.Stdout);
    }

    [Theory]
    [InlineData("powershell", "Load it in every new session: add `kyberware completion powershell | Out-String | Invoke-Expression` to your profile ($PROFILE).")]
    [InlineData("bash", "Load it in every new shell: add `eval \"$(kyberware completion bash)\"` to ~/.bashrc.")]
    [InlineData("zsh", "Load it in every new shell: add `source <(kyberware completion zsh)` to ~/.zshrc, after compinit.")]
    [InlineData("fish", "Load it in every new shell: save it once with `kyberware completion fish > ~/.config/fish/completions/kyberware.fish`.")]
    public async Task At_a_terminal_the_load_line_follows_the_script(string shell, string info)
    {
        using CliHarness cli = new() { Interactive = true };

        int exit = await cli.RunAsync("completion", shell);

        Assert.Equal(ExitCodes.Success, exit);
        string script = Script(shell).Render(CliApplication.ProductVersion);
        Assert.StartsWith(script, cli.Stdout, StringComparison.Ordinal);
        Assert.Equal([StatusSymbols.Info + " " + info], OutputCapture.Lines(cli.Stdout[script.Length..]));
        Assert.Equal(info, Script(shell).LoadInfo);
        Assert.Empty(cli.Stderr);
    }

    [Theory]
    [InlineData("bash", "--json")]
    [InlineData("bash", "--output", "json")]
    [InlineData("zsh", "--output", "yaml")]
    [InlineData("powershell", "--output", "csv")]
    [InlineData("fish", "--json")]
    public async Task A_machine_format_is_refused_with_exit_2_and_nothing_on_standard_output(string shell, params string[] format)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync(["completion", shell, .. format]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Empty(cli.Stdout);
        Assert.Equal(
            [
                StatusSymbols.Error + " The completion script is plain text, so it cannot be combined with --json or --output.",
                "  Run `kyberware completion " + shell + "` without --json and --output.",
            ],
            cli.StderrLines);
        Assert.Equal(
            "The completion script is plain text, so it cannot be combined with --json or --output.",
            CompletionScriptCommand.MachineFormatMessage);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("--output", "table")]
    [InlineData("--profile", "x")]
    [InlineData("--server", "https://x.example")]
    [InlineData("--verbose")]
    [InlineData("--no-color")]
    [InlineData("--yes")]
    public async Task Other_global_options_change_nothing(params string[] options)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync(["completion", "bash", .. options]);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(Script("bash").Render(CliApplication.ProductVersion), cli.Stdout);
        Assert.Empty(cli.Stderr);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task The_script_needs_no_profile_and_ignores_a_corrupt_config_file()
    {
        using CliHarness cli = new();
        CompletionFixtures.WriteConfig(cli, "{ corrupt");

        int exit = await cli.RunAsync("completion", "zsh");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(Script("zsh").Render(CliApplication.ProductVersion), cli.Stdout);
        Assert.Empty(cli.Stderr);
        Assert.Empty(cli.Requests);
        Assert.Empty(cli.RequestedStoreKinds);
    }

    [Fact]
    public async Task A_signed_in_profile_is_never_resolved()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();

        int exit = await cli.RunAsync("completion", "powershell");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Requests);
        Assert.Empty(cli.RequestedStoreKinds);
    }

    [Theory]
    [InlineData("completion")]
    [InlineData("completion", "cmd")]
    [InlineData("completion", "pwsh")]
    [InlineData("completion", "bash", "extra")]
    public async Task The_group_alone_an_unknown_shell_or_an_extra_argument_is_a_usage_error(params string[] args)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync(args);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Empty(cli.Stdout);
        Assert.Contains("  Run `kyberware completion" + (args.Length > 2 ? " bash" : string.Empty) + " --help` to see the usage.", cli.StderrLines);
    }

    [Fact]
    public async Task Help_lists_the_four_shells_in_order_with_their_descriptions()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("completion", "--help");

        Assert.Equal(ExitCodes.Success, exit);
        int[] positions = Descriptions
            .Select(entry => Array.FindIndex(cli.StdoutLines, line => line.TrimStart().StartsWith(entry.Name + " ", StringComparison.Ordinal)))
            .ToArray();
        Assert.All(positions, position => Assert.True(position >= 0, "A shell is missing from the help."));
        Assert.Equal(positions.Order().ToArray(), positions);

        // Without any white space, so a help column wrapped at a narrow console (even inside a long word) still matches.
        string help = Squash(cli.Stdout);
        foreach ((string Name, string Description) entry in Descriptions)
        {
            Assert.Contains(Squash(entry.Description), help, StringComparison.Ordinal);
        }

        Assert.Contains(Squash(CompletionModule.Description), help, StringComparison.Ordinal);
    }

    [Fact]
    public void The_subcommands_carry_the_help_texts_in_order()
    {
        using CliHarness cli = new();
        Command completion = cli.CreateContext().Parse.RootCommandResult.Command.Subcommands.Single(command => command.Name == "completion");

        Assert.Equal(Descriptions.Select(entry => entry.Name), completion.Subcommands.Select(command => command.Name));
        Assert.Equal(Descriptions.Select(entry => entry.Description), completion.Subcommands.Select(command => command.Description));
        Assert.All(completion.Subcommands, command => Assert.Empty(command.Arguments));
        Assert.All(completion.Subcommands, command => Assert.Empty(command.Options));
        Assert.Equal(Descriptions.Select(entry => entry.Name), ShellScripts.All.Select(script => script.Name));
    }

    [Fact]
    public void For_finds_the_script_of_each_shell()
    {
        Assert.Equal("powershell", ShellScripts.For(CompletionShell.PowerShell).Name);
        Assert.Equal("bash", ShellScripts.For(CompletionShell.Bash).Name);
        Assert.Equal("zsh", ShellScripts.For(CompletionShell.Zsh).Name);
        Assert.Equal("fish", ShellScripts.For(CompletionShell.Fish).Name);
        Assert.Throws<ArgumentOutOfRangeException>(() => ShellScripts.For((CompletionShell)42));
    }

    [Fact]
    public void Render_normalizes_line_endings_and_ends_with_exactly_one_line_feed()
    {
        ShellScript script = new(CompletionShell.Bash, "bash", "bash", "d", "i", "#\r\nline one\r\nline two\n\n\n");

        Assert.Equal("# Kyberware CLI 9.9.9: shell completion for bash.\n#\nline one\nline two\n", script.Render("9.9.9"));
        Assert.StartsWith(
            "#compdef kyberware\n# Kyberware CLI 9.9.9: shell completion for zsh.\n#\n",
            (script with { Shell = CompletionShell.Zsh, DisplayName = "zsh" }).Render("9.9.9"),
            StringComparison.Ordinal);
    }

    private static ShellScript Script(string name) => ShellScripts.All.Single(script => script.Name == name);

    private static string Squash(string text) => Regex.Replace(text, @"\s+", string.Empty);
}
