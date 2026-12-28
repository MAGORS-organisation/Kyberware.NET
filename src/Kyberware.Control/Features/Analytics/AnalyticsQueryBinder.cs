using Kyberware.Analytics.Postgres;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Domain.Analytics;

using Microsoft.AspNetCore.Http;

namespace Kyberware.Control.Features.Analytics;

/// <summary>
/// A bound analytics query, or the problem document explaining why there is none.
/// </summary>
/// <param name="Query">The query, scoped to the caller's tenant.</param>
/// <param name="Problem">The refusal.</param>
public readonly record struct AnalyticsQueryBinding(AnalyticsQuery? Query, IResult? Problem);

/// <summary>
/// Turns the query string of a reporting request into an <see cref="AnalyticsQuery"/>.
/// </summary>
/// <remarks>
/// <para>
/// Two properties are enforced here rather than in each handler, because each handler is one more
/// chance to forget them.
/// </para>
/// <list type="number">
///   <item>
///     <description>
///     <b>The tenant comes from the credential, never from the query string.</b> There is no
///     <c>tenant_id</c> parameter and there will not be one. A report that could name its own
///     tenant would be a cross-tenant read behind a viewer role.
///     </description>
///   </item>
///   <item>
///     <description>
///     <b>Bots are excluded unless explicitly asked for.</b> The reason is blunt: a crawler's
///     click is a real row and belongs in the stream, but counting it in a campaign inflates every
///     number a marketer makes a decision on. The default is therefore off, and turning it on is a
///     conscious <c>include_bots=true</c>.
///     </description>
///   </item>
/// </list>
/// <para>
/// Every bound is validated up front: an unparseable instant, an inverted window or an unknown
/// grain is a 400 with a message, never a query that silently reports something else.
/// </para>
/// </remarks>
public static class AnalyticsQueryBinder
{
    /// <summary>Widest window a single report may cover, in days.</summary>
    /// <remarks>
    /// Two years, matching the default aggregate retention. Beyond that there is nothing to report
    /// on, and an unbounded window is how one caller turns a reporting endpoint into an outage.
    /// </remarks>
    public const int MaxWindowDays = 731;

    /// <summary>Default window applied when the caller supplies neither bound.</summary>
    public const int DefaultWindowDays = 30;

    private const int FirstYear = 1970;
    private const int LastYear = 9998;

    /// <summary>The bucket size of a request that names none.</summary>
    internal const string DefaultGrain = "day";

    /// <summary>The bucket sizes that a report can name.</summary>
    internal static readonly string[] Grains = [.. Enum.GetValues<TimeGrain>().Select(GetAnalytics.GrainName)];

    /// <summary>The platforms that a report can name.</summary>
    internal static readonly string[] Platforms = ["ios", "android", "desktop", "other", "bot", "unknown"];

