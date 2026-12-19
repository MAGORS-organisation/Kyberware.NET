using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Infrastructure;

public sealed class TimeArgumentTests
{
    private static readonly TimeZoneInfo Central = FixedTimeProvider.CentralTestZone();

    [Theory]
    [InlineData("2026-12-24T17:00:00Z", "2026-12-24T17:00:00.0000000+00:00")]
    [InlineData("2026-12-24T17:00Z", "2026-12-24T17:00:00.0000000+00:00")]
    [InlineData("2026-12-24t17:00:00z", "2026-12-24T17:00:00.0000000+00:00")]
    [InlineData("2026-12-24T18:00:00+01:00", "2026-12-24T18:00:00.0000000+01:00")]
    [InlineData("2026-12-24T12:30:00-05:30", "2026-12-24T12:30:00.0000000-05:30")]
    [InlineData(" 2026-12-24T17:00:30.25Z ", "2026-12-24T17:00:30.2500000+00:00")]
    public void A_value_with_an_offset_is_taken_as_given(string text, string expected) =>
        Assert.Equal(expected, DisplayFormat.Iso(TimeArgument.Parse(text, Central)));

    [Theory]
    [InlineData("2026-12-24T18:00", "2026-12-24T18:00:00.0000000+01:00")]
    [InlineData("2026-12-24 18:00:15", "2026-12-24T18:00:15.0000000+01:00")]
    [InlineData("2026-07-01T18:00", "2026-07-01T18:00:00.0000000+02:00")]
    [InlineData("2026-12-24", "2026-12-24T00:00:00.0000000+01:00")]
    public void A_value_without_an_offset_is_local_time(string text, string expected) =>
        Assert.Equal(expected, DisplayFormat.Iso(TimeArgument.Parse(text, Central)));

    [Fact]
    public void A_date_alone_is_midnight_in_utc_when_the_zone_is_utc()
    {
        DateTimeOffset value = TimeArgument.Parse("2026-12-24", TimeZoneInfo.Utc);

        Assert.Equal(new DateTimeOffset(2026, 12, 24, 0, 0, 0, TimeSpan.Zero), value);
    }

    [Fact]
    public void A_local_time_in_the_spring_gap_is_refused_with_an_example()
    {
        CliException error = Assert.Throws<CliException>(() => TimeArgument.Parse("2026-03-29T02:30", Central));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(
            "2026-03-29T02:30 does not exist in Test/Central (the clocks change then). Add an offset, for example 2026-03-29T02:30+01:00.",
            error.Message);
    }

    [Fact]
    public void A_local_time_in_the_autumn_overlap_is_refused_with_an_example()
    {
        CliException error = Assert.Throws<CliException>(() => TimeArgument.Parse("2026-10-25T02:30", Central));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.StartsWith(
            "2026-10-25T02:30 occurs twice in Test/Central (the clocks go back then). Add an offset, for example 2026-10-25T02:30+0",
            error.Message,
            StringComparison.Ordinal);
        Assert.Matches(@"2026-10-25T02:30\+0[12]:00\.$", error.Message);
    }

    [Fact]
    public void The_same_text_with_an_offset_is_accepted_in_the_gap_and_the_overlap()
    {
        Assert.Equal(
            new DateTimeOffset(2026, 3, 29, 1, 30, 0, TimeSpan.Zero),
            TimeArgument.Parse("2026-03-29T02:30+01:00", Central).ToUniversalTime());
        Assert.Equal(
            new DateTimeOffset(2026, 10, 25, 0, 30, 0, TimeSpan.Zero),
            TimeArgument.Parse("2026-10-25T02:30+02:00", Central).ToUniversalTime());
    }

    [Theory]
    [InlineData("tomorrow")]
    [InlineData("")]
    [InlineData("2026-13-01T10:00")]
    [InlineData("2026-12-24T25:00")]
    [InlineData("2026-12-24Z")]
    [InlineData("24.12.2026 18:00")]
    [InlineData("2026-12-24T18:00+15:00")]
    [InlineData("2026-12-24T18")]
    public void Anything_else_is_not_a_date_and_time(string text)
    {
        CliException error = Assert.Throws<CliException>(() => TimeArgument.Parse(text, Central));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(
            "\"" + text.Trim() + "\" is not a date and time. Use ISO 8601, for example 2026-12-24T18:00 or 2026-12-24T17:00:00Z.",
            error.Message);
    }

    [Theory]
    [InlineData("kyberware_AbCd1234_aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "[redacted]")]
    [InlineData(" 2026-12-24 kyberware_AbCd1234_aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa ", "2026-12-24 [redacted]")]
    public void A_key_pasted_as_the_time_is_not_repeated(string text, string shown)
    {
        CliException error = Assert.Throws<CliException>(() => TimeArgument.Parse(text, Central));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(
            "\"" + shown + "\" is not a date and time. Use ISO 8601, for example 2026-12-24T18:00 or 2026-12-24T17:00:00Z.",
            error.Message);
        Assert.DoesNotContain("aaaaaaaaaaaaaaaaaaaa", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0001-01-01", 1)]
    [InlineData("0001-01-01T00:30", 1)]
    [InlineData("9999-12-31T23:30", -5)]
    public void A_local_time_whose_instant_falls_outside_years_1_to_9999_is_not_a_date_and_time(string text, int hours)
    {
        TimeZoneInfo zone = TimeZoneInfo.CreateCustomTimeZone("Test/Fixed", TimeSpan.FromHours(hours), "Test Fixed", "Test Fixed");

        CliException error = Assert.Throws<CliException>(() => TimeArgument.Parse(text, zone));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(
            "\"" + text + "\" is not a date and time. Use ISO 8601, for example 2026-12-24T18:00 or 2026-12-24T17:00:00Z.",
            error.Message);
    }

    [Fact]
    public void The_first_and_last_days_are_accepted_where_the_instant_stays_inside_the_calendar()
    {
        Assert.Equal(DateTimeOffset.MinValue, TimeArgument.Parse("0001-01-01", TimeZoneInfo.Utc));
        Assert.Equal(
            new DateTimeOffset(9999, 12, 31, 23, 30, 0, TimeSpan.FromHours(1)),
            TimeArgument.Parse("9999-12-31T23:30", Central));
    }

    [Fact]
    public void Display_times_are_local_to_the_minute_and_csv_keeps_the_instant()
    {
        DateTimeOffset instant = new(2026, 12, 24, 17, 0, 59, TimeSpan.Zero);

        Assert.Equal("2026-12-24 18:00", DisplayFormat.Timestamp(instant, Central));
        Assert.Equal("2026-12-24 17:00", DisplayFormat.Timestamp(instant, TimeZoneInfo.Utc));
        Assert.Equal("2026-12-24 18:00", DisplayFormat.Timestamp((DateTimeOffset?)instant, Central));
        Assert.Null(DisplayFormat.Timestamp((DateTimeOffset?)null, Central));
        Assert.Equal("2026-12-24T17:00:59.0000000+00:00", DisplayFormat.Iso(instant));
    }
}
