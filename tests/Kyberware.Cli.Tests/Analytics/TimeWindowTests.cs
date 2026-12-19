using Kyberware.Cli.Analytics;
using Kyberware.Cli.Tests.Infrastructure;

namespace Kyberware.Cli.Tests.Analytics;

public sealed class TimeWindowTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 17, 42, 13, TimeSpan.Zero);

    private static readonly TimeZoneInfo Central = FixedTimeProvider.CentralTestZone();

    [Fact]
    public void Without_options_the_period_is_the_30_days_before_now()
    {
        TimeWindow window = TimeWindow.Parse(null, null, null, Now, Central);

        Assert.Equal(Now, window.To);
        Assert.Equal(Now - TimeSpan.FromDays(30), window.From);
        Assert.Equal(TimeWindow.DefaultLength, window.Length);
    }

    [Fact]
    public void Last_sets_the_length_before_the_end()
    {
        TimeWindow window = TimeWindow.Parse(null, null, "7d", Now, Central);

        Assert.Equal(Now - TimeSpan.FromDays(7), window.From);
        Assert.Equal(Now, window.To);

        TimeWindow hours = TimeWindow.Parse(null, "2026-11-30T12:00Z", "24h", Now, Central);

        Assert.Equal(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero), hours.From);
        Assert.Equal(new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero), hours.To);
    }

    [Fact]
    public void A_from_date_starts_at_local_midnight_and_the_end_defaults_to_now()
    {
        TimeWindow window = TimeWindow.Parse("2026-11-01", null, null, Now, Central);

        Assert.Equal(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.FromHours(1)), window.From);
        Assert.Equal(Now, window.To);
    }

    [Fact]
    public void A_to_date_includes_that_whole_day()
    {
        TimeWindow window = TimeWindow.Parse("2026-11-01", "2026-11-30", null, Now, Central);

        Assert.Equal(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.FromHours(1)), window.From);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.FromHours(1)), window.To);
        Assert.Equal(TimeSpan.FromDays(30), window.Length);
    }

    [Fact]
    public void A_to_date_in_summer_ends_at_local_midnight_of_summer_time()
    {
        TimeWindow window = TimeWindow.Parse(null, " 2026-07-14 ", "1d", Now, Central);

        Assert.Equal(new DateTimeOffset(2026, 7, 15, 0, 0, 0, TimeSpan.FromHours(2)), window.To);
        Assert.Equal(new DateTimeOffset(2026, 7, 14, 0, 0, 0, TimeSpan.FromHours(2)), window.From);
    }

    [Fact]
    public void Last_counts_hours_back_across_the_spring_change()
    {
        // 2026-03-29 has 23 hours in Test/Central; --last 1d counts 24 hours back from the end of that day.
        TimeWindow window = TimeWindow.Parse(null, "2026-03-29", "1d", Now, Central);

        Assert.Equal(new DateTimeOffset(2026, 3, 30, 0, 0, 0, TimeSpan.FromHours(2)), window.To);
        Assert.Equal(new DateTimeOffset(2026, 3, 28, 23, 0, 0, TimeSpan.FromHours(1)), window.From);
    }

    [Theory]
    [InlineData("2026-11-30T12:00", "2026-11-30T11:00:00Z")]
    [InlineData("2026-11-30T12:00Z", "2026-11-30T12:00:00Z")]
    [InlineData("2026-11-30T12:00:00+05:00", "2026-11-30T07:00:00Z")]
    public void A_to_time_is_taken_as_it_is(string to, string expectedUtc)
    {
        TimeWindow window = TimeWindow.Parse(null, to, null, Now, Central);

        Assert.Equal(expectedUtc, TimeWindow.Wire(window.To));
    }

    [Fact]
    public void A_time_in_the_spring_gap_is_refused_with_the_text_of_the_time_options()
    {
        CliException error = Assert.Throws<CliException>(() => TimeWindow.Parse("2026-03-29T02:30", null, null, Now, Central));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(
            "2026-03-29T02:30 does not exist in Test/Central (the clocks change then). Add an offset, for example 2026-03-29T02:30+01:00.",
            error.Message);
    }

    [Fact]
    public void A_to_date_whose_next_midnight_is_skipped_ends_where_the_next_day_starts()
    {
        TimeZoneInfo zone = MidnightZone();
        DateTime skipped = new(2026, 9, 6, 0, 0, 0, DateTimeKind.Unspecified);
        Assert.True(zone.IsInvalidTime(skipped));

        TimeWindow window = TimeWindow.Parse(null, "2026-09-05", "1d", Now, zone);

        Assert.Equal(new DateTime(2026, 9, 6), TimeZoneInfo.ConvertTime(window.To, zone).Date);
        Assert.Equal(new DateTime(2026, 9, 5), TimeZoneInfo.ConvertTime(window.To.AddTicks(-1), zone).Date);
    }

    [Fact]
    public void A_to_date_whose_next_midnight_occurs_twice_ends_at_the_first()
    {
        TimeZoneInfo zone = MidnightZone();
        DateTime repeated = new(2026, 4, 5, 0, 0, 0, DateTimeKind.Unspecified);
        Assert.True(zone.IsAmbiguousTime(repeated));

        TimeWindow window = TimeWindow.Parse(null, "2026-04-04", "1d", Now, zone);

        Assert.Equal(repeated, TimeZoneInfo.ConvertTime(window.To, zone).DateTime);
        Assert.Equal(new DateTime(2026, 4, 4), TimeZoneInfo.ConvertTime(window.To.AddTicks(-1), zone).Date);
        Assert.Equal(new DateTime(2026, 4, 5), TimeZoneInfo.ConvertTime(window.To.AddHours(1), zone).Date);
    }

    [Fact]
    public void Last_and_from_together_are_a_usage_error()
    {
        CliException error = Assert.Throws<CliException>(() => TimeWindow.Parse("2026-11-01", null, "7d", Now, Central));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Use either --last or --from, not both.", error.Message);
    }

    [Theory]
    [InlineData("2026-11-30T12:00Z", "2026-11-30T12:00Z")]
    [InlineData("2026-12-01", "2026-11-30")]
    [InlineData("2026-12-06", null)]
    public void A_period_that_does_not_start_before_its_end_is_a_usage_error(string from, string? to)
    {
        CliException error = Assert.Throws<CliException>(() => TimeWindow.Parse(from, to, null, Now, Central));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("The period must start before it ends.", error.Message);
    }

    [Fact]
    public void A_period_of_exactly_731_days_is_allowed_and_one_second_more_is_not()
    {
        TimeWindow longest = TimeWindow.Parse("2024-01-01T00:00Z", "2026-01-01T00:00Z", null, Now, Central);

        Assert.Equal(TimeSpan.FromDays(TimeWindow.MaxDays), longest.Length);
        Assert.Equal(TimeSpan.FromDays(731), TimeWindow.Parse(null, null, "731d", Now, Central).Length);

        CliException error = Assert.Throws<CliException>(
            () => TimeWindow.Parse("2024-01-01T00:00Z", "2026-01-01T00:00:01Z", null, Now, Central));
        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("A period may cover at most 731 days.", error.Message);
    }

    [Theory]
    [InlineData("732d", "--last must be between 1 minute and 731 days.")]
    [InlineData("30s", "--last must be between 1 minute and 731 days.")]
    [InlineData("30", "--last needs a duration such as 90d, 12h or 30m.")]
    [InlineData("", "--last needs a duration such as 90d, 12h or 30m.")]
    public void Last_is_a_duration_from_1_minute_to_731_days(string last, string message)
    {
        CliException error = Assert.Throws<CliException>(() => TimeWindow.Parse(null, null, last, Now, Central));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(message, error.Message);
    }

    [Theory]
    [InlineData("yesterday", null)]
    [InlineData(null, "2026-13-01")]
    [InlineData(null, "30.11.2026")]
    public void A_value_that_is_no_time_is_refused_with_the_text_of_the_time_options(string? from, string? to)
    {
        CliException error = Assert.Throws<CliException>(() => TimeWindow.Parse(from, to, null, Now, Central));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.EndsWith(
            "is not a date and time. Use ISO 8601, for example 2026-12-24T18:00 or 2026-12-24T17:00:00Z.",
            error.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_to_date_at_the_end_of_the_calendar_is_refused()
    {
        CliException error = Assert.Throws<CliException>(() => TimeWindow.Parse(null, "9999-12-31", null, Now, Central));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.StartsWith("\"9999-12-31\" is not a date and time.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Wire_is_utc_to_the_second()
    {
        DateTimeOffset instant = new DateTimeOffset(2026, 11, 5, 18, 42, 13, TimeSpan.FromHours(1)).AddMilliseconds(987);

        Assert.Equal("2026-11-05T17:42:13Z", TimeWindow.Wire(instant));
    }

    [Fact]
    public void The_previous_period_has_the_same_length_and_ends_where_this_one_starts()
    {
        DateTimeOffset from = new(2026, 11, 5, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset to = new(2026, 12, 5, 0, 0, 0, TimeSpan.Zero);
        TimeWindow window = new(from, to);

        Assert.Equal(TimeSpan.FromDays(30), window.Length);
        Assert.Equal(new TimeWindow(new DateTimeOffset(2026, 10, 6, 0, 0, 0, TimeSpan.Zero), from), window.Previous);
        Assert.Equal(window.Length, window.Previous.Length);
    }

    [Fact]
    public void The_text_of_a_period_names_its_ends_only()
    {
        TimeWindow window = new(new DateTimeOffset(2026, 11, 5, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero));

        Assert.Equal(
            "TimeWindow { From = 2026-11-05T00:00:00.0000000+00:00, To = 2026-12-05T00:00:00.0000000+00:00 }",
            window.ToString());
    }

    /// <summary>
    /// A zone of the southern hemisphere at UTC-04:00 whose clocks jump from 00:00 to 01:00 on 6 September
    /// and go back from 01:00 to 00:00 on 5 April, so one midnight is skipped and one occurs twice.
    /// </summary>
    private static TimeZoneInfo MidnightZone()
    {
        TimeZoneInfo.TransitionTime start = TimeZoneInfo.TransitionTime.CreateFixedDateRule(
            new DateTime(1, 1, 1, 0, 0, 0, DateTimeKind.Unspecified), 9, 6);
        TimeZoneInfo.TransitionTime end = TimeZoneInfo.TransitionTime.CreateFixedDateRule(
            new DateTime(1, 1, 1, 1, 0, 0, DateTimeKind.Unspecified), 4, 5);
        TimeZoneInfo.AdjustmentRule rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1), start, end);
        return TimeZoneInfo.CreateCustomTimeZone(
            "Test/Midnight",
            TimeSpan.FromHours(-4),
            "Test Midnight",
            "Test Midnight Standard",
            "Test Midnight Summer",
            [rule]);
    }
}
