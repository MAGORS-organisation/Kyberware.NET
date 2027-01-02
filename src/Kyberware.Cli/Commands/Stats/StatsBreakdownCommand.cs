using System.CommandLine;

using Kyberware.Cli.Analytics;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Stats;
using Kyberware.Domain.Analytics;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Stats;

/// <summary>
/// <c>kyberware stats breakdown &lt;dimension&gt;</c>: the clicks, installs and conversion values of a period
/// ranked by one dimension, such as country, channel or link.
/// </summary>
/// <remarks>
/// Every part of the counting plan asks for up to <see cref="StatsReader.BreakdownFetchLimit"/> rows, so the
/// shares and the footer cover every row the server returned; <c>--limit</c> chooses how many are shown, in every
/// format. The table names links and templates by a lookup; the machine formats carry the keys.
/// </remarks>
internal static class StatsBreakdownCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Rank the clicks and installs of a period by one dimension, such as country, channel or link.";

    /// <summary>The rows shown without <c>--limit</c>.</summary>
    public const int DefaultLimit = 10;

    /// <summary>The most rows <c>--limit</c> may show.</summary>
    public const int MaxLimit = AnalyticsLimits.MaxBreakdownRows;

    /// <summary>Builds <c>kyberware stats breakdown</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        Argument<string?> dimension = StatsOptions.Dimension();
        AnalyticsOptions options = new(window: true, filters: true);
        Option<int?> limit = StatsOptions.BreakdownLimit();
        Command command = new("breakdown", Description);
        command.Arguments.Add(dimension);
        options.AddTo(command);
        command.Options.Add(limit);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => RunAsync(context, parse, dimension, options, limit, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Runs the command.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="parse">The parsed command line.</param>
    /// <param name="dimensionArgument">The <c>&lt;dimension&gt;</c> argument.</param>
    /// <param name="options">The period and filter options.</param>
    /// <param name="limitOption">The <c>--limit</c> option.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(
        CliContext context,
        ParseResult parse,
        Argument<string?> dimensionArgument,
        AnalyticsOptions options,
        Option<int?> limitOption,
        CancellationToken cancellationToken)
    {
        // Read before the period, so a default period that ends now never starts before now − 30 days.
        DateTimeOffset now = context.Now;
        StatsDimension dimension = StatsDimension.Parse(parse.GetValue(dimensionArgument));
        TimeWindow window = options.ReadWindow(parse, context);
        int limit = parse.GetValue(limitOption) ?? DefaultLimit;
        if (limit is < 1 or > MaxLimit)
        {
            throw new CliException("--limit must be between 1 and 5000.", ExitCodes.Usage);
        }

        AnalyticsFilterInput input = options.ReadFilterInput(parse);
        TimeZoneInfo zone = context.LocalTimeZone;
        StatsPlan plan = StatsPlan.For(window, now, zone);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        AnalyticsFilter filter = await options.ResolveFilterAsync(input, api, cancellationToken);
        StatsReader reader = new(api);
        IOutputWriter output = context.Output;
        bool table = output.Format == OutputFormat.Table;
        TenantResponse? workspace = table ? await reader.WorkspaceAsync(cancellationToken) : null;
        StatsBreakdown breakdown = await reader.BreakdownAsync(plan, filter, dimension.ApiName, null, cancellationToken);

        IReadOnlyList<BreakdownRow> rows = breakdown.Rows;
        IReadOnlyList<BreakdownRow> shown = [.. rows.Take(limit)];
        long clicks = rows.Sum(row => row.Clicks);
        long installs = rows.Sum(row => row.Installs);
        string heading = StatsScope.Heading("By " + dimension.Singular, plan, filter, FilterReach.Clicks, zone);

        switch (output.Format)
        {
            case OutputFormat.Json or OutputFormat.Yaml:
                output.WriteObject(new StatsBreakdownReport
                {
                    From = plan.Counted.From.ToUniversalTime(),
                    To = plan.Counted.To.ToUniversalTime(),
                    UtcDays = plan.UtcDays ? true : null,
                    Filters = StatsFilters.From(filter),
                    Dimension = dimension.ApiName,
                    RowCount = rows.Count,
                    Complete = breakdown.Complete,
                    Clicks = clicks,
                    Installs = installs,
                    Rows = [.. shown.Select(row => StatsBreakdownRow.From(row, clicks))],
                });
                break;
            case OutputFormat.Csv:
                output.WriteList<StatsBreakdownRow>(
                    [.. shown.Select(row => StatsBreakdownRow.From(row, clicks))],
                    BreakdownColumns.Csv(dimension.ApiName, plan.Counted));
                break;
            default:
                StatsScope.WriteHeading(output, profile.Server, workspace);
                break;
        }

        if (rows.Count == 0)
        {
            if (table)
            {
                output.WriteSectionLines(heading, []);
                output.Info(StatsNotices.NothingToRank);
            }

            // The notes of the plan explain an empty old period: its single clicks may be gone, and a dimension without
            // daily totals is ranked from those alone.
            WritePlanNotices(output, dimension, plan);
            if (StatsNotices.ConsentFilter(filter, clicks) is { } empty)
            {
                output.Info(empty);
            }

            return ExitCodes.Success;
        }

        BreakdownLabels labels = table
            ? await BreakdownLabels.ReadAsync(api, dimension, shown, cancellationToken)
            : BreakdownLabels.Static(dimension);
        if (table)
        {
            bool withValues = shown.Any(row => row.Values.Count > 0);
            output.WriteSectionList(heading, TableRows(shown, labels, clicks, context.Charts), BreakdownColumns.Table(dimension, withValues));
        }

        WriteNotices(output, dimension, plan, filter, breakdown, shown.Count, clicks);
        if (table)
        {
            if (labels.Notice is { } notice)
            {
                output.Info(notice);
            }

            output.Info(shown.Count == rows.Count ? StatsNotices.Footer(dimension, rows.Count) : StatsNotices.ScriptsFooter);
            if (shown.Any(row => row.Installs > 0 || row.Values.Count > 0))
            {
                output.Info(StatsNotices.BelongToClicks);
            }
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// The notes in every format: counted in whole UTC days, an old period too short for days, what the raw retention
    /// leaves out of this dimension, rows the server may have cut, rows not shown, and what consent mode
    /// <c>off</c> does to the numbers.
    /// </summary>
    /// <param name="output">The output writer.</param>
    /// <param name="dimension">The dimension.</param>
    /// <param name="plan">The counting plan.</param>
    /// <param name="filter">The filters.</param>
    /// <param name="breakdown">The breakdown.</param>
    /// <param name="shown">The rows shown.</param>
    /// <param name="clicks">The clicks of every row.</param>
    private static void WriteNotices(
        IOutputWriter output,
        StatsDimension dimension,
        StatsPlan plan,
        AnalyticsFilter filter,
        StatsBreakdown breakdown,
        int shown,
        long clicks)
    {
        IReadOnlyList<BreakdownRow> rows = breakdown.Rows;
        WritePlanNotices(output, dimension, plan);
        if (!breakdown.Complete)
        {
            output.Warning(StatsNotices.MoreValues(dimension.Plural, rows.Count));
        }

        if (shown < rows.Count)
        {
            output.Warning(StatsNotices.Top(dimension, shown, rows.Count));
        }

        if (rows.Take(shown).Any(row => row.ValuesTruncated is true))
        {
            output.Warning(StatsNotices.MissingAmounts);
        }

        if (dimension.DescribesVisitor && rows.Count == 1 && string.Equals(rows[0].Key, "unknown", StringComparison.Ordinal))
        {
            output.Info(StatsNotices.ConsentDimension);
        }

        if (StatsNotices.ConsentFilter(filter, clicks) is { } consent)
        {
            output.Info(consent);
        }
    }

    /// <summary>
    /// The notes of the counting plan in every format, also when no row came back: counted in whole UTC days, an old
    /// period too short for days, and what the raw retention leaves out of this dimension.
    /// </summary>
    /// <param name="output">The output writer.</param>
    /// <param name="dimension">The dimension.</param>
    /// <param name="plan">The counting plan.</param>
    private static void WritePlanNotices(IOutputWriter output, StatsDimension dimension, StatsPlan plan)
    {
        if (plan.UtcDays)
        {
            output.Info(StatsNotices.UtcDays);
        }

        if (plan.ShortOldPeriod)
        {
            output.Warning(StatsNotices.ShortOldPeriod);
        }

        if (plan.UtcDays)
        {
            output.Warning(dimension.HasDailyTotals ? StatsNotices.BreakdownInstalls : StatsNotices.RawDimension(dimension));
        }
    }

    /// <summary>The rows of the table: labels made safe for a terminal, bars relative to the first (largest) row.</summary>
    /// <param name="shown">The rows shown, ranked; at least one.</param>
    /// <param name="labels">The labels.</param>
    /// <param name="clicks">The clicks of every row, the base of the shares.</param>
    /// <param name="glyphs">The characters of the bars.</param>
    /// <returns>The rows.</returns>
    private static List<ShareRow> TableRows(IReadOnlyList<BreakdownRow> shown, BreakdownLabels labels, long clicks, ChartGlyphs glyphs)
    {
        long largest = shown.Max(row => row.Clicks);
        return
        [
            .. shown.Select(row => new ShareRow(
                TerminalText.Reveal(labels.Of(row.Key)),
                row.Clicks,
                StatsFormat.ShareCell(StatsFormat.Relative(row.Clicks, largest), StatsFormat.Share(row.Clicks, clicks), glyphs),
                row.Installs,
                row.Values)),
        ];
    }
}
