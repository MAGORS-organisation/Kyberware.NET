using System.CommandLine;

using Kyberware.Cli.Overview;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Overview;

/// <summary>
/// The commands that <c>status</c> names in its hints exist in the command tree under exactly these names, as commands
/// with an action of their own (part 7 index §1.12).
/// </summary>
public sealed class StatusCommandNamesTests
{
    [Theory]
    [InlineData(HealthChecks.DeliveriesCommand, "list")]
    [InlineData(HealthChecks.AbuseCommand, "reports")]
    public void A_command_that_status_names_is_a_command_of_the_tree(string command, string name)
    {
        using CliHarness cli = new();
        string[] words = command.Split(' ');

        ParseResult parse = cli.CreateContext(words[1..]).Parse;

        Assert.Equal("kyberware", words[0]);
        Assert.Empty(parse.Errors);
        Assert.Equal(name, parse.CommandResult.Command.Name);
        Assert.NotNull(parse.CommandResult.Command.Action);
    }
}
