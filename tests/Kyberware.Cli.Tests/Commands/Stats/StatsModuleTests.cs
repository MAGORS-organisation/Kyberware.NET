using System.CommandLine.Completions;

using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Commands.Stats;

public sealed class StatsModuleTests
{
    private static readonly string[] Window = ["--from", "--to", "--last"];

    private static readonly string[] Filters = ["--link", "--domain", "--template", "--country", "--platform", "--include-bots"];

    private static readonly string[] Dimensions =
    [
        "country", "region", "platform", "os-family", "device-class", "channel", "language", "referrer-host", "decision", "link", "template", "ab-variant",
    ];

    [Fact]
    public void The_stats_group_holds_its_commands_in_help_order_with_the_descriptions_of_the_spec()
    {
        using CliHarness cli = new();
        Command stats = Find(cli, "stats");

        Assert.Equal("Show the clicks, installs and conversions of the workspace.", stats.Description);
        Assert.Equal(["summary", "breakdown", "funnel", "quality", "export"], stats.Subcommands.Select(command => command.Name).ToArray());
        Dictionary<string, string?> descriptions =
            stats.Subcommands.ToDictionary(command => command.Name, command => command.Description, StringComparer.Ordinal);
        Assert.Equal("Show the totals of a period with their curve, compared with the period before.", descriptions["summary"]);
        Assert.Equal("Rank the clicks and installs of a period by one dimension, such as country, channel or link.", descriptions["breakdown"]);
        Assert.Equal("Show how the clicks of a period became installs, attributed installs and conversions.", descriptions["funnel"]);
        Assert.Equal("Show how many installs were matched with certainty, estimated or not matched.", descriptions["quality"]);
        Assert.Equal("Save a report of a period as a CSV or Parquet file.", descriptions["export"]);
    }

    [Fact]
    public void Every_command_offers_its_options_in_help_order()
    {
        using CliHarness cli = new();

        Assert.Equal([.. Window, .. Filters, "--grain"], OptionNames(Find(cli, "stats", "summary")));
        Assert.Equal([.. Window, .. Filters, "--limit"], OptionNames(Find(cli, "stats", "breakdown")));
        Assert.Equal([.. Window, .. Filters], OptionNames(Find(cli, "stats", "funnel")));
        Assert.Equal(
            [.. Window, "--link", "--domain", "--template", "--platform", "--country", "--include-bots"],
            OptionNames(Find(cli, "stats", "quality")));
        Assert.Equal(
            ["--report", "--dimension", "--grain", "--limit", "--format", "--file", "--force", .. Window, .. Filters],
            OptionNames(Find(cli, "stats", "export")));
    }

    [Fact]
    public void The_own_options_carry_the_texts_of_the_spec()
    {
        using CliHarness cli = new();
        Command summary = Find(cli, "stats", "summary");
        Command breakdown = Find(cli, "stats", "breakdown");
        Command export = Find(cli, "stats", "export");

        Argument dimension = Assert.Single(breakdown.Arguments);
        Assert.Equal("dimension", dimension.Name);
        Assert.Equal(
            "What to rank by: country, region, platform, os-family, device-class, channel, language, referrer-host, decision, link, template or ab-variant.",
            dimension.Description);
        Assert.Equal(
            "Bucket size of the curve: hour, day, week or month, in UTC (weeks start on Monday). Default: hour up to 36 hours, day up to 36 days, week up to 36 weeks, else month.",
            OptionOf(summary, "--grain").Description);
        Assert.Equal("How many values to show, from 1 to 5000. Default: 10.", OptionOf(breakdown, "--limit").Description);
        Assert.Equal(
            "Which report: timeseries (clicks, installs and conversions per bucket), breakdown (one row per value of --dimension) or quality (installs per match type). Default: timeseries, or breakdown with --dimension.",
            OptionOf(export, "--report").Description);
        Assert.Equal(
            "The dimension of the breakdown report: country, region, platform, os-family, device-class, channel, language, referrer-host, decision, link, template or ab-variant.",
            OptionOf(export, "--dimension").Description);
        Assert.Equal(
            "Bucket size of the timeseries report: hour, day, week or month, in UTC (weeks start on Monday). Default: day.",
            OptionOf(export, "--grain").Description);
        Assert.Equal(
            "Most rows of the breakdown report, from 1 to 100000. Default: as many as the server allows (5000 unless its operator changed that).",
            OptionOf(export, "--limit").Description);
        Assert.Equal("The file format: csv or parquet. Default: from the file name, else csv.", OptionOf(export, "--format").Description);
        Assert.Equal(
            "Where to save the report; - writes it to standard output. Default: a name such as kyberware-timeseries-day-20261105-20261205.csv in the current directory. "
                + LocalFiles.StandardStreamHelp,
            OptionOf(export, "--file").Description);
        Assert.Contains("-o", OptionOf(export, "--file").Aliases);
        Assert.Equal("Replace the file when it exists.", OptionOf(export, "--force").Description);
    }

