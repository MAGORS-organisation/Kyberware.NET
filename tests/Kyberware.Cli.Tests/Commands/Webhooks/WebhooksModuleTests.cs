using System.CommandLine.Completions;

namespace Kyberware.Cli.Tests.Commands.Webhooks;

public sealed class WebhooksModuleTests
{
    [Fact]
    public void The_webhooks_group_holds_its_commands_in_help_order_with_the_descriptions_of_the_spec()
    {
        using CliHarness cli = new();
        Command webhooks = Find(cli, "webhooks");

        Assert.Equal(
            "Send the events of your workspace to your own HTTPS endpoints, and check their deliveries.",
            webhooks.Description);
        Assert.Equal(["list", "add", "remove", "test", "deliveries"], webhooks.Subcommands.Select(command => command.Name).ToArray());
        Dictionary<string, string?> descriptions =
            webhooks.Subcommands.ToDictionary(command => command.Name, command => command.Description, StringComparer.Ordinal);
        Assert.Equal("List the webhooks of the workspace, newest first.", descriptions["list"]);
        Assert.Equal("Add a webhook for the events you choose. Its signing secret is shown once.", descriptions["add"]);
        Assert.Equal(
            "Switch a webhook off for good. Its delivery history stays. Asks you to type its host unless --yes is given.",
            descriptions["remove"]);
        Assert.Equal("Send one signed test event to a webhook now and show how its endpoint answered.", descriptions["test"]);
        Assert.Equal("Check the deliveries of your webhooks and send failed ones again.", descriptions["deliveries"]);
    }

    [Fact]
    public void The_deliveries_group_holds_list_replay_and_replay_dead()
    {
        using CliHarness cli = new();
        Command deliveries = Find(cli, "webhooks", "deliveries");

        Assert.Equal(["list", "replay", "replay-dead"], deliveries.Subcommands.Select(command => command.Name).ToArray());
        Dictionary<string, string?> descriptions =
            deliveries.Subcommands.ToDictionary(command => command.Name, command => command.Description, StringComparer.Ordinal);
        Assert.Equal("List the recent deliveries, newest first.", descriptions["list"]);
        Assert.Equal("Send one delivery that failed or was given up again.", descriptions["replay"]);
        Assert.Equal("Send the given-up deliveries of the active webhooks again.", descriptions["replay-dead"]);
    }

    [Fact]
    public void The_arguments_and_options_carry_their_help_texts()
    {
        using CliHarness cli = new();

        Command add = Find(cli, "webhooks", "add");
        Assert.Equal(
            "The HTTPS address that receives the events, for example https://hooks.example.com/kyberware.",
            add.Arguments.Single().Description);
        Assert.Equal(
            "An event to send: attribution.created, link.created, link.updated, link.quarantined, link.released,"
                + " domain.verification_failed or webhook.test. Repeat the option or separate events with commas. Required.",
            OptionOf(add, "--event").Description);
        Assert.Equal("The webhook: its id, the last 8 characters of its id, its URL, or the host of its URL.", Find(cli, "webhooks", "remove").Arguments.Single().Description);
        Assert.Equal("The webhook: its id, the last 8 characters of its id, its URL, or the host of its URL.", Find(cli, "webhooks", "test").Arguments.Single().Description);
        Assert.Equal("Include removed webhooks.", OptionOf(Find(cli, "webhooks", "list"), "--all").Description);

        Command list = Find(cli, "webhooks", "deliveries", "list");
        Assert.Equal(
            "Show only the deliveries of this webhook: its id, the last 8 characters of its id, its URL, or the host of its URL.",
            OptionOf(list, "--webhook").Description);
        Assert.Equal(
            "Show only the deliveries in this state: failed (given up or retrying), given-up, retrying, waiting or delivered.",
            OptionOf(list, "--status").Description);
        Assert.Equal(
            "Read this many of the newest deliveries, from 1 to 10000; the other options filter them. Default: 100.",
            OptionOf(list, "--limit").Description);
        Assert.Equal("Include the deliveries of removed webhooks.", OptionOf(list, "--all").Description);
        Assert.Equal(
            "Show the exact body of each delivery: in json, yaml and csv, and below the table.",
            OptionOf(list, "--payload").Description);

        Assert.Equal(
            "The delivery: its id or the last 8 characters of its id.",
            Find(cli, "webhooks", "deliveries", "replay").Arguments.Single().Description);
        Command replayDead = Find(cli, "webhooks", "deliveries", "replay-dead");
        Assert.Equal(
            "Send again only the given-up deliveries of this webhook: its id, the last 8 characters of its id, its URL, or the host of its URL.",
            OptionOf(replayDead, "--webhook").Description);
        Assert.Equal(
            "Send at most this many deliveries again, from 1 to 10000, newest first. Default: 10000.",
            OptionOf(replayDead, "--limit").Description);
    }

