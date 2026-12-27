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
/// <c>kyberware stats summary</c>: the clicks, installs, conversions and conversion rate of a period with their
/// curves, compared with the period before, then the attribution quality in one sentence and the clicks by channel.
/// </summary>
/// <remarks>
/// The reads, one after another: the workspace of the heading (table only), the time series per part of the
/// counting plan, the funnel of the comparison period per part, the attribution quality of the counted period and
/// the channel breakdown per part. Nothing is written on the server.
/// </remarks>
internal static class StatsSummaryCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Show the totals of a period with their curve, compared with the period before.";

    /// <summary>The most rows of the channel section; more channels share the last row.</summary>
    public const int ChannelRows = 5;

    /// <summary>Builds <c>kyberware stats summary</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AnalyticsOptions options = new(window: true, filters: true);
        Option<string?> grain = StatsOptions.SummaryGrain();
        Command command = new("summary", Description);
        options.AddTo(command);
        command.Options.Add(grain);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => RunAsync(context, parse, options, grain, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Runs the command.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="parse">The parsed command line.</param>
    /// <param name="options">The period and filter options.</param>
    /// <param name="grainOption">The <c>--grain</c> option.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(
        CliContext context,
        ParseResult parse,
        AnalyticsOptions options,
        Option<string?> grainOption,
        CancellationToken cancellationToken)
    {
        // Read before the period, so a default period that ends now never starts before now − 30 days.
        DateTimeOffset now = context.Now;
        TimeWindow window = options.ReadWindow(parse, context);
        string? grainText = parse.GetValue(grainOption);
        string? chosenGrain = grainText is null ? null : StatsGrain.Parse(grainText);
        AnalyticsFilterInput input = options.ReadFilterInput(parse);
        TimeZoneInfo zone = context.LocalTimeZone;
        StatsPlan plan = StatsPlan.For(window, now, zone);
        StatsPlan previous = StatsPlan.Previous(plan, now);
        string grain = chosenGrain ?? StatsGrain.Auto(plan.Counted.Length);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        AnalyticsFilter filter = await options.ResolveFilterAsync(input, api, cancellationToken);
        StatsReader reader = new(api);
        IOutputWriter output = context.Output;
        bool table = output.Format == OutputFormat.Table;
        TenantResponse? workspace = table ? await reader.WorkspaceAsync(cancellationToken) : null;
        StatsSeries series = await reader.TimeSeriesAsync(plan, filter, grain, cancellationToken);
        FunnelSummary before = await reader.FunnelAsync(previous, filter, cancellationToken);
        AttributionQualityResponse quality = await reader.QualityAsync(plan.Counted, filter, cancellationToken);
        StatsBreakdown channels = await reader.BreakdownAsync(
            plan,
            filter,
            StatsDimension.Channel.ApiName,
            series.PartTotals,
            cancellationToken);
        FunnelSummary totals = series.Totals;

        switch (output.Format)
        {
            case OutputFormat.Json or OutputFormat.Yaml:
                output.WriteObject(Report(plan, previous, grain, filter, series, before, quality, channels));
                break;
            case OutputFormat.Csv:
                output.WriteList(SummaryColumns.Metrics(totals, before), SummaryColumns.Csv(plan.Counted, previous.Counted));
                break;
            default:
                StatsScope.WriteHeading(output, profile.Server, workspace);
                IReadOnlyList<TimeSeriesPoint> curve = StatsCurve.Select(series.Points, plan.Counted.From);
                string header = StatsCurve.Header(grain, curve.Count, StatsCurve.Available(series.Points, plan.Counted.From));
                output.WriteSectionList(
                    StatsScope.Heading(null, plan, filter, FilterReach.Totals, zone),
                    SummaryRows.Build(totals, before, curve, context.Charts),
                    SummaryColumns.Table(header));
                break;
        }

        WriteNotices(output, plan, previous, filter, totals, before);
        if (table)
        {
            WriteExplanations(context, parse, options, plan, previous, filter, totals, quality);
        }

        if (channels.Rows.Count > 0)
        {
            if (table)
            {
                output.WriteSectionList("By channel", ChannelSection(channels.Rows, context.Charts), SummaryColumns.Channels());
            }

            if (!channels.Complete)
            {
                output.Warning(StatsNotices.MoreValues(StatsDimension.Channel.Plural, channels.Rows.Count));
            }

            if (table)
            {
                output.Info(StatsNotices.AllChannels(StatsOptions.SameOptions(parse, options, forQuality: false)));
            }
        }

        return ExitCodes.Success;
    }

    /// <summary>The document of the JSON and YAML formats.</summary>
    /// <param name="plan">The plan of the period.</param>
    /// <param name="previous">The plan of the comparison period.</param>
    /// <param name="grain">The grain of the buckets.</param>
    /// <param name="filter">The filters.</param>
    /// <param name="series">The time series of the period.</param>
    /// <param name="before">The totals of the comparison period.</param>
    /// <param name="quality">The attribution quality.</param>
    /// <param name="channels">The channel breakdown.</param>
    /// <returns>The document.</returns>
    private static StatsSummaryReport Report(
        StatsPlan plan,
        StatsPlan previous,
        string grain,
        AnalyticsFilter filter,
        StatsSeries series,
        FunnelSummary before,
        AttributionQualityResponse quality,
        StatsBreakdown channels)
    {
        long clicks = channels.Rows.Sum(row => row.Clicks);
        return new StatsSummaryReport
        {
            From = plan.Counted.From.ToUniversalTime(),
            To = plan.Counted.To.ToUniversalTime(),
            UtcDays = plan.UtcDays ? true : null,
            Grain = grain,
            Filters = StatsFilters.From(filter),
            Totals = series.Totals,
            Points = series.Points,
            Previous = new StatsPreviousPeriod
            {
                From = previous.Counted.From.ToUniversalTime(),
                To = previous.Counted.To.ToUniversalTime(),
                UtcDays = previous.UtcDays ? true : null,
                Totals = before,
            },
            Quality = quality,
            Channels = [.. channels.Rows.Select(row => StatsBreakdownRow.From(row, clicks))],
        };
    }

    /// <summary>
    /// The notes on how the numbers were counted, in every format: counted in whole UTC days, an old period too short
    /// for days, an empty comparison period, what <c>--country</c>, <c>--link</c> and <c>--template</c> can miss in an
    /// old period, and a filter that matched no click.
    /// </summary>
    /// <param name="output">The output writer.</param>
    /// <param name="plan">The plan of the period.</param>
    /// <param name="previous">The plan of the comparison period.</param>
    /// <param name="filter">The filters.</param>
    /// <param name="totals">The totals of the period.</param>
    /// <param name="before">The totals of the comparison period.</param>
    private static void WriteNotices(
        IOutputWriter output,
        StatsPlan plan,
        StatsPlan previous,
        AnalyticsFilter filter,
        FunnelSummary totals,
        FunnelSummary before)
    {
        if (plan.UtcDays)
        {
            output.Info(StatsNotices.UtcDays);
        }

        if (plan.ShortOldPeriod)
        {
            output.Warning(StatsNotices.ShortOldPeriod);
        }

        if (previous.ShortOldPeriod)
        {
            output.Warning(StatsNotices.ShortOldComparison);
        }

        if (previous.UtcDays && before.Clicks == 0 && totals.Clicks > 0)
        {
            output.Warning(StatsNotices.EmptyComparison);
        }

        bool inDays = plan.UtcDays || previous.UtcDays;
        if (filter.Country is not null && inDays)
        {
            output.Warning(StatsNotices.CountryOldClicks);
        }

        if ((filter.LinkId is not null || filter.CampaignId is not null) && inDays)
        {
            output.Warning(StatsNotices.LinkOldConversions);
        }

        if (StatsNotices.ConsentFilter(filter, totals.Clicks) is { } consent)
        {
            output.Info(consent);
        }
    }

    /// <summary>
    /// The lines of the table that explain the numbers: what the changes compare with, an unfinished period, an
    /// empty period, the attribution quality in one sentence, and what <c>--link</c> and <c>--template</c> do to
    /// installs and conversions.
    /// </summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="parse">The parsed command line.</param>
    /// <param name="options">The period and filter options.</param>
    /// <param name="plan">The plan of the period.</param>
    /// <param name="previous">The plan of the comparison period.</param>
    /// <param name="filter">The filters.</param>
    /// <param name="totals">The totals of the period.</param>
    /// <param name="quality">The attribution quality.</param>
    private static void WriteExplanations(
        CliContext context,
        ParseResult parse,
        AnalyticsOptions options,
        StatsPlan plan,
        StatsPlan previous,
        AnalyticsFilter filter,
        FunnelSummary totals,
        AttributionQualityResponse quality)
    {
        IOutputWriter output = context.Output;
        output.Info(StatsNotices.ComparesWith(StatsScope.Period(previous.Counted, previous.UtcDays, context.LocalTimeZone)));

        // Read now, after the requests: the end of a default period is never later than this.
        if (plan.Counted.To > context.Now)
        {
            output.Info(StatsNotices.FutureEnd);
        }

        if (totals is { Clicks: 0, Installs: 0, Conversions: 0 })
        {
            output.Info(StatsNotices.NothingCounted);
        }

        long installs = quality.ByMatchType.Sum(summary => summary.Count);
        if (installs > 0)
        {
            output.Info(StatsNotices.QualityLine(
                installs,
                quality.Deterministic,
                quality.Probabilistic,
                quality.Unmatched,
                StatsOptions.SameOptions(parse, options, forQuality: true)));
        }

        if (filter.LinkId is not null)
        {
            output.Info(StatsNotices.LinkAttribution);
        }

        if (filter.CampaignId is not null)
        {
            output.Info(StatsNotices.TemplateAttribution);
        }
    }

    /// <summary>
    /// The rows of the channel section: the channels in the order of the breakdown; with more than
    /// <see cref="ChannelRows"/>, the first four and <c>other (&lt;n&gt; channels)</c> with the clicks of the rest. The
    /// bars are relative to the largest row shown, the shares to the clicks of every channel.
    /// </summary>
    /// <param name="rows">The channel rows, ranked; at least one.</param>
    /// <param name="glyphs">The characters of the bars.</param>
    /// <returns>The rows to show.</returns>
    private static List<ShareRow> ChannelSection(IReadOnlyList<BreakdownRow> rows, ChartGlyphs glyphs)
    {
        long total = rows.Sum(row => row.Clicks);
        int named = rows.Count > ChannelRows ? ChannelRows - 1 : rows.Count;
        List<(string Label, long Clicks, long Installs, IReadOnlyList<CurrencyAmount> Values)> shown = [];
        for (int i = 0; i < named; i++)
        {
            BreakdownRow row = rows[i];
            shown.Add((TerminalText.Reveal(StatsDimension.Channel.StaticLabel(row.Key)), row.Clicks, row.Installs, row.Values));
        }

        if (rows.Count > named)
        {
            long clicks = 0;
            long installs = 0;
            for (int i = named; i < rows.Count; i++)
            {
                clicks += rows[i].Clicks;
                installs += rows[i].Installs;
            }

            shown.Add((StatsNotices.OtherChannels(rows.Count - named), clicks, installs, []));
        }

        long largest = shown.Max(row => row.Clicks);
        return
        [
            .. shown.Select(row => new ShareRow(
                row.Label,
                row.Clicks,
                StatsFormat.ShareCell(StatsFormat.Relative(row.Clicks, largest), StatsFormat.Share(row.Clicks, total), glyphs),
                row.Installs,
                row.Values)),
        ];
    }
}
