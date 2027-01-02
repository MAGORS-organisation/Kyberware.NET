using System.Globalization;

using Kyberware.Cli.Analytics;
using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Stats;

/// <summary>
/// Every sentence the statistics commands add to their numbers: the counting notes (counted in whole UTC days,
/// what the raw retention leaves out, what a filter reaches), the pointers to other commands, and the
/// explanations of the numbers people read. A command inside a sentence is wrapped in backticks; options stay
/// plain.
/// </summary>
/// <remarks>
/// The texts about old clicks are worded to be true on every server: whether it keeps daily totals for a period
/// (its rollup worker ran; the PostgreSQL store rather than ClickHouse) and how long it keeps single clicks
/// the CLI cannot see, so they say "by default" and "where the server keeps daily totals".
/// </remarks>
internal static class StatsNotices
{
    /// <summary>N-utc: the period is counted in whole UTC days.</summary>
    public const string UtcDays =
        "Counted in whole UTC days: by default Kyberware keeps single clicks for 30 days, and older clicks count only where the server keeps daily totals for them.";

    /// <summary>N-short: an old period too short for whole days.</summary>
    public const string ShortOldPeriod =
        "This period started more than 30 days ago and is shorter than a day, so it is counted from single clicks, which Kyberware keeps for 30 days by default; older ones may be missing.";

    /// <summary>N-short for the comparison period of the summary.</summary>
    public const string ShortOldComparison =
        "The comparison period started more than 30 days ago and is shorter than a day, so it is counted from single clicks, which Kyberware keeps for 30 days by default; older ones may be missing.";

    /// <summary>N-prev: the comparison period, counted in whole UTC days, counted no clicks.</summary>
    public const string EmptyComparison =
        "The comparison period counted no clicks: it started more than 30 days ago, and this server may keep no daily totals that far back.";

    /// <summary>N-country: <c>--country</c> in a period counted in whole UTC days.</summary>
    public const string CountryOldClicks =
        "With --country, clicks older than 30 days may be missing: the server finds a country only on single clicks, which Kyberware keeps for 30 days by default.";

    /// <summary>N-conversions: <c>--link</c> or <c>--template</c> in a period counted in whole UTC days.</summary>
    public const string LinkOldConversions =
        "With --link and --template, conversions older than 30 days may be missing: the server finds the link of a conversion only on single events, which Kyberware keeps for 30 days by default.";

    /// <summary>N-installs: the installs and values of a breakdown in a period counted in whole UTC days.</summary>
    public const string BreakdownInstalls =
        "Installs and values may miss clicks older than 30 days: the server finds them through single clicks, which Kyberware keeps for 30 days by default.";

    /// <summary>N-consent-dim: a breakdown by a visitor dimension holds the <c>unknown</c> row alone.</summary>
    public const string ConsentDimension =
        "Every click counted as unknown: the clicks did not carry this value (for example no referrer, or an address the server cannot place), or they were recorded in consent mode off, which keeps no country, region, platform, device, language or referrer. `kyberware workspace show` shows the consent mode.";

    /// <summary>The summary's period ends in the future.</summary>
    public const string FutureEnd = "The period ends in the future, so its numbers are not complete yet.";

    /// <summary>Nothing was counted in the period.</summary>
    public const string NothingCounted = "Nothing was counted in this period. Try a longer one, for example --last 90d.";

    /// <summary>What <c>--link</c> does to the installs and the conversions of the summary and the funnel.</summary>
    public const string LinkAttribution =
        "With --link, only the installs attributed to that link count, and only the conversions they sent after the click.";

    /// <summary>What <c>--template</c> does to the installs and the conversions of the summary and the funnel.</summary>
    public const string TemplateAttribution =
        "With --template, only the installs attributed to links of that template count, and only the conversions they sent after the click.";

    /// <summary>A breakdown without rows.</summary>
    public const string NothingToRank = "No clicks in this period, so there is nothing to rank.";

    /// <summary>The footer of a breakdown that does not show every row: the top-rows warning names the counts.</summary>
    public const string ScriptsFooter = "for scripts: --json";

    /// <summary>Where the installs and values of a breakdown come from.</summary>
    public const string BelongToClicks =
        "Installs and values belong to the clicks of this period: an install whose click came earlier is counted in that earlier period.";

