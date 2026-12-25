using System.CommandLine.Completions;

using Kyberware.Cli.Commands.Keys;
using Kyberware.Cli.Commands.Links.Tools;
using Kyberware.Cli.Completion;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Completion;

public sealed class LegacyCompletionValuesTests
{
    [Fact]
    public void Every_entry_finds_its_symbol_in_the_tree()
    {
        using CliHarness cli = new();
        CliContext context = cli.CreateContext();
        Command root = context.Parse.RootCommandResult.Command;

        Assert.All(LegacyCompletionValues.All, entry => Assert.NotNull(Find(root, context.Options, entry)));
    }

    [Theory]
    [InlineData("", "--output")]
    [InlineData("domains add", "--consent-mode")]
    [InlineData("domains edit", "--consent-mode")]
    [InlineData("keys create", "--role")]
    [InlineData("links import", "--format")]
    [InlineData("links import", "--from")]
    [InlineData("links qr", "--format")]
    [InlineData("links qr", "--ecc")]
    [InlineData("links test", "--platform")]
    [InlineData("links rules add", "--interstitial")]
    public void The_values_equal_the_ones_the_help_name_lists(string path, string name)
    {
        using CliHarness cli = new();
        CliContext context = cli.CreateContext();
        LegacyValue entry = Entry(path, name);
        Option? option = Find(context.Parse.RootCommandResult.Command, context.Options, entry) as Option;

        Assert.NotNull(option);
        Assert.NotNull(option.HelpName);
        Assert.Equal(option.HelpName.Split('|'), entry.Values.Select(value => value.Value));
        Assert.Equal(entry.Values.Select(value => value.Value), Labels(option.CompletionSources));
    }

    [Fact]
    public void Output_offers_exactly_the_four_lower_case_formats()
    {
        using CliHarness cli = new();
        CliContext context = cli.CreateContext();

        Assert.Equal(["table", "json", "yaml", "csv"], Labels(context.Options.Output.CompletionSources));
        Assert.Single(context.Options.Output.CompletionSources);
    }

    [Fact]
    public void The_vocabularies_come_with_their_display_texts()
    {
        LegacyValue platforms = Entry("links rules add", "--platform");
        LegacyValue channels = Entry("links test", "--channel");

        Assert.Equal(("ios", "iPhone/iOS"), platforms.Values[0]);
        Assert.Contains(("in_app_ig", "Instagram in-app"), channels.Values);
        Assert.Equal(KeyScopes.All, Entry("keys create", "--scope").Values.Select(value => value.Value));
        Assert.Equal(
            SimulationPresets.All.Select(preset => preset.Name),
            Entry("links test", "--preset").Values.Select(value => value.Value));
    }

    [Fact]
    public void Every_value_is_safe()
    {
        Assert.All(
            LegacyCompletionValues.All.SelectMany(entry => entry.Values),
            value => Assert.True(CompletionProtocol.IsSafeValue(value.Value), value.Value + " is not a safe value."));
    }

    [Fact]
    public void An_entry_leaves_a_symbol_that_already_has_a_source_alone()
    {
        RootCommand root = new("kyb-test");
        GlobalOptions options = new();
        options.AddTo(root);
        Command links = new("links");
        Command qr = new("qr");
        Option<string?> ecc = new("--ecc") { HelpName = "L|M|Q|H" };
        ecc.CompletionSources.Add("custom");
        Option<string?> format = new("--format");
        qr.Options.Add(ecc);
        qr.Options.Add(format);
        links.Subcommands.Add(qr);
        root.Subcommands.Add(links);

        LegacyCompletionValues.Attach(root, options);

        Assert.Equal(["custom"], Labels(ecc.CompletionSources));
        Assert.Equal(["svg", "png"], Labels(format.CompletionSources));
        Assert.Equal("format", format.HelpName);
        Assert.Equal(["table", "json", "yaml", "csv"], Labels(options.Output.CompletionSources));
    }

    [Fact]
    public void Attaching_twice_to_one_tree_changes_nothing()
    {
        using CliHarness cli = new();
        CliContext context = cli.CreateContext();
        Command root = context.Parse.RootCommandResult.Command;
        List<(int Count, string[] Labels, string? HelpName)> before = Snapshot(root, context.Options);

        LegacyCompletionValues.Attach((RootCommand)root, context.Options);

        List<(int Count, string[] Labels, string? HelpName)> after = Snapshot(root, context.Options);
        Assert.Equal(before.Count, after.Count);
        for (int i = 0; i < before.Count; i++)
        {
            Assert.Equal(before[i].Count, after[i].Count);
            Assert.Equal(before[i].Labels, after[i].Labels);
            Assert.Equal(before[i].HelpName, after[i].HelpName);
        }
    }

