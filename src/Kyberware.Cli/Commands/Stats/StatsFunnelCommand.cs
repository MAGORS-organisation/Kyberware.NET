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
/// <c>kyberware stats funnel</c>: how the clicks of a period became installs, attributed installs and conversions,
/// each rate with its base. No comparison: installs are not a subset of clicks, and one request keeps it quick.
/// </summary>
internal static class StatsFunnelCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Show how the clicks of a period became installs, attributed installs and conversions.";

    /// <summary>Builds <c>kyberware stats funnel</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AnalyticsOptions options = new(window: true, filters: true);
        Command command = new("funnel", Description);
        options.AddTo(command);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => RunAsync(context, parse, options, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Runs the command.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="parse">The parsed command line.</param>
    /// <param name="options">The period and filter options.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(CliContext context, ParseResult parse, AnalyticsOptions options, CancellationToken cancellationToken)
    {
        // Read before the period, so a default period that ends now never starts before now − 30 days.
        DateTimeOffset now = context.Now;
        TimeWindow window = options.ReadWindow(parse, context);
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
        FunnelSummary funnel = await reader.FunnelAsync(plan, filter, cancellationToken);

        StatsFunnelReport report = new()
        {
            From = plan.Counted.From.ToUniversalTime(),
            To = plan.Counted.To.ToUniversalTime(),
            UtcDays = plan.UtcDays ? true : null,
            Filters = StatsFilters.From(filter),
            Funnel = funnel,
        };
        switch (output.Format)
        {
            case OutputFormat.Json or OutputFormat.Yaml:
                output.WriteObject(report);
                break;
            case OutputFormat.Csv:
                output.WriteList<StatsFunnelReport>([report], FunnelColumns.Csv());
                break;
            default:
                StatsScope.WriteHeading(output, profile.Server, workspace);
                output.WriteSectionList(
                    StatsScope.Heading(null, plan, filter, FilterReach.Totals, zone),
                    FunnelColumns.Steps(funnel, context.Charts),
                    FunnelColumns.Table());
                break;
        }

        WriteNotices(output, plan, filter, funnel);
        if (table)
        {
            output.Info(StatsNotices.FunnelInstalls);
            if (filter.LinkId is not null)
            {
                output.Info(StatsNotices.LinkAttribution);
            }

            if (filter.CampaignId is not null)
            {
                output.Info(StatsNotices.TemplateAttribution);
            }

            if (funnel is { Clicks: 0, Installs: 0, Attributed: 0, Conversions: 0 })
            {
                output.Info(StatsNotices.NothingCounted);
            }
        }

        return ExitCodes.Success;
    }

    /// <summary>
    /// The notes in every format: counted in whole UTC days, an old period too short for days, what
    /// <c>--country</c>, <c>--link</c> and <c>--template</c> can miss in an old period, and a filter that matched no click.
    /// </summary>
    /// <param name="output">The output writer.</param>
    /// <param name="plan">The counting plan.</param>
    /// <param name="filter">The filters.</param>
    /// <param name="funnel">The funnel.</param>
    private static void WriteNotices(IOutputWriter output, StatsPlan plan, AnalyticsFilter filter, FunnelSummary funnel)
    {
        if (plan.UtcDays)
        {
            output.Info(StatsNotices.UtcDays);
        }

        if (plan.ShortOldPeriod)
        {
            output.Warning(StatsNotices.ShortOldPeriod);
        }

        if (filter.Country is not null && plan.UtcDays)
        {
            output.Warning(StatsNotices.CountryOldClicks);
        }

        if ((filter.LinkId is not null || filter.CampaignId is not null) && plan.UtcDays)
        {
            output.Warning(StatsNotices.LinkOldConversions);
        }

        if (StatsNotices.ConsentFilter(filter, funnel.Clicks) is { } consent)
        {
            output.Info(consent);
        }
    }
}
