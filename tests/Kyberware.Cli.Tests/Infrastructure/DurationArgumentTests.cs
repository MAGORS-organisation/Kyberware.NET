using Kyberware.Cli.Infrastructure;

namespace Kyberware.Cli.Tests.Infrastructure;

public sealed class DurationArgumentTests
{
    /// <summary>The range of <c>domains verify --timeout</c>.</summary>
    private static readonly TimeSpan TimeoutMinimum = TimeSpan.FromMinutes(1);

    /// <summary>The range of <c>domains verify --timeout</c>.</summary>
    private static readonly TimeSpan TimeoutMaximum = TimeSpan.FromHours(24);

    [Theory]
    [InlineData("30m", 30 * 60)]
    [InlineData("12h", 12 * 3600)]
    [InlineData("1d", 86400)]
    [InlineData("90s", 90)]
    [InlineData("1m", 60)]
    [InlineData("24h", 86400)]
    [InlineData("1440m", 86400)]
    [InlineData("30M", 30 * 60)]
    [InlineData("12H", 12 * 3600)]
    [InlineData("1D", 86400)]
    [InlineData("90S", 90)]
    [InlineData(" 30m ", 30 * 60)]
    [InlineData("010m", 10 * 60)]
    public void A_count_and_a_unit_in_either_case_is_a_duration(string text, int seconds)
    {
        TimeSpan value = DurationArgument.Parse(text, "--timeout", TimeoutMinimum, TimeoutMaximum);

        Assert.Equal(TimeSpan.FromSeconds(seconds), value);
    }

    [Fact]
    public void The_largest_count_is_six_digits()
    {
        TimeSpan value = DurationArgument.Parse("999999s", "--expires-in", TimeSpan.FromSeconds(1), TimeSpan.FromDays(3650));

        Assert.Equal(TimeSpan.FromSeconds(999_999), value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("90")]
    [InlineData("d")]
    [InlineData("0m")]
    [InlineData("000000h")]
    [InlineData("1000000s")]
    [InlineData("0000001m")]
    [InlineData("-5m")]
    [InlineData("+5m")]
    [InlineData("1.5h")]
    [InlineData("1,5h")]
    [InlineData("1 h")]
    [InlineData("10w")]
    [InlineData("10mins")]
    [InlineData("1h30m")]
    [InlineData("PT1H")]
    [InlineData("٣m")]
    public void Anything_else_is_a_usage_error_that_names_the_option(string text)
    {
        CliException ex = Assert.Throws<CliException>(() => DurationArgument.Parse(text, "--timeout", TimeoutMinimum, TimeoutMaximum));

        Assert.Equal("--timeout needs a duration such as 90d, 12h or 30m.", ex.Message);
        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Null(ex.Hint);
    }

    [Theory]
    [InlineData("59s")]
    [InlineData("25h")]
    [InlineData("2d")]
    [InlineData("1441m")]
    public void A_duration_outside_the_range_names_the_range(string text)
    {
        CliException ex = Assert.Throws<CliException>(() => DurationArgument.Parse(text, "--timeout", TimeoutMinimum, TimeoutMaximum));

        Assert.Equal("--timeout must be between 1 minute and 24 hours.", ex.Message);
        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
    }

    [Fact]
    public void The_range_of_key_expiry_is_named_in_days()
    {
        CliException ex = Assert.Throws<CliException>(
            () => DurationArgument.Parse("3651d", "--expires-in", TimeSpan.FromMinutes(1), TimeSpan.FromDays(3650)));

        Assert.Equal("--expires-in must be between 1 minute and 3650 days.", ex.Message);
        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal(TimeSpan.FromDays(3650), DurationArgument.Parse("3650d", "--expires-in", TimeSpan.FromMinutes(1), TimeSpan.FromDays(3650)));
    }

    [Theory]
    [InlineData(1, "1 second")]
    [InlineData(30, "30 seconds")]
    [InlineData(90, "90 seconds")]
    [InlineData(60, "1 minute")]
    [InlineData(600, "10 minutes")]
    [InlineData(5400, "90 minutes")]
    [InlineData(3600, "1 hour")]
    [InlineData(7200, "2 hours")]
    [InlineData(86400, "24 hours")]
    [InlineData(129600, "36 hours")]
    [InlineData(172800, "2 days")]
    [InlineData(7776000, "90 days")]
    [InlineData(315360000, "3650 days")]
    [InlineData(0, "0 seconds")]
    public void Format_uses_the_largest_whole_unit(int seconds, string expected)
    {
        Assert.Equal(expected, DurationArgument.Format(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void Format_rounds_a_fraction_of_a_second_up_and_counts_a_negative_duration_as_zero()
    {
        Assert.Equal("2 seconds", DurationArgument.Format(TimeSpan.FromTicks(15_000_000)));
        Assert.Equal("0 seconds", DurationArgument.Format(TimeSpan.FromSeconds(-5)));
    }

    [Fact]
    public void A_range_whose_minimum_exceeds_its_maximum_is_a_programming_error()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => DurationArgument.Parse("1h", "--timeout", TimeSpan.FromHours(2), TimeSpan.FromHours(1)));
    }

    [Theory]
    [InlineData("--interval", "5s or 30s", "--interval needs a duration such as 5s or 30s.")]
    [InlineData("--last", "15m or 1h", "--last needs a duration such as 15m or 1h.")]
    [InlineData("--stop-after", "30m or 8h", "--stop-after needs a duration such as 30m or 8h.")]
    public void An_option_may_name_examples_inside_its_range(string optionName, string examples, string message)
    {
        CliException ex = Assert.Throws<CliException>(
            () => DurationArgument.Parse("5", optionName, TimeSpan.FromSeconds(2), TimeSpan.FromDays(30), examples));

        Assert.Equal(message, ex.Message);
        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
    }

    [Fact]
    public void Examples_change_only_the_text_for_a_value_that_is_no_duration()
    {
        CliException range = Assert.Throws<CliException>(
            () => DurationArgument.Parse("61s", "--interval", TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(60), "5s or 30s"));

        Assert.Equal("--interval must be between 2 seconds and 1 minute.", range.Message);
        Assert.Equal(TimeSpan.FromSeconds(5), DurationArgument.Parse("5s", "--interval", TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(60), "5s or 30s"));
    }

    [Fact]
    public void Without_examples_the_existing_text_stays()
    {
        CliException ex = Assert.Throws<CliException>(() => DurationArgument.Parse("soon", "--expires-in", TimeoutMinimum, TimeoutMaximum));

        Assert.Equal("--expires-in needs a duration such as 90d, 12h or 30m.", ex.Message);
    }
}