    [Fact]
    public async Task Help_lists_the_webhook_commands_in_order()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("webhooks", "--help");

        Assert.Equal(ExitCodes.Success, exit);
        AssertInOrder(cli.StdoutLines, "list", "add", "remove", "test", "deliveries");
    }

    [Fact]
    public async Task Help_lists_the_delivery_commands_in_order()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("webhooks", "deliveries", "--help");

        Assert.Equal(ExitCodes.Success, exit);
        AssertInOrder(cli.StdoutLines, "list", "replay", "replay-dead");
    }

    [Fact]
    public async Task Help_labels_the_values_without_listing_the_completions()
    {
        using CliHarness cli = new();

        Assert.Equal(ExitCodes.Success, await cli.RunAsync("webhooks", "add", "--help"));
        Assert.Contains("--event <event>", cli.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("<attribution.created|", cli.Stdout, StringComparison.Ordinal);

        cli.ClearOutput();
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("webhooks", "deliveries", "list", "--help"));
        Assert.Contains("--status <status>", cli.Stdout, StringComparison.Ordinal);
        Assert.Contains("--limit <n>", cli.Stdout, StringComparison.Ordinal);
        Assert.Contains("--webhook <webhook>", cli.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("<failed|", cli.Stdout, StringComparison.Ordinal);

        cli.ClearOutput();
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("webhooks", "deliveries", "replay-dead", "--help"));
        Assert.Contains("--limit <n>", cli.Stdout, StringComparison.Ordinal);
        Assert.Contains("--webhook <webhook>", cli.Stdout, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("webhooks")]
    [InlineData("webhooks deliveries")]
    public async Task A_group_alone_is_a_usage_error(string line)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync(line.Split(' '));

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public void The_event_option_completes_to_the_seven_event_names_in_order()
    {
        using CliHarness cli = new();
        Option option = OptionOf(Find(cli, "webhooks", "add"), "--event");

        Assert.Equal(
            [
                "attribution.created",
                "link.created",
                "link.updated",
                "link.quarantined",
                "link.released",
                "domain.verification_failed",
                "webhook.test",
            ],
            Completions(cli, option, "webhooks", "add", "https://hooks.example.com/kyberware", "--event", ""));
    }

    [Fact]
    public void The_status_option_completes_to_the_five_words()
    {
        using CliHarness cli = new();
        Option option = OptionOf(Find(cli, "webhooks", "deliveries", "list"), "--status");

        Assert.Equal(
            ["failed", "given-up", "retrying", "waiting", "delivered"],
            Completions(cli, option, "webhooks", "deliveries", "list", "--status", ""));
    }

    private static string[] Completions(CliHarness cli, Option option, params string[] args)
    {
        ParseResult parse = cli.CreateContext(args).Parse;
        CompletionContext context = parse.GetCompletionContext();
        return option.CompletionSources
            .SelectMany(source => source(context))
            .Select(item => item.Label)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private static void AssertInOrder(string[] lines, params string[] names)
    {
        int[] positions = names
            .Select(name => Array.FindIndex(lines, line => line.TrimStart().StartsWith(name + " ", StringComparison.Ordinal)))
            .ToArray();
        Assert.All(positions, position => Assert.True(position >= 0, "A command is missing from the help."));
        Assert.Equal(positions.Order().ToArray(), positions);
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