    /// <summary>The server left amounts out of a row.</summary>
    public const string MissingAmounts =
        "Some rows do not have all their values: the server gives at most 200 currencies for one row, the real ones first.";

    /// <summary>The key may not read the links of a breakdown by link.</summary>
    public const string LinkIdsForbidden = "The rows show link ids, because this key may not read links.";

    /// <summary>A link of a breakdown by link could not be read.</summary>
    public const string LinkNamesFailed = "Some link names could not be read, so those rows show ids.";

    /// <summary>The key may not read the templates of a breakdown by template.</summary>
    public const string TemplateIdsForbidden = "The rows show template ids, because this key may not read templates.";

    /// <summary>The templates of a breakdown by template could not be read.</summary>
    public const string TemplateNamesFailed = "Some template names could not be read, so those rows show ids.";

    /// <summary>What the funnel's installs are.</summary>
    public const string FunnelInstalls =
        "Installs are first opens of your app in the period, with or without a click; attributed installs were matched to a click.";

    /// <summary>What <c>--link</c> does to the attribution quality.</summary>
    public const string QualityLink = "With --link, only installs attributed to that link are counted, so hardly any are not matched.";

    /// <summary>What <c>--template</c> does to the attribution quality.</summary>
    public const string QualityTemplate =
        "With --template, only installs attributed to links of that template are counted, so hardly any are not matched.";

    /// <summary>An attribution quality without installs.</summary>
    public const string NothingToMatch = "No installs in this period, so there is nothing to match.";

    /// <summary>The refusal of the hidden <c>--country</c> of <c>stats quality</c>.</summary>
    public const string QualityCountry =
        "--country does not apply to stats quality: it counts installs, which carry no country. Leave --country out.";

    /// <summary>The refusal of the hidden <c>--include-bots</c> of <c>stats quality</c>.</summary>
    public const string QualityIncludeBots =
        "--include-bots does not apply to stats quality: it counts installs, and bots only click. Leave --include-bots out.";

    /// <summary>The platform that consent mode <c>off</c> gives a click; a filter on it finds such clicks.</summary>
    private const string UnknownPlatform = "unknown";

    /// <summary>The most rows <c>stats breakdown</c> shows.</summary>
    private const int MaxShown = 5000;

    /// <summary>N-raw-dim: a dimension the server ranks only from single clicks, in a period counted in whole UTC days.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <returns>The sentence.</returns>
    public static string RawDimension(StatsDimension dimension)
    {
        ArgumentNullException.ThrowIfNull(dimension);
        return "Clicks older than 30 days may be missing: the server ranks by " + dimension.Singular
            + " only from single clicks, which Kyberware keeps for 30 days by default.";
    }

    /// <summary>N-more: the server may have cut the rows of a breakdown.</summary>
    /// <param name="plural">The plural of the dimension, for example <c>channels</c>.</param>
    /// <param name="values">The number of rows returned, merged.</param>
    /// <returns>The sentence.</returns>
    public static string MoreValues(string plural, int values)
    {
        ArgumentNullException.ThrowIfNull(plural);
        return "There may be more " + plural + " than the " + DisplayFormat.Count(values)
            + " the server returned; shares and totals cover those only.";
    }

    /// <summary>N-top: a breakdown shows fewer rows than it has.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="shown">The rows shown.</param>
    /// <param name="values">The rows there are.</param>
    /// <returns>The sentence.</returns>
    public static string Top(StatsDimension dimension, int shown, int values)
    {
        ArgumentNullException.ThrowIfNull(dimension);

        string of = " of " + DisplayFormat.Count(values) + " " + dimension.Plural;
        if (shown >= MaxShown)
        {
            return "Showing the top " + DisplayFormat.Count(shown) + of + ", the most this command shows.";
        }

        string top = shown == 1 ? dimension.Singular : DisplayFormat.Count(shown);
        return "Showing the top " + top + of + ". Add a larger --limit, at most 5000, to see more.";
    }

    /// <summary>The footer of a breakdown that shows every row: <c>3 links · for scripts: --json</c>.</summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="values">The rows.</param>
    /// <returns>The footer.</returns>
    public static string Footer(StatsDimension dimension, int values)
    {
        ArgumentNullException.ThrowIfNull(dimension);
        string count = values == 1 ? "1 " + dimension.Singular : DisplayFormat.Count(values) + " " + dimension.Plural;
        return count + " · " + ScriptsFooter;
    }

