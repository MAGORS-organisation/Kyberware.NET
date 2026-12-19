using Kyberware.Cli.Completion;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Completion;

public sealed class PathSymbolsTests
{
    [Theory]
    [InlineData("links import", "--report")]
    [InlineData("links import", "--resume")]
    [InlineData("links qr", "--file")]
    [InlineData("links rules edit", "--file")]
    [InlineData("links create", "--rules-file")]
    [InlineData("links templates create", "--rules-file")]
    [InlineData("links templates edit", "--rules-file")]
    public void The_path_options_of_parts_four_to_six_take_paths(string path, string name)
    {
        Option option = OptionOf(path, name);

        Assert.True(PathSymbols.IsPath(option));
        Assert.True(PathSymbols.IsPath((Symbol)option));
    }

    [Fact]
    public void The_file_argument_of_links_import_takes_a_path()
    {
        Argument argument = ArgumentOf("links import", "file");

        Assert.True(PathSymbols.IsPath(argument));
        Assert.True(PathSymbols.IsPath((Symbol)argument));
    }

    [Fact]
    public void Every_option_named_file_in_the_tree_takes_a_path()
    {
        List<Option> files = AllCommands(Root()).SelectMany(command => command.Options).Where(option => option.Name == "--file").ToList();

        Assert.NotEmpty(files);
        Assert.All(files, option => Assert.True(PathSymbols.IsPath(option)));
    }

    [Theory]
    [InlineData("links create", "--domain")]
    [InlineData("links list", "--status")]
    [InlineData("", "--server")]
    [InlineData("", "--profile")]
    [InlineData("", "--output")]
    public void Other_options_do_not_take_paths(string path, string name) =>
        Assert.False(PathSymbols.IsPath(OptionOf(path, name)));

    [Theory]
    [InlineData("links get", "link")]
    [InlineData("profile use", "name")]
    [InlineData("apps add", "platform")]
    public void Other_arguments_do_not_take_paths(string path, string name) =>
        Assert.False(PathSymbols.IsPath(ArgumentOf(path, name)));

    [Fact]
    public void Names_and_help_names_decide_on_small_symbols()
    {
        Assert.True(PathSymbols.IsPath(new Option<string>("--key-file")));
        Assert.True(PathSymbols.IsPath(new Option<string>("--to") { HelpName = "path|-" }));
        Assert.True(PathSymbols.IsPath(new Option<string>("--from") { HelpName = "report" }));
        Assert.True(PathSymbols.IsPath(new Option<string>("--in") { HelpName = "file" }));
        Assert.False(PathSymbols.IsPath(new Option<string>("--profile")));
        Assert.False(PathSymbols.IsPath(new Option<string>("--files")));
        Assert.False(PathSymbols.IsPath(new Option<string>("--to") { HelpName = "paths" }));
        Assert.True(PathSymbols.IsPath(new Argument<string>("path")));
        Assert.True(PathSymbols.IsPath(new Argument<string>("input") { HelpName = "file|-" }));
        Assert.False(PathSymbols.IsPath(new Argument<string>("input") { HelpName = "report" }));
        Assert.False(PathSymbols.IsPath(new Command("file")));
    }

    private static Command Root()
    {
        using CliHarness cli = new();
        return cli.CreateContext().Parse.RootCommandResult.Command;
    }

    private static Command CommandOf(string path)
    {
        Command? command = CompletionSymbols.FindCommand(Root(), path.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        Assert.NotNull(command);
        return command;
    }

    private static Option OptionOf(string path, string name)
    {
        Option? option = CompletionSymbols.FindOption(CommandOf(path), name);
        Assert.NotNull(option);
        return option;
    }

    private static Argument ArgumentOf(string path, string name)
    {
        Argument? argument = CompletionSymbols.FindArgument(CommandOf(path), name);
        Assert.NotNull(argument);
        return argument;
    }

    private static IEnumerable<Command> AllCommands(Command command)
    {
        yield return command;
        foreach (Command subcommand in command.Subcommands)
        {
            foreach (Command descendant in AllCommands(subcommand))
            {
                yield return descendant;
            }
        }
    }
}
