namespace Kyberware.Domain.Routing;

/// <summary>The time in which a routing rule matches, in UTC.</summary>
public sealed record TimeWindowPredicate
{
    /// <summary>The first moment.</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>The end. The rule does not match at this moment anymore.</summary>
    public DateTimeOffset? To { get; init; }

    /// <summary>The hours of the day in UTC, 0 to 23. Without a value, the rule matches at each hour.</summary>
    public int[]? HoursUtc { get; init; }

    /// <summary>
    /// The days of the week in UTC, from 0 (Sunday) to 6 (Saturday). Without a value, the rule matches on each day.
    /// </summary>
    public int[]? DaysOfWeekUtc { get; init; }

    /// <summary>
    /// True when at least one component is set. A window without one matches every instant, which is
    /// how <see cref="RoutingRuleValidator"/> recognises a condition that constrains nothing.
    /// </summary>
    internal bool HasConstraint =>
        From is not null || To is not null || HoursUtc is { Length: > 0 } || DaysOfWeekUtc is { Length: > 0 };

    /// <summary>
    /// Evaluates the window against the current instant.
    /// </summary>
    /// <param name="now">The current instant; it is converted to UTC before every comparison.</param>
    /// <returns><see langword="true"/> when every component that is set holds.</returns>
    public bool Matches(DateTimeOffset now)
    {
        DateTimeOffset utc = now.ToUniversalTime();

        if (From is { } from && utc < from)
        {
            return false;
        }

        if (To is { } to && utc >= to)
        {
            return false;
        }

        if (HoursUtc is { Length: > 0 } hours && Array.IndexOf(hours, utc.Hour) < 0)
        {
            return false;
        }

        if (DaysOfWeekUtc is { Length: > 0 } days && Array.IndexOf(days, (int)utc.DayOfWeek) < 0)
        {
            return false;
        }

        return true;
    }
}
