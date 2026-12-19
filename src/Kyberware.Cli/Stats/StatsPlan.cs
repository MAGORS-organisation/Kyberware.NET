using Kyberware.Cli.Analytics;

namespace Kyberware.Cli.Stats;

/// <summary>
/// What a statistics command actually counts for a period, and in how many requests.
/// </summary>
/// <remarks>
/// <para>
/// By default the server keeps single clicks and SDK events for <see cref="RawRetention"/> and older ones only
/// as hourly and daily totals, and it reads those totals only for periods whose ends sit on whole UTC hours or
/// days. A period that reaches further back and starts at, say, 18:42 local time is answered from single events
/// alone, so its older clicks silently count as zero. Such a period is therefore counted in whole UTC days
/// (<see cref="UtcDays"/>): its start moves to a UTC midnight (a local date keeps its date), and when it reaches
/// into today it is split at <see cref="RecentDay"/>, the newest midnight the daily totals surely cover, into a
/// part the totals can answer and a recent part counted from single events.
/// </para>
/// <para>
/// Every end is truncated to whole seconds first, so the query, the documents and the texts carry the same
/// instants. Whether the server has the totals (its rollup worker ran; the PostgreSQL store, not ClickHouse) the
/// CLI cannot see, so the texts that explain the plan are worded to be true either way.
/// </para>
/// </remarks>
/// <param name="Requested">The period asked for, to the second.</param>
/// <param name="Counted">The period counted: what headings, documents and file names show.</param>
/// <param name="Parts">The periods of the requests, in order; together they cover <paramref name="Counted"/>.</param>
/// <param name="UtcDays">Whether the period is counted in whole UTC days.</param>
/// <param name="ShortOldPeriod">
/// Whether the period started more than <see cref="RawRetention"/> ago but is too short for whole days, so it is
/// counted exactly, from single events only.
/// </param>
/// <param name="EndsEarly">Whether an export ends at <see cref="RecentDay"/> instead of the requested end.</param>
internal sealed record StatsPlan(
    TimeWindow Requested,
    TimeWindow Counted,
    IReadOnlyList<TimeWindow> Parts,
    bool UtcDays,
    bool ShortOldPeriod,
    bool EndsEarly)
{
    /// <summary>
    /// How long the server keeps single clicks and SDK events by default (<c>Kyberware:Privacy:Retention:RawDays</c>);
    /// the CLI cannot read the server's setting.
    /// </summary>
    public static readonly TimeSpan RawRetention = TimeSpan.FromDays(30);

    /// <summary>How long after a UTC midnight the server's daily totals are taken to reach it.</summary>
    public static readonly TimeSpan RollupMargin = TimeSpan.FromHours(1);

    /// <summary>Half a day: the rounding point of a boundary, and the shortest comparison period counted in days.</summary>
    private static readonly TimeSpan HalfDay = TimeSpan.FromHours(12);

    /// <summary>A day.</summary>
    private static readonly TimeSpan OneDay = TimeSpan.FromDays(1);

    /// <summary>The longest period the server counts.</summary>
    private static readonly TimeSpan MaximumLength = TimeSpan.FromDays(TimeWindow.MaxDays);

    /// <summary>
    /// The plan of a period (rules 1 and 2): counted exactly when it starts within <see cref="RawRetention"/>
    /// of now, otherwise in whole UTC days, split at <see cref="RecentDay"/> when it ends after it.
    /// </summary>
    /// <param name="window">The period as read from the options.</param>
    /// <param name="now">The current instant, read before the period.</param>
    /// <param name="zone">The local time zone: a boundary at local midnight keeps its date.</param>
    /// <returns>The plan.</returns>
    /// <exception cref="CliException">
    /// The period is shorter than a second, so it would start where it ends (exit code <see cref="ExitCodes.Usage"/>).
    /// </exception>
    public static StatsPlan For(TimeWindow window, DateTimeOffset now, TimeZoneInfo zone) => Build(window, now, zone, export: false);

    /// <summary>
    /// The plan of an export (rule 4): as <see cref="For"/>, but never split: a period in whole UTC days that
    /// ends after <see cref="RecentDay"/> ends there instead (<see cref="EndsEarly"/>).
    /// </summary>
    /// <param name="window">The period as read from the options.</param>
    /// <param name="now">The current instant, read before the period.</param>
    /// <param name="zone">The local time zone.</param>
    /// <returns>The plan, with one part.</returns>
    /// <exception cref="CliException">The period is shorter than a second (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public static StatsPlan ForExport(TimeWindow window, DateTimeOffset now, TimeZoneInfo zone) => Build(window, now, zone, export: true);

    /// <summary>
    /// The exact plan (rule 3): the period to the second, in one request. Installs and attributions are never
    /// pruned, so the attribution quality always counts this way.
    /// </summary>
    /// <param name="window">The period.</param>
    /// <returns>The plan.</returns>
    /// <exception cref="CliException">The period is shorter than a second (exit code <see cref="ExitCodes.Usage"/>).</exception>
    public static StatsPlan Exact(TimeWindow window)
    {
        TimeWindow period = Truncate(window);
        return new StatsPlan(period, period, [period], UtcDays: false, ShortOldPeriod: false, EndsEarly: false);
    }

    /// <summary>
    /// The plan of the comparison period of <c>stats summary</c> (rule 5), which never overlaps the period: the
    /// same length right before it when that starts within <see cref="RawRetention"/>; exactly as well, but with
    /// <see cref="ShortOldPeriod"/>, when the length is under 12 hours; otherwise in whole UTC days ending at the last
    /// UTC midnight at or before the start of the period, its length rounded to whole days, split at
    /// <see cref="RecentDay"/> when it ends after it.
    /// </summary>
    /// <param name="current">The plan of the period.</param>
    /// <param name="now">The current instant.</param>
    /// <returns>The plan of the comparison period.</returns>
    public static StatsPlan Previous(StatsPlan current, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(current);

        TimeSpan length = current.Counted.Length;
        DateTimeOffset start = current.Counted.From;
        TimeWindow before = new(Earlier(start, length), start);
        DateTimeOffset moment = Truncate(now);
        if (before.From >= moment - RawRetention)
        {
            return new StatsPlan(before, before, [before], UtcDays: false, ShortOldPeriod: false, EndsEarly: false);
        }

        if (length < HalfDay)
        {
            return new StatsPlan(before, before, [before], UtcDays: false, ShortOldPeriod: true, EndsEarly: false);
        }

        DateTimeOffset to = Midnight(start);
        DateTimeOffset from = Earlier(to, WholeDays(length));
        TimeWindow counted = new(from, to);
        DateTimeOffset recent = RecentDay(moment);
        IReadOnlyList<TimeWindow> parts = from < recent && recent < to
            ? [new TimeWindow(from, recent), new TimeWindow(recent, to)]
            : [counted];
        return new StatsPlan(before, counted, parts, UtcDays: true, ShortOldPeriod: false, EndsEarly: false);
    }

    /// <summary>
    /// The newest day boundary the server's daily totals surely cover: midnight UTC of
    /// <c>now − </c><see cref="RollupMargin"/>. The rollup worker reaches the last UTC midnight within minutes; the
    /// hour is the margin.
    /// </summary>
    /// <param name="now">The current instant.</param>
    /// <returns>A UTC midnight.</returns>
    public static DateTimeOffset RecentDay(DateTimeOffset now) => Midnight(now - RollupMargin);

    /// <summary>
    /// A boundary of a period counted in whole UTC days: at local midnight, midnight UTC of that local date, so a
    /// date the user typed keeps its date in every zone; otherwise the nearest midnight UTC (12:00:00 UTC rounds up).
    /// </summary>
    /// <param name="boundary">The boundary.</param>
    /// <param name="zone">The local time zone.</param>
    /// <returns>A UTC midnight.</returns>
    internal static DateTimeOffset Day(DateTimeOffset boundary, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);

        DateTimeOffset local = TimeZoneInfo.ConvertTime(boundary, zone);
        if (local.TimeOfDay == TimeSpan.Zero)
        {
            return new DateTimeOffset(local.Date, TimeSpan.Zero);
        }

        DateTime utc = boundary.UtcDateTime;
        DateTime date = utc.Date;
        return new DateTimeOffset(utc.TimeOfDay >= HalfDay ? date.AddDays(1) : date, TimeSpan.Zero);
    }

    /// <summary>Truncates an instant to whole seconds, toward the past.</summary>
    /// <param name="instant">The instant.</param>
    /// <returns>The instant without its fraction of a second.</returns>
    internal static DateTimeOffset Truncate(DateTimeOffset instant) =>
        instant.AddTicks(-(instant.UtcTicks % TimeSpan.TicksPerSecond));

    /// <summary>The plan of rules 1, 2 and 4.</summary>
    /// <param name="window">The period as read from the options.</param>
    /// <param name="now">The current instant.</param>
    /// <param name="zone">The local time zone.</param>
    /// <param name="export">Whether the plan is for an export, which is never split.</param>
    /// <returns>The plan.</returns>
    private static StatsPlan Build(TimeWindow window, DateTimeOffset now, TimeZoneInfo zone, bool export)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(zone);

        TimeWindow requested = Truncate(window);
        DateTimeOffset moment = Truncate(now);
        if (requested.From >= moment - RawRetention)
        {
            return new StatsPlan(requested, requested, [requested], UtcDays: false, ShortOldPeriod: false, EndsEarly: false);
        }

        DateTimeOffset recent = RecentDay(moment);
        DateTimeOffset from = Day(requested.From, zone);
        if (requested.To > recent)
        {
            DateTimeOffset end = export ? recent : requested.To;
            from = WithinLimit(from, end);
            TimeWindow counted = new(from, end);
            IReadOnlyList<TimeWindow> parts = export
                ? [counted]
                : [new TimeWindow(from, recent), new TimeWindow(recent, end)];
            return new StatsPlan(requested, counted, parts, UtcDays: true, ShortOldPeriod: false, EndsEarly: export);
        }

        DateTimeOffset to = Day(requested.To, zone);
        if (to <= from)
        {
            // An old period shorter than a day has no whole day to count.
            return new StatsPlan(requested, requested, [requested], UtcDays: false, ShortOldPeriod: true, EndsEarly: false);
        }

        TimeWindow whole = new(WithinLimit(from, to), to);
        return new StatsPlan(requested, whole, [whole], UtcDays: true, ShortOldPeriod: false, EndsEarly: false);
    }

    /// <summary>Truncates both ends of a period to whole seconds.</summary>
    /// <param name="window">The period.</param>
    /// <returns>The period to the second.</returns>
    /// <exception cref="CliException">The period would start where it ends (exit code <see cref="ExitCodes.Usage"/>).</exception>
    private static TimeWindow Truncate(TimeWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);

        TimeWindow period = new(Truncate(window.From), Truncate(window.To));
        if (period.From >= period.To)
        {
            throw new CliException("The period must start before it ends.", ExitCodes.Usage);
        }

        return period;
    }

    /// <summary>
    /// The start of a period counted in whole UTC days, moved one day later when rounding made the period longer
    /// than the server's 731 days.
    /// </summary>
    /// <param name="from">The rounded start.</param>
    /// <param name="to">The end.</param>
    /// <returns>The start.</returns>
    private static DateTimeOffset WithinLimit(DateTimeOffset from, DateTimeOffset to) =>
        to - from > MaximumLength ? from + OneDay : from;

    /// <summary>The last midnight UTC at or before an instant.</summary>
    /// <param name="instant">The instant.</param>
    /// <returns>The midnight.</returns>
    private static DateTimeOffset Midnight(DateTimeOffset instant) => new(instant.UtcDateTime.Date, TimeSpan.Zero);

    /// <summary>A length rounded to whole days, 12 hours and more rounding up.</summary>
    /// <param name="length">The length.</param>
    /// <returns>The whole days.</returns>
    private static TimeSpan WholeDays(TimeSpan length)
    {
        long days = length.Ticks / TimeSpan.TicksPerDay;
        if (length.Ticks % TimeSpan.TicksPerDay >= HalfDay.Ticks)
        {
            days++;
        }

        return TimeSpan.FromDays(days);
    }

    /// <summary>An instant a span earlier, in UTC, or the earliest instant when that cannot be written.</summary>
    /// <param name="instant">The instant.</param>
    /// <param name="span">The span.</param>
    /// <returns>The earlier instant.</returns>
    private static DateTimeOffset Earlier(DateTimeOffset instant, TimeSpan span) =>
        instant.UtcDateTime - DateTime.MinValue < span
            ? DateTimeOffset.MinValue
            : new DateTimeOffset(instant.UtcDateTime - span, TimeSpan.Zero);
}
