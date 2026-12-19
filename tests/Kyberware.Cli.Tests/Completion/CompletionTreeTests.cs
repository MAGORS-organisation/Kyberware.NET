using System.CommandLine.Completions;

using Kyberware.Cli.Completion;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Completion;

/// <summary>
/// Checks the whole command tree, every part's commands included, so the checks run again after every merge: names and
/// values completion may write, and a completion run for every command that never reaches the server or a store.
/// </summary>
public sealed class CompletionTreeTests
{
    [Fact]
    public void Every_visible_command_and_option_has_a_safe_name()
    {
        using CliHarness cli = new();
        Command root = cli.CreateContext().Parse.RootCommandResult.Command;

        foreach ((Command command, string path) in VisibleCommands(root, "kyberware"))
        {
            if (command != root)
            {
                Assert.True(CompletionProtocol.IsSafeCommandName(command.Name), path + " is not a safe command name.");
            }

            foreach (Option option in command.Options.Where(option => !option.Hidden))
            {
                Assert.True(CompletionProtocol.IsSafeOptionName(option.Name), path + " " + option.Name + " is not a safe option name.");
            }
        }
    }

    [Fact]
    public async Task Every_value_of_every_completion_source_is_safe()
    {
        using CliHarness cli = new();
        await CompletionFixtures.SeedProfilesAsync(cli);
        Command root = cli.CreateContext().Parse.RootCommandResult.Command;
        int values = 0;

        foreach ((Command command, string path) in VisibleCommands(root, "kyberware"))
        {
            foreach (Option option in command.Options.Where(option => !option.Hidden && !IsBoolean(option.ValueType)))
            {
                foreach (CompletionItem item in Items(option.CompletionSources))
                {
                    values++;
                    Assert.True(CompletionProtocol.IsSafeValue(item.Label), path + " " + option.Name + " offers an unsafe value.");
                }
            }

            foreach (Argument argument in command.Arguments.Where(argument => !argument.Hidden && !IsBoolean(argument.ValueType)))
            {
                foreach (CompletionItem item in Items(argument.CompletionSources))
                {
                    values++;
                    Assert.True(CompletionProtocol.IsSafeValue(item.Label), path + " <" + argument.Name + "> offers an unsafe value.");
                }
            }
        }

        Assert.True(values > 0, "No completion source offered any value.");
        Assert.Empty(cli.Requests);
        Assert.Empty(cli.RequestedStoreKinds);
    }

    [Fact]
    public async Task Completing_every_command_and_every_option_value_sends_no_request_and_asks_no_store()
    {
        using CliHarness cli = new();
        await CompletionFixtures.SeedProfilesAsync(cli);
        Command root = cli.CreateContext().Parse.RootCommandResult.Command;
        List<string> lines = [];
        foreach ((Command command, string path) in VisibleCommands(root, "kyberware"))
        {
            lines.Add(path + " -");
            lines.Add(path + " ");

            // Every option once: a command's own options here, the recursive globals with the root.
            foreach (Option option in command.Options.Where(option => !option.Hidden && TakesValue(option)))
            {
                lines.Add(path + " " + option.Name + " ");
            }
        }

        foreach (string line in lines)
        {
            cli.ClearOutput();

            int exit = await cli.RunAsync(CompletionDirective.Token, line);

            if (exit != ExitCodes.Success)
            {
                Assert.Fail("Completing `" + line + "` ended with exit code " + exit + ": " + cli.Stderr);
            }

            Assert.Empty(cli.Stderr);
        }

        Assert.Empty(cli.Requests);
        Assert.Empty(cli.RequestedStoreKinds);
    }

    [Theory]
    [InlineData("profile use", "name", "name")]
    [InlineData("profile remove", "name", "name")]
    [InlineData("apps add", "platform", "platform")]
    public void The_help_names_of_arguments_with_values_are_pinned(string path, string name, string helpName)
    {
        using CliHarness cli = new();
        Command root = cli.CreateContext().Parse.RootCommandResult.Command;
        Command? command = CompletionSymbols.FindCommand(root, path.Split(' '));
        Assert.NotNull(command);
        Argument? argument = CompletionSymbols.FindArgument(command, name);
        Assert.NotNull(argument);

        Assert.Equal(helpName, argument.HelpName);
        Assert.NotEmpty(argument.CompletionSources);
    }

    [Fact]
    public async Task Help_of_profile_use_reads_no_config_file()
    {
        using CliHarness cli = new();

        Assert.Equal(ExitCodes.Success, await cli.RunAsync("profile", "use", "--help"));
        string withoutConfig = cli.Stdout;
        Assert.Contains("<name>", withoutConfig, StringComparison.Ordinal);

        await CompletionFixtures.SeedProfilesAsync(cli);
        cli.ClearOutput();
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("profile", "use", "--help"));
        Assert.Equal(withoutConfig, cli.Stdout);

        CompletionFixtures.WriteConfig(cli, "{ corrupt");
        cli.ClearOutput();
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("profile", "use", "--help"));
        Assert.Equal(withoutConfig, cli.Stdout);
        Assert.Empty(cli.Stderr);
        Assert.DoesNotContain("default|staging", cli.Stdout, StringComparison.Ordinal);
    }

    private static IEnumerable<(Command Command, string Path)> VisibleCommands(Command command, string path)
    {
        yield return (command, path);
        foreach (Command subcommand in command.Subcommands.Where(subcommand => !subcommand.Hidden))
        {
            foreach ((Command Command, string Path) descendant in VisibleCommands(subcommand, path + " " + subcommand.Name))
            {
                yield return descendant;
            }
        }
    }

    private static bool IsBoolean(Type type) => type == typeof(bool) || type == typeof(bool?);

    private static bool TakesValue(Option option) => option.Arity.MaximumNumberOfValues > 0 && !IsBoolean(option.ValueType);

    private static List<CompletionItem> Items(List<Func<CompletionContext, IEnumerable<CompletionItem>>> sources) =>
        sources.SelectMany(source => source(CompletionContext.Empty)).ToList();
}