    [Fact]
    public void The_platform_argument_of_apps_add_keeps_its_help_label()
    {
        using CliHarness cli = new();
        CliContext context = cli.CreateContext();
        Argument? platform = Find(context.Parse.RootCommandResult.Command, context.Options, Entry("apps add", "platform")) as Argument;

        Assert.NotNull(platform);
        Assert.Equal("platform", platform.HelpName);
        Assert.Equal(["ios", "android"], Labels(platform.CompletionSources));
    }

    [Theory]
    [InlineData("apps", "add")]
    [InlineData("keys", "create")]
    public async Task Help_prints_the_same_usage_labels_as_before(string group, string command)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync(group, command, "--help");

        Assert.Equal(ExitCodes.Success, exit);
        string[] labels = cli.StdoutLines.Select(line => line.Trim()).ToArray();
        foreach (string expected in GoldenLabels(group + " " + command))
        {
            Assert.Contains(labels, line => line.StartsWith(expected + " ", StringComparison.Ordinal) || line == expected);
        }

        Assert.DoesNotContain("<ios|android>", cli.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("<links:read|", cli.Stdout, StringComparison.Ordinal);
        Assert.Contains(" " + group + " " + command + (group == "apps" ? " <platform> <bundle-id>" : string.Empty) + " [options]", cli.Stdout, StringComparison.Ordinal);
    }

    /// <summary>The usage labels of the help of a command, as part 6 printed them (golden lines).</summary>
    private static string[] GoldenLabels(string command) => command switch
    {
        "apps add" =>
        [
            "<platform>", "<bundle-id>", "--team-id <id>", "--fingerprint <sha256>", "--store-id <id>", "--store-url <url>",
            "--custom-scheme <scheme>", "--min-version <version>", "--app-clip <bundle-id>", "--domain <host|id>", "--no-domain",
            "--profile <name>", "--server <url>", "--output <table|json|yaml|csv>", "--json", "--no-color", "--verbose", "--yes",
        ],
        _ =>
        [
            "--name <name>", "--role <owner|admin|editor|viewer>", "--scope <scope>", "--expires-in <duration>", "--expires-at <time>",
            "--profile <name>", "--server <url>", "--output <table|json|yaml|csv>", "--json", "--no-color", "--verbose", "--yes",
        ],
    };

    private static LegacyValue Entry(string path, string name)
    {
        string[] commandPath = path.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return Assert.Single(
            LegacyCompletionValues.All,
            entry => entry.SymbolName == name && entry.CommandPath.SequenceEqual(commandPath, StringComparer.Ordinal));
    }

    private static Symbol? Find(Command root, GlobalOptions options, LegacyValue entry)
    {
        if (entry.CommandPath.Count == 0)
        {
            return options.All.SingleOrDefault(option => option.Name == entry.SymbolName);
        }

        Command? command = CompletionSymbols.FindCommand(root, entry.CommandPath);
        if (command is null)
        {
            return null;
        }

        return entry.IsArgument
            ? CompletionSymbols.FindArgument(command, entry.SymbolName)
            : CompletionSymbols.FindOption(command, entry.SymbolName);
    }

    private static List<(int Count, string[] Labels, string? HelpName)> Snapshot(Command root, GlobalOptions options)
    {
        List<(int Count, string[] Labels, string? HelpName)> snapshot = [];
        foreach (LegacyValue entry in LegacyCompletionValues.All)
        {
            switch (Find(root, options, entry))
            {
                case Option option:
                    snapshot.Add((option.CompletionSources.Count, Labels(option.CompletionSources), option.HelpName));
                    break;
                case Argument argument:
                    snapshot.Add((argument.CompletionSources.Count, Labels(argument.CompletionSources), argument.HelpName));
                    break;
                default:
                    Assert.Fail("The tree has no symbol for " + entry.SymbolName + ".");
                    break;
            }
        }

        return snapshot;
    }

    private static string[] Labels(List<Func<CompletionContext, IEnumerable<CompletionItem>>> sources) =>
        sources.SelectMany(source => source(CompletionContext.Empty)).Select(item => item.Label).ToArray();
}
