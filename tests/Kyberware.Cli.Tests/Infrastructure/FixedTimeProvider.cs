namespace Kyberware.Cli.Tests.Infrastructure;

/// <summary>A clock that stands still at <see cref="Now"/> in the zone <see cref="Zone"/>, both settable.</summary>
internal sealed class FixedTimeProvider : TimeProvider
{
    /// <summary>The instant every test clock starts at: 2026-12-01T12:00:00Z.</summary>
    public static readonly DateTimeOffset DefaultNow = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>The current instant.</summary>
    public DateTimeOffset Now { get; set; } = DefaultNow;

    /// <summary>The local time zone; UTC unless a test sets another.</summary>
    public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;

    /// <inheritdoc/>
    public override TimeZoneInfo LocalTimeZone => Zone;

    /// <inheritdoc/>
    public override DateTimeOffset GetUtcNow() => Now.ToUniversalTime();

    /// <summary>
    /// A zone like Central European Time that does not depend on the operating system's time zone data:
    /// UTC+01:00, and UTC+02:00 from the last Sunday of March at 02:00 to the last Sunday of October at
    /// 03:00. In 2026, 2026-03-29T02:30 does not exist and 2026-10-25T02:30 occurs twice.
    /// </summary>
    /// <returns>The zone, with the id <c>Test/Central</c>.</returns>
    public static TimeZoneInfo CentralTestZone()
    {
        TimeZoneInfo.TransitionTime start = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(
            new DateTime(1, 1, 1, 2, 0, 0, DateTimeKind.Unspecified), 3, 5, DayOfWeek.Sunday);
        TimeZoneInfo.TransitionTime end = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(
            new DateTime(1, 1, 1, 3, 0, 0, DateTimeKind.Unspecified), 10, 5, DayOfWeek.Sunday);
        TimeZoneInfo.AdjustmentRule rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1), start, end);
        return TimeZoneInfo.CreateCustomTimeZone(
            "Test/Central",
            TimeSpan.FromHours(1),
            "Test Central",
            "Test Central Standard",
            "Test Central Summer",
            [rule]);
    }
}
