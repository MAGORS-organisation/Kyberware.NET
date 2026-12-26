using System.CommandLine.Completions;

namespace Kyberware.Cli.Tests.Commands.Abuse;

public sealed class AbuseHelpTests
{
    [Fact]
    public void The_abuse_group_holds_its_commands_in_help_order_with_the_descriptions_of_the_spec()
    {
        using CliHarness cli = new();
        Command abuse = Find(cli, "abuse");

        Assert.Equal(
            "Read the abuse reports against your links. The instance operator also decides them and quarantines links.",
            abuse.Description);
        Assert.Equal(["reports", "queue", "decide", "quarantine", "release"], abuse.Subcommands.Select(command => command.Name).ToArray());
        Dictionary<string, string?> descriptions =
            abuse.Subcommands.ToDictionary(command => command.Name, command => command.Description, StringComparer.Ordinal);
        Assert.Equal("List the abuse reports filed against the links of the workspace.", descriptions["reports"]);
        Assert.Equal("List the abuse reports of every workspace on the server. Instance operator only.", descriptions["queue"]);
        Assert.Equal("Record a decision on an abuse report. Instance operator only.", descriptions["decide"]);
        Assert.Equal(
            "Withdraw a link of any workspace from service. Asks first unless --yes is given. Instance operator only.",
            descriptions["quarantine"]);
        Assert.Equal(
            "Return a quarantined link to service. Asks first unless --yes is given. Instance operator only.",
            descriptions["release"]);
    }

    [Fact]
    public void The_privacy_group_holds_erase()
    {
        using CliHarness cli = new();
        Command privacy = Find(cli, "privacy");

        Assert.Equal("Handle data protection requests about the people who installed your apps.", privacy.Description);
        Command erase = Assert.Single(privacy.Subcommands);
        Assert.Equal("erase", erase.Name);
        Assert.Equal(
            "Erase the installs, attributions and SDK events of one install id. Asks you to type the id unless --yes is given.",
            erase.Description);
        Argument installId = Assert.Single(erase.Arguments);
        Assert.Equal("install-id", installId.Name);
        Assert.Equal("The install id the Kyberware SDK reported for one installation of your app.", installId.Description);
        Assert.Empty(erase.Options);
    }

    [Theory]
    [InlineData("reports")]
    [InlineData("queue")]
    public void Both_lists_carry_the_list_options(string name)
    {
        using CliHarness cli = new();
        Command list = Find(cli, "abuse", name);

        Assert.Equal(["--status", "--all", "--limit"], list.Options.Select(option => option.Name).ToArray());
        Assert.Equal(
            "List only the reports with this status: new, triaged, confirmed, rejected or resolved. Default: the open ones, new, triaged and confirmed.",
            OptionOf(list, "--status").Description);
        Assert.Equal("List the reports of every status, also the closed ones (rejected and resolved).", OptionOf(list, "--all").Description);
        Assert.Equal(
            "How many reports to read per status, 1 to 10000. The server lists the oldest first. Default: 200.",
            OptionOf(list, "--limit").Description);
        Assert.Empty(list.Arguments);
    }

    [Fact]
    public void Decide_carries_its_argument_and_options()
    {
        using CliHarness cli = new();
        Command decide = Find(cli, "abuse", "decide");

        Argument report = Assert.Single(decide.Arguments);
        Assert.Equal("report", report.Name);
        Assert.Equal("The abuse report: its id or the last 8 characters of its id.", report.Description);
        Assert.Equal(["--decision", "--note"], decide.Options.Select(option => option.Name).ToArray());
        Assert.Equal(
            "The decision: triaged (looked at, not closed yet), confirmed (well founded), rejected (not well founded) or resolved (acted on and closed).",
            OptionOf(decide, "--decision").Description);
        Assert.Equal(
            "What was decided and why, 1 to 4000 characters: the statement of reasons. The workspace that owns the link can read it.",
            OptionOf(decide, "--note").Description);
    }

