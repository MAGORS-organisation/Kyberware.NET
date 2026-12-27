using System.Globalization;

using Kyberware.Cli.Analytics;
using Kyberware.Cli.Commands.Status;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Stats;

/// <summary>
/// The headings of the statistics tables: the heading line with the server and the workspace, and the section
/// heading <c>[&lt;prefix&gt; · ]&lt;period&gt;[ · &lt;filters&gt;]</c> that says what was counted.
/// </summary>
internal static class StatsScope
{
    /// <summary>What separates the parts of a section heading.</summary>
    private const string Separator = " · ";

    /// <summary>The format of a date in a period.</summary>
    private const string DateFormat = "yyyy-MM-dd";

    /// <summary>
    /// Writes the heading line of a statistics table, as <c>kyberware status</c> does:
    /// <c>Kyberware CLI &lt;version&gt;  · &lt;server&gt; · workspace &lt;name&gt;</c>. Nothing in the machine formats.
    /// </summary>
    /// <param name="output">The output writer.</param>
    /// <param name="server">The server of the profile.</param>
    /// <param name="workspace">The workspace, or <see langword="null"/> when the key may not read it.</param>
    public static void WriteHeading(IOutputWriter output, Uri server, TenantResponse? workspace)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(server);

        string scope = workspace is null ? StatusCommand.WorkspaceNotVisible : "workspace " + TerminalText.Reveal(workspace.Name);
        output.WriteHeading("Kyberware CLI " + CliApplication.ProductVersion, "· " + server.Authority + Separator + scope);
    }

    /// <summary>The section heading: <c>[&lt;prefix&gt; · ]&lt;period&gt;[ · &lt;filters&gt;]</c>.</summary>
    /// <param name="prefix">The words before the period, for example <c>By country</c>, or <see langword="null"/>.</param>
    /// <param name="plan">The counting plan of the numbers below.</param>
    /// <param name="filter">The filters.</param>
    /// <param name="reach">How far the filters reach for the numbers below.</param>
    /// <param name="zone">The local time zone.</param>
    /// <returns>The heading.</returns>
    public static string Heading(string? prefix, StatsPlan plan, AnalyticsFilter filter, FilterReach reach, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(zone);

        string heading = Period(plan.Counted, plan.UtcDays, zone);
        if (prefix is not null)
        {
            heading = prefix + Separator + heading;
        }

        string filters = filter.Describe(reach);
        return filters.Length == 0 ? heading : heading + Separator + filters;
    }

    /// <summary>
    /// A counted period in words. In whole UTC days: <c>2026-09-01 to 2026-09-30 UTC</c> (one day: <c>2026-09-01
    /// UTC</c>), or with a recent end <c>2026-09-07 00:00 UTC to 2026-12-05 18:42</c>. Counted exactly, in local
    /// time: <c>2026-11-01 to 2026-11-30</c> when both ends are local midnights (one day: <c>2026-11-01</c>), else
    /// <c>2026-11-05 18:42 to 2026-12-05 18:42</c>. The end is exclusive, so a day text names the last day included.
    /// </summary>
    /// <param name="counted">The counted period.</param>
    /// <param name="utcDays">Whether it is counted in whole UTC days.</param>
    /// <param name="zone">The local time zone.</param>
    /// <returns>The text.</returns>
    public static string Period(TimeWindow counted, bool utcDays, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(counted);
        ArgumentNullException.ThrowIfNull(zone);

        if (utcDays)
        {
            DateTime from = counted.From.UtcDateTime;
            DateTime to = counted.To.UtcDateTime;
            if (to.TimeOfDay == TimeSpan.Zero)
            {
                return Days(from.Date, to.Date.AddDays(-1)) + " UTC";
            }

            return Date(from.Date) + " 00:00 UTC to " + DisplayFormat.Timestamp(counted.To, zone);
        }

        DateTimeOffset localFrom = TimeZoneInfo.ConvertTime(counted.From, zone);
        DateTimeOffset localTo = TimeZoneInfo.ConvertTime(counted.To, zone);
        if (localFrom.TimeOfDay == TimeSpan.Zero && localTo.TimeOfDay == TimeSpan.Zero)
        {
            return Days(localFrom.Date, localTo.Date.AddDays(-1));
        }

        return DisplayFormat.Timestamp(counted.From, zone) + " to " + DisplayFormat.Timestamp(counted.To, zone);
    }

    /// <summary>A first and a last day: <c>&lt;first&gt; to &lt;last&gt;</c>, or the day alone when they are the same.</summary>
    /// <param name="first">The first day.</param>
    /// <param name="last">The last day.</param>
    /// <returns>The text.</returns>
    private static string Days(DateTime first, DateTime last) =>
        last <= first ? Date(first) : Date(first) + " to " + Date(last);

    /// <summary>A date as <c>yyyy-MM-dd</c>.</summary>
    /// <param name="date">The date.</param>
    /// <returns>The text.</returns>
    private static string Date(DateTime date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);
}
