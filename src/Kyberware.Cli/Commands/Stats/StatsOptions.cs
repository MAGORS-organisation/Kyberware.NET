using System.CommandLine;

using Kyberware.Cli.Analytics;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Stats;

namespace Kyberware.Cli.Commands.Stats;

/// <summary>
/// The arguments and options of the statistics commands besides the period and the filters
/// (<see cref="AnalyticsOptions"/>), with their help texts and completion values. Each call builds a new symbol.
/// </summary>
internal static class StatsOptions
{
    /// <summary>The help text of <c>&lt;dimension&gt;</c> of <c>stats breakdown</c>.</summary>
    public const string DimensionDescription =
        "What to rank by: country, region, platform, os-family, device-class, channel, language, referrer-host, decision, link, template or ab-variant.";

    /// <summary>The help text of <c>--grain</c> of <c>stats summary</c>.</summary>
    public const string SummaryGrainDescription =
        "Bucket size of the curve: hour, day, week or month, in UTC (weeks start on Monday). Default: hour up to 36 hours, day up to 36 days, week up to 36 weeks, else month.";

    /// <summary>The help text of <c>--limit</c> of <c>stats breakdown</c>.</summary>
    public const string BreakdownLimitDescription = "How many values to show, from 1 to 5000. Default: 10.";

    /// <summary>The help text of <c>--report</c> of <c>stats export</c>.</summary>
    public const string ReportDescription =
        "Which report: timeseries (clicks, installs and conversions per bucket), breakdown (one row per value of --dimension) or quality (installs per match type). Default: timeseries, or breakdown with --dimension.";

    /// <summary>The help text of <c>--dimension</c> of <c>stats export</c>.</summary>
    public const string ExportDimensionDescription =
        "The dimension of the breakdown report: country, region, platform, os-family, device-class, channel, language, referrer-host, decision, link, template or ab-variant.";

    /// <summary>The help text of <c>--grain</c> of <c>stats export</c>.</summary>
    public const string ExportGrainDescription =
        "Bucket size of the timeseries report: hour, day, week or month, in UTC (weeks start on Monday). Default: day.";

    /// <summary>The help text of <c>--limit</c> of <c>stats export</c>.</summary>
    public const string ExportLimitDescription =
        "Most rows of the breakdown report, from 1 to 100000. Default: as many as the server allows (5000 unless its operator changed that).";

    /// <summary>The help text of <c>--format</c> of <c>stats export</c>.</summary>
    public const string FormatDescription = "The file format: csv or parquet. Default: from the file name, else csv.";

    /// <summary>The help text of <c>-o, --file</c> of <c>stats export</c>.</summary>
    public const string FileDescription =
        "Where to save the report; - writes it to standard output. Default: a name such as kyberware-timeseries-day-20261105-20261205.csv in the current directory. "
        + LocalFiles.StandardStreamHelp;

    /// <summary>The help text of <c>--force</c> of <c>stats export</c>.</summary>
    public const string ForceDescription = "Replace the file when it exists.";

    /// <summary>The help text of the hidden <c>--country</c> of <c>stats quality</c>: the text of the filter, which help never shows.</summary>
    private const string CountryDescription =
        "Count only the clicks from this country, for example SK. What else it narrows depends on the report.";

    /// <summary>The help text of the hidden <c>--include-bots</c> of <c>stats quality</c>, which help never shows.</summary>
    private const string IncludeBotsDescription = "Count the clicks of crawlers and bots too.";

    /// <summary>What a pointer adds when the pointed-to command should repeat the options.</summary>
    private const string WithSameOptions = " with the same options";

    /// <summary>The completion values of the reports.</summary>
    private static readonly string[] Reports = ["timeseries", "breakdown", "quality"];

    /// <summary>The completion values of the file formats.</summary>
    private static readonly string[] Formats = ["csv", "parquet"];

    /// <summary><c>&lt;dimension&gt;</c> of <c>stats breakdown</c>, completed with the dimensions.</summary>
    /// <returns>The argument.</returns>
    public static Argument<string?> Dimension()
    {
        Argument<string?> argument = new("dimension")
        {
            Description = DimensionDescription,
            HelpName = "dimension",
            Arity = ArgumentArity.ExactlyOne,
        };
        argument.CompletionSources.Add(StatsDimension.Names.ToArray());
        return argument;
    }

    /// <summary><c>--grain &lt;hour|day|week|month&gt;</c> of <c>stats summary</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> SummaryGrain() => Grain(SummaryGrainDescription);

    /// <summary><c>--grain &lt;hour|day|week|month&gt;</c> of <c>stats export</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> ExportGrain() => Grain(ExportGrainDescription);

    /// <summary><c>--limit &lt;n&gt;</c> of <c>stats breakdown</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<int?> BreakdownLimit() => Limit(BreakdownLimitDescription);

    /// <summary><c>--limit &lt;n&gt;</c> of <c>stats export</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<int?> ExportLimit() => Limit(ExportLimitDescription);

    /// <summary><c>--report &lt;timeseries|breakdown|quality&gt;</c> of <c>stats export</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> Report()
    {
        Option<string?> option = Text("--report", "timeseries|breakdown|quality", ReportDescription);
        option.CompletionSources.Add(Reports);
        return option;
    }