    [Fact]
    public void Quarantine_and_release_carry_the_link_id_and_their_own_reason_help()
    {
        using CliHarness cli = new();
        Command quarantine = Find(cli, "abuse", "quarantine");
        Command release = Find(cli, "abuse", "release");

        foreach (Command command in new[] { quarantine, release })
        {
            Argument linkId = Assert.Single(command.Arguments);
            Assert.Equal("link-id", linkId.Name);
            Assert.Equal("The link id as the abuse queue shows it, for example 7319422148110589953.", linkId.Description);
            Assert.Equal(["--reason"], command.Options.Select(option => option.Name).ToArray());
        }

        Assert.Equal(
            "Why the link is withdrawn, 1 to 1000 characters. It goes to the audit log and, in the link.quarantined webhook event, "
                + "to the workspace that owns the link. A link that is already quarantined stays as it is, and no event is sent.",
            OptionOf(quarantine, "--reason").Description);
        Assert.Equal(
            "Why the quarantine is lifted, 1 to 1000 characters. It goes to the audit log and, in the link.released webhook event, "
                + "to the workspace that owns the link. A link that is not quarantined stays as it is, and no event is sent.",
            OptionOf(release, "--reason").Description);
    }

    [Theory]
    [InlineData("reports", "--status <status>", "--limit <n>")]
    [InlineData("queue", "--status <status>", "--limit <n>")]
    [InlineData("decide", "--decision <decision>", "--note <text>")]
    [InlineData("quarantine", "--reason <text>", "<link-id>")]
    [InlineData("release", "--reason <text>", "<link-id>")]
    public async Task Help_shows_the_value_names(string name, string first, string second)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("abuse", name, "--help");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(first, cli.Stdout, StringComparison.Ordinal);
        Assert.Contains(second, cli.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("<new|", cli.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("<triaged|", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Help_lists_the_abuse_commands_in_order()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("abuse", "--help");

        Assert.Equal(ExitCodes.Success, exit);
        int[] positions = new[] { "reports", "queue", "decide", "quarantine", "release" }
            .Select(name => Array.FindIndex(cli.StdoutLines, line => line.TrimStart().StartsWith(name + " ", StringComparison.Ordinal)))
            .ToArray();
        Assert.All(positions, position => Assert.True(position >= 0, "An abuse command is missing from the help."));
        Assert.Equal(positions.Order().ToArray(), positions);
    }

    [Theory]
    [InlineData("abuse")]
    [InlineData("privacy")]
    public async Task A_group_alone_is_a_usage_error(string group)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync(group);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("reports")]
    [InlineData("queue")]
    public void The_status_completes_to_every_status(string name)
    {
        using CliHarness cli = new();

        Assert.Equal(
            ["confirmed", "new", "rejected", "resolved", "triaged"],
            Completions(cli, OptionOf(Find(cli, "abuse", name), "--status"), "abuse", name, "--status", string.Empty));
    }

    [Fact]
    public void The_decision_completes_to_the_decisions()
    {
        using CliHarness cli = new();

        Assert.Equal(
            ["confirmed", "rejected", "resolved", "triaged"],
            Completions(cli, OptionOf(Find(cli, "abuse", "decide"), "--decision"), "abuse", "decide", "3a2c1d57", "--decision", string.Empty));
    }

    private static string[] Completions(CliHarness cli, Option option, params string[] args)
    {
        CompletionContext context = cli.CreateContext(args).Parse.GetCompletionContext();
        return option.CompletionSources
            .SelectMany(source => source(context))
            .Select(item => item.Label)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    private static Option OptionOf(Command command, string name) => command.Options.Single(option => option.Name == name);

    private static Command Find(CliHarness cli, params string[] path)
    {
        Command command = cli.CreateContext().Parse.RootCommandResult.Command;
        foreach (string name in path)
        {
            command = command.Subcommands.Single(candidate => candidate.Name == name);
        }

        return command;
    }
}
