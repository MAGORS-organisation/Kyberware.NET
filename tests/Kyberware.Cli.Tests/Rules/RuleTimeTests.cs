using Kyberware.Cli.Rules;

namespace Kyberware.Cli.Tests.Rules;

public sealed class RuleTimeTests
{
    [Theory]
    [InlineData("2026-12-24T18:00:00Z", 2026, 12, 24, 18, 0, 0, 0)]
    [InlineData("2026-12-24T18:00Z", 2026, 12, 24, 18, 0, 0, 0)]
    [InlineData("2026-12-24t18:00:00z", 2026, 12, 24, 18, 0, 0, 0)]
    [InlineData("2026-12-24 18:00:00Z", 2026, 12, 24, 18, 0, 0, 0)]
    [InlineData("2026-12-24T19:00:00+01:00", 2026, 12, 24, 19, 0, 0, 60)]
    [InlineData("2026-12-24T19:00+0100", 2026, 12, 24, 19, 0, 0, 60)]
    [InlineData("2026-12-24T13:00:00-05", 2026, 12, 24, 13, 0, 0, -300)]
    [InlineData("2026-12-24T23:45:00+05:45", 2026, 12, 24, 23, 45, 0, 345)]
    [InlineData(" 2026-12-24T18:00:00Z ", 2026, 12, 24, 18, 0, 0, 0)]
    [InlineData("2026-12-24", 2026, 12, 24, 0, 0, 0, 0)]
    [InlineData("2028-02-29", 2028, 2, 29, 0, 0, 0, 0)]
    public void Instants_with_an_offset_and_dates_alone_are_read(
        string text, int year, int month, int day, int hour, int minute, int second, int offsetMinutes)
    {
        Assert.True(RuleTime.TryParse(text, out DateTimeOffset value));

        DateTimeOffset expected = new(year, month, day, hour, minute, second, TimeSpan.FromMinutes(offsetMinutes));
        Assert.Equal(expected, value);
        Assert.Equal(expected.Offset, value.Offset);
    }

    [Fact]
    public void Fraction_of_a_second_is_kept()
    {
        Assert.True(RuleTime.TryParse("2026-12-24T18:00:00.1234567Z", out DateTimeOffset value));

        Assert.Equal(new DateTimeOffset(2026, 12, 24, 18, 0, 0, TimeSpan.Zero).AddTicks(1234567), value);
        Assert.True(RuleTime.TryParse("2026-12-24T18:00:00.5+01:00", out DateTimeOffset half));
        Assert.Equal(500, half.Millisecond);
    }

    [Theory]
    [InlineData("2026-12-24T18:00")]
    [InlineData("2026-12-24T18:00:00")]
    [InlineData("2026-12-24T18:00:00.000")]
    [InlineData("2026-12-24T24:00Z")]
    [InlineData("2026-12-24T18:60Z")]
    [InlineData("2026-13-01")]
    [InlineData("2026-02-29")]
    [InlineData("0000-01-01")]
    [InlineData("2026-12-24T18:00+15:00")]
    [InlineData("2026-12-24T18:00+01:60")]
    [InlineData("26-12-24")]
    [InlineData("2026-12-24T18Z")]
    [InlineData("24.12.2026")]
    [InlineData("tomorrow")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("２０２６-12-24")]
    [InlineData("0001-01-01T00:00+01:00")]
    public void Local_times_and_other_text_are_refused(string text)
    {
        Assert.False(RuleTime.TryParse(text, out DateTimeOffset value));
        Assert.Equal(default, value);
    }
}