    /// <summary>
    /// Binds a query.
    /// </summary>
    /// <param name="report">The period and the filters.</param>
    /// <param name="context">The request, for the tenant of the caller.</param>
    /// <param name="timeProvider">Clock, used for the default window.</param>
    /// <param name="grain">The bucket size, for a report over time.</param>
    /// <param name="limit">The most rows, for a breakdown.</param>
    /// <returns>The query, or the problem document.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static AnalyticsQueryBinding Bind(
        ReportQuery report,
        HttpContext context,
        TimeProvider timeProvider,
        string? grain = null,
        int limit = AnalyticsLimits.DefaultBreakdownRows)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(timeProvider);

        KyberwareCaller caller = context.RequireKyberwareCaller();

        Dictionary<string, string[]> errors = new(StringComparer.Ordinal);
        DateTimeOffset to = ReadTime("to", report.To, timeProvider.GetUtcNow(), errors);
        DateTimeOffset from = ReadTime("from", report.From, to.AddDays(-DefaultWindowDays), errors);

        if (from >= to)
        {
            errors["from"] = ["The window must start before it ends."];
        }
        else if ((to - from).TotalDays > MaxWindowDays)
        {
            errors["from"] =
            [
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"A report may cover at most {MaxWindowDays} days."),
            ];
        }

        TimeGrain bucket = ReadGrain(grain, errors);
        long? linkId = ReadLinkId(report.LinkId, errors);
        string? country = Trimmed(report.Country);
        string? platform = Trimmed(report.Platform);

        if (country is not null && (country.Length != 2 || !country.All(char.IsAsciiLetter)))
        {
            errors["country"] = ["The country must be a code of two letters, for example SK."];
        }

        if (platform is not null && !Platforms.Contains(platform, StringComparer.OrdinalIgnoreCase))
        {
            errors["platform"] = ["The platform must be one of: " + string.Join(", ", Platforms) + "."];
        }

        if (errors.Count > 0)
        {
            return new AnalyticsQueryBinding(
                null,
                KyberwareProblemResults.ValidationFailed("The report parameters are not valid.", errors));
        }

        return new AnalyticsQueryBinding(
            new AnalyticsQuery
            {
                TenantId = caller.TenantId,
                From = from,
                To = to,
                Grain = bucket,
                LinkId = linkId,
                CampaignId = report.CampaignId,
                Country = country,
                Platform = platform,

                // Off unless the caller says otherwise, in as many words.
                IncludeBots = report.IncludeBots ?? false,
                Limit = limit,
            },
            null);
    }

    /// <summary>Takes a time of the request, or the default when there is none.</summary>
    /// <remarks>
    /// The calendars of .NET and PostgreSQL end at different times, and the driver reads the first and the last instant of
    /// .NET as an infinite time. No report has data there, so the years are limited before a calculation can fail.
    /// </remarks>
    private static DateTimeOffset ReadTime(
        string name,
        DateTimeOffset? given,
        DateTimeOffset otherwise,
        Dictionary<string, string[]> errors)
    {
        DateTimeOffset time = (given ?? otherwise).ToUniversalTime();

        if (given is null || time.Year is >= FirstYear and <= LastYear)
        {
            return time;
        }

        errors[name] = [string.Create(CultureInfo.InvariantCulture, $"The year must be from {FirstYear} to {LastYear}.")];

        return otherwise;
    }

    /// <summary>Reads the bucket size.</summary>
    private static TimeGrain ReadGrain(string? value, Dictionary<string, string[]> errors)
    {
        string name = Trimmed(value) ?? DefaultGrain;

        foreach (TimeGrain grain in Enum.GetValues<TimeGrain>())
        {
            if (string.Equals(GetAnalytics.GrainName(grain), name, StringComparison.OrdinalIgnoreCase))
            {
                return grain;
            }
        }

        errors["grain"] = ["The grain must be one of: " + string.Join(", ", Grains) + "."];

        return TimeGrain.Day;
    }

    /// <summary>Reads the link identifier, which is a 64 bit value carried as a string.</summary>
    private static long? ReadLinkId(string? value, Dictionary<string, string[]> errors)
    {
        if (Trimmed(value) is not { } text)
        {
            return null;
        }

        if (!LinkId.TryParse(text, out long parsed))
        {
            errors["link_id"] = ["The link identifier must be a 64 bit integer in decimal."];
            return null;
        }

        return parsed;
    }

    /// <summary>Maps a blank value to an absent one.</summary>
    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Resolves the requested breakdown dimension against the allowlist.</summary>
    /// <param name="dimension">The requested dimension.</param>
    /// <param name="resolved">The canonical dimension name.</param>
    /// <param name="problem">The problem document when the name is unknown.</param>
    /// <returns><see langword="true"/> when the dimension may be grouped by.</returns>
    /// <remarks>
    /// The allowlist lives in the analytics module because it is the module that maps a name onto a
    /// SQL expression. Checking it here means an unknown dimension is a 400 with the list of valid
    /// ones rather than a 500 from a query that could not be built (CA2100).
    /// </remarks>
    public static bool TryResolveDimension(string? dimension, out string resolved, out IResult? problem)
    {
        if (AnalyticsDimensions.TryResolve(dimension, out AnalyticsDimension? found))
        {
            resolved = found.Name;
            problem = null;
            return true;
        }

        resolved = string.Empty;

        problem = KyberwareProblemResults.ValidationFailed(
            "The requested breakdown dimension is not supported.",
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["dimension"] =
                [
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"Supported dimensions: {string.Join(", ", AnalyticsDimensions.Names)}."),
                ],
            });

        return false;
    }
}