    /// <summary><c>--dimension &lt;dimension&gt;</c> of <c>stats export</c>, completed with the dimensions.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> ExportDimension()
    {
        Option<string?> option = Text("--dimension", "dimension", ExportDimensionDescription);
        option.CompletionSources.Add(StatsDimension.Names.ToArray());
        return option;
    }

    /// <summary><c>--format &lt;csv|parquet&gt;</c> of <c>stats export</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> Format()
    {
        Option<string?> option = Text("--format", "csv|parquet", FormatDescription);
        option.CompletionSources.Add(Formats);
        return option;
    }

    /// <summary><c>-o, --file &lt;path|-&gt;</c> of <c>stats export</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<string?> File() =>
        new("--file", "-o")
        {
            Description = FileDescription,
            HelpName = "path|-",
            Arity = ArgumentArity.ExactlyOne,
        };

    /// <summary><c>--force</c> of <c>stats export</c>.</summary>
    /// <returns>The option.</returns>
    public static Option<bool> Force() => new("--force") { Description = ForceDescription };

    /// <summary>
    /// The hidden <c>--country &lt;code&gt;</c> of <c>stats quality</c>: not in help, not completed; it only refuses,
    /// so a habit or a pointer does not end in a generic parse error.
    /// </summary>
    /// <returns>The option.</returns>
    public static Option<string?> QualityCountry()
    {
        Option<string?> option = Text("--country", "code", CountryDescription);
        option.Hidden = true;
        return option;
    }

    /// <summary>The hidden <c>--include-bots</c> of <c>stats quality</c>, which only refuses.</summary>
    /// <returns>The option.</returns>
    public static Option<bool> QualityIncludeBots() =>
        new("--include-bots")
        {
            Description = IncludeBotsDescription,
            Hidden = true,
        };

    /// <summary>
    /// What a pointer to another statistics command adds, so that command counts the same: <c> with the same
    /// options</c> when the user gave an option it accepts. For <c>stats quality</c>
    /// (<paramref name="forQuality"/>) only the period, <c>--link</c>, <c>--domain</c>, <c>--template</c> and
    /// <c>--platform</c> count, and <c> except --country</c>, <c> except --include-bots</c> or <c> except
    /// --country and --include-bots</c> names the options it refuses; for the channel breakdown every period and
    /// filter option counts.
    /// </summary>
    /// <param name="parse">The parsed command line.</param>
    /// <param name="options">The period and filter options of the command.</param>
    /// <param name="forQuality">Whether the pointer names <c>stats quality</c>.</param>
    /// <returns>The words to add after the command, or empty.</returns>
    public static string SameOptions(ParseResult parse, AnalyticsOptions options, bool forQuality)
    {
        ArgumentNullException.ThrowIfNull(parse);
        ArgumentNullException.ThrowIfNull(options);

        bool window = Given(parse, options.From) || Given(parse, options.To) || Given(parse, options.Last);
        bool shared = window
            || Given(parse, options.Link)
            || Given(parse, options.Domain)
            || Given(parse, options.Template)
            || Given(parse, options.Platform);
        bool country = Given(parse, options.Country);
        bool bots = parse.GetValue(options.IncludeBots);

        if (!forQuality)
        {
            return shared || country || bots ? WithSameOptions : string.Empty;
        }

        if (!shared)
        {
            return string.Empty;
        }

        return country && bots ? WithSameOptions + " except --country and --include-bots"
            : country ? WithSameOptions + " except --country"
            : bots ? WithSameOptions + " except --include-bots"
            : WithSameOptions;
    }

    /// <summary>A <c>--grain</c> option, completed with the grains.</summary>
    /// <param name="description">The help text.</param>
    /// <returns>The option.</returns>
    private static Option<string?> Grain(string description)
    {
        Option<string?> option = Text("--grain", "hour|day|week|month", description);
        option.CompletionSources.Add(StatsGrain.All.ToArray());
        return option;
    }

    /// <summary>A <c>--limit</c> option; a value that is not a number is the parser's usage error.</summary>
    /// <param name="description">The help text.</param>
    /// <returns>The option.</returns>
    private static Option<int?> Limit(string description) =>
        new("--limit")
        {
            Description = description,
            HelpName = "n",
            Arity = ArgumentArity.ExactlyOne,
        };

    /// <summary>A text option with one value.</summary>
    /// <param name="name">The option name.</param>
    /// <param name="helpName">The value name in help.</param>
    /// <param name="description">The help text.</param>
    /// <returns>The option.</returns>
    private static Option<string?> Text(string name, string helpName, string description) =>
        new(name)
        {
            Description = description,
            HelpName = helpName,
            Arity = ArgumentArity.ExactlyOne,
        };

    /// <summary>Whether a text option was given with a value that is not blank.</summary>
    /// <param name="parse">The parsed command line.</param>
    /// <param name="option">The option.</param>
    /// <returns><see langword="true"/> when it was given.</returns>
    private static bool Given(ParseResult parse, Option<string?> option) => !string.IsNullOrWhiteSpace(parse.GetValue(option));
}