    /// <summary>
    /// N-consent-filter: <c>--country</c> or <c>--platform</c> matched no click. <c>--platform unknown</c> is left
    /// out, because clicks recorded in consent mode <c>off</c> match it.
    /// </summary>
    /// <param name="filter">The filters.</param>
    /// <param name="clicks">The clicks counted.</param>
    /// <returns>The sentence, or <see langword="null"/> when it does not apply.</returns>
    public static string? ConsentFilter(AnalyticsFilter filter, long clicks)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (clicks != 0)
        {
            return null;
        }

        bool country = filter.Country is not null;
        bool platform = filter.Platform is not null && !string.Equals(filter.Platform, UnknownPlatform, StringComparison.Ordinal);
        string? option = country && platform ? "--country and --platform"
            : country ? "--country"
            : platform ? "--platform"
            : null;
        return option is null
            ? null
            : "No clicks matched " + option
                + ": clicks recorded in consent mode off carry no country or platform. `kyberware workspace show` shows the consent mode.";
    }

    /// <summary>N-ends: an export in whole UTC days ends at the start of today.</summary>
    /// <param name="end">Where the report ends: <see cref="StatsPlan.RecentDay"/>.</param>
    /// <param name="zone">The local time zone.</param>
    /// <returns>The sentence.</returns>
    public static string EndsEarly(DateTimeOffset end, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return "The report ends at " + DisplayFormat.Timestamp(end, zone)
            + " (midnight UTC): a period that starts more than 30 days ago is exported in whole UTC days up to the start of today. "
            + "Export the rest separately with --from "
            + end.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm'Z'", CultureInfo.InvariantCulture)
            + " and the same options.";
    }

    /// <summary>What the summary's changes compare with.</summary>
    /// <param name="period">The comparison period (<see cref="StatsScope.Period"/>).</param>
    /// <returns>The sentence.</returns>
    public static string ComparesWith(string period) => "Change compares with " + period + ".";

    /// <summary>The summary's line about the attribution quality.</summary>
    /// <param name="total">The installs counted.</param>
    /// <param name="deterministic">The installs matched with certainty.</param>
    /// <param name="probabilistic">The installs matched by estimate.</param>
    /// <param name="unmatched">The installs not matched.</param>
    /// <param name="same">The pointer's option note (<c>StatsOptions.SameOptions</c>), or empty.</param>
    /// <returns>The sentence.</returns>
    public static string QualityLine(long total, long deterministic, long probabilistic, long unmatched, string same)
    {
        ArgumentNullException.ThrowIfNull(same);
        return "Of " + DisplayFormat.Count(total) + " installs, "
            + DisplayFormat.Percent(Fraction(deterministic, total)) + " were matched with certainty, "
            + DisplayFormat.Percent(Fraction(probabilistic, total)) + " estimated and "
            + DisplayFormat.Percent(Fraction(unmatched, total)) + " not matched. Details: `kyberware stats quality`" + same + ".";
    }

    /// <summary>The summary's pointer to every channel.</summary>
    /// <param name="same">The pointer's option note (<c>StatsOptions.SameOptions</c>), or empty.</param>
    /// <returns>The sentence.</returns>
    public static string AllChannels(string same)
    {
        ArgumentNullException.ThrowIfNull(same);
        return "All channels: `kyberware stats breakdown channel`" + same + ".";
    }

    /// <summary>The label of the summary's row that holds the channels after the first four.</summary>
    /// <param name="channels">How many channels the row holds.</param>
    /// <returns>For example <c>other (3 channels)</c>.</returns>
    public static string OtherChannels(int channels) =>
        "other (" + DisplayFormat.Count(channels) + (channels == 1 ? " channel)" : " channels)");

    /// <summary>The mean confidence of the estimated matches.</summary>
    /// <param name="confidence">The mean confidence.</param>
    /// <returns>The sentence.</returns>
    public static string EstimatedConfidence(decimal confidence) =>
        "Estimated matches have a mean confidence of " + StatsFormat.Confidence(confidence) + ".";

    /// <summary>A part of a total as a fraction.</summary>
    /// <param name="part">The part.</param>
    /// <param name="total">The total; 0 gives 0.</param>
    /// <returns>The fraction.</returns>
    private static decimal Fraction(long part, long total) => total == 0 ? 0m : (decimal)part / total;
}