    [Fact]
    public void The_click_filters_of_quality_are_hidden_and_carry_the_filter_texts()
    {
        using CliHarness cli = new();
        Command quality = Find(cli, "stats", "quality");

        Option country = OptionOf(quality, "--country");
        Option bots = OptionOf(quality, "--include-bots");

        Assert.True(country.Hidden);
        Assert.True(bots.Hidden);
        Assert.Equal(
            "Count only the clicks from this country, for example SK. What else it narrows depends on the report.",
            country.Description);
        Assert.Equal("Count the clicks of crawlers and bots too.", bots.Description);
        Assert.All(
            quality.Options.Where(option => option.Name is not ("--country" or "--include-bots")),
            option => Assert.False(option.Hidden));
    }

    [Theory]
    [InlineData("summary", "--grain <hour|day|week|month>")]
    [InlineData("breakdown", "<dimension>")]
    [InlineData("breakdown", "--limit <n>")]
    [InlineData("export", "--report <timeseries|breakdown|quality>")]
    [InlineData("export", "--dimension <dimension>")]
    [InlineData("export", "--grain <hour|day|week|month>")]
    [InlineData("export", "--limit <n>")]
    [InlineData("export", "--format <csv|parquet>")]
    [InlineData("export", "-o, --file <path|->")]
    [InlineData("export", "--force")]
    [InlineData("funnel", "--platform <platform>")]
    public async Task Help_shows_the_value_names(string name, string label)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("stats", name, "--help");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(label, cli.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("<country|", cli.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("<ios|", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Help_lists_the_stats_commands_in_order()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("stats", "--help");

        Assert.Equal(ExitCodes.Success, exit);
        int[] positions = new[] { "summary", "breakdown", "funnel", "quality", "export" }
            .Select(name => Array.FindIndex(cli.StdoutLines, line => line.TrimStart().StartsWith(name + " ", StringComparison.Ordinal)))
            .ToArray();
        Assert.All(positions, position => Assert.True(position >= 0, "A stats command is missing from the help."));
        Assert.Equal(positions.Order().ToArray(), positions);
    }

    [Fact]
    public async Task The_group_alone_is_a_usage_error()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("stats");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public void The_dimension_completes_to_the_twelve_names()
    {
        using CliHarness cli = new();
        Command breakdown = Find(cli, "stats", "breakdown");
        Command export = Find(cli, "stats", "export");

        string[] expected = [.. Dimensions.Order(StringComparer.Ordinal)];
        Assert.Equal(expected, Completions(cli, Assert.Single(breakdown.Arguments).CompletionSources, "stats", "breakdown", string.Empty));
        Assert.Equal(expected, Completions(cli, OptionOf(export, "--dimension").CompletionSources, "stats", "export", "--dimension", string.Empty));
    }

    [Fact]
    public void The_grains_reports_and_formats_complete_to_their_values()
    {
        using CliHarness cli = new();
        Command summary = Find(cli, "stats", "summary");
        Command export = Find(cli, "stats", "export");

        Assert.Equal(
            ["day", "hour", "month", "week"],
            Completions(cli, OptionOf(summary, "--grain").CompletionSources, "stats", "summary", "--grain", string.Empty));
        Assert.Equal(
            ["day", "hour", "month", "week"],
            Completions(cli, OptionOf(export, "--grain").CompletionSources, "stats", "export", "--grain", string.Empty));
        Assert.Equal(
            ["breakdown", "quality", "timeseries"],
            Completions(cli, OptionOf(export, "--report").CompletionSources, "stats", "export", "--report", string.Empty));
        Assert.Equal(
            ["csv", "parquet"],
            Completions(cli, OptionOf(export, "--format").CompletionSources, "stats", "export", "--format", string.Empty));
        Assert.Equal(
            ["android", "bot", "desktop", "ios", "other", "unknown"],
            Completions(cli, OptionOf(summary, "--platform").CompletionSources, "stats", "summary", "--platform", string.Empty));
    }

    private static string[] Completions(
        CliHarness cli,
        IEnumerable<Func<CompletionContext, IEnumerable<CompletionItem>>> sources,
        params string[] args)
    {
        CompletionContext context = cli.CreateContext(args).Parse.GetCompletionContext();
        return
        [
            .. sources
                .SelectMany(source => source(context))
                .Select(item => item.Label)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
    }

    private static string[] OptionNames(Command command) => [.. command.Options.Select(option => option.Name)];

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
