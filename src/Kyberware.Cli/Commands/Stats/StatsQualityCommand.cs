using System.CommandLine;

using Kyberware.Cli.Analytics;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Stats;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Stats;

/// <summary>
/// <c>kyberware stats quality</c>: how many installs of a period were matched with certainty, estimated or not
/// matched, and by which method.
/// </summary>
/// <remarks>
/// Installs and attributions are never pruned, so the period is always counted exactly, in one request. Installs
/// carry no country and bots only click, so <c>--country</c> and <c>--include-bots</c> are not offered; hidden
/// options of the same names refuse them with a sentence of their own, so a pointer or a habit never ends in a
/// generic parse error.
/// </remarks>
internal static class StatsQualityCommand
{
    /// <summary>The description of the command in help.</summary>
    public const string Description = "Show how many installs were matched with certainty, estimated or not matched.";

    /// <summary>Builds <c>kyberware stats quality</c>.</summary>
    /// <param name="services">The services the command runs with.</param>
    /// <returns>The command.</returns>
    public static Command Create(CliServices services)
    {
        ArgumentNullException.ThrowIfNull(services);

        AnalyticsOptions options = new(window: true, filters: true, clickFilters: false);
        Option<string?> country = StatsOptions.QualityCountry();
        Option<bool> includeBots = StatsOptions.QualityIncludeBots();
        Command command = new("quality", Description);
        options.AddTo(command);
        command.Options.Add(country);
        command.Options.Add(includeBots);
        command.SetAction((parse, cancellationToken) =>
        {
            CliContext context = new(services, parse);
            return CommandRunner.RunAsync(context, token => RunAsync(context, parse, options, country, includeBots, token), cancellationToken);
        });
        return command;
    }

    /// <summary>Runs the command.</summary>
    /// <param name="context">The context of the invocation.</param>
    /// <param name="parse">The parsed command line.</param>
    /// <param name="options">The period and filter options.</param>
    /// <param name="country">The hidden <c>--country</c>.</param>
    /// <param name="includeBots">The hidden <c>--include-bots</c>.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The exit code.</returns>
    private static async Task<int> RunAsync(
        CliContext context,
        ParseResult parse,
        AnalyticsOptions options,
        Option<string?> country,
        Option<bool> includeBots,
        CancellationToken cancellationToken)
    {
        TimeWindow window = options.ReadWindow(parse, context);
        if (parse.GetValue(country) is not null)
        {
            throw new CliException(StatsNotices.QualityCountry, ExitCodes.Usage);
        }

        if (parse.GetValue(includeBots))
        {
            throw new CliException(StatsNotices.QualityIncludeBots, ExitCodes.Usage);
        }

        AnalyticsFilterInput input = options.ReadFilterInput(parse);
        TimeZoneInfo zone = context.LocalTimeZone;
        StatsPlan plan = StatsPlan.Exact(window);

        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, cancellationToken);
        KyberwareApiClient api = context.CreateApiClient(profile);
        AnalyticsFilter filter = await options.ResolveFilterAsync(input, api, cancellationToken);
        StatsReader reader = new(api);
        IOutputWriter output = context.Output;
        bool table = output.Format == OutputFormat.Table;
        TenantResponse? workspace = table ? await reader.WorkspaceAsync(cancellationToken) : null;
        AttributionQualityResponse quality = await reader.QualityAsync(plan.Counted, filter, cancellationToken);
        long total = QualityColumns.Total(quality);

        switch (output.Format)
        {
            case OutputFormat.Json or OutputFormat.Yaml:
                output.WriteObject(new StatsQualityReport
                {
                    From = plan.Counted.From.ToUniversalTime(),
                    To = plan.Counted.To.ToUniversalTime(),
                    Filters = StatsFilters.From(filter),
                    Installs = total,
                    Quality = quality,
                });
                return ExitCodes.Success;
            case OutputFormat.Csv:
                output.WriteList(quality.ByMatchType, QualityColumns.Csv(plan.Counted));
                return ExitCodes.Success;
        }

        StatsScope.WriteHeading(output, profile.Server, workspace);
        string heading = StatsScope.Heading("Attribution quality", plan, filter, FilterReach.Installs, zone);
        if (total == 0)
        {
            output.WriteSectionLines(heading, []);
            output.Info(StatsNotices.NothingToMatch);
            return ExitCodes.Success;
        }

        output.WriteSectionList(heading, QualityColumns.GroupRows(quality, context.Charts), QualityColumns.Groups());
        if (quality.Probabilistic > 0)
        {
            output.Info(StatsNotices.EstimatedConfidence(quality.AverageProbabilisticConfidence));
        }

        output.WriteSectionList("By method", QualityColumns.MethodRows(quality), QualityColumns.Methods());
        if (filter.LinkId is not null)
        {
            output.Info(StatsNotices.QualityLink);
        }

        if (filter.CampaignId is not null)
        {
            output.Info(StatsNotices.QualityTemplate);
        }

        return ExitCodes.Success;
    }
}
