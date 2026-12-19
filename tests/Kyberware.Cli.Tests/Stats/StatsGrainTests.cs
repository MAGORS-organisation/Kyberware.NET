using Kyberware.Cli.Stats;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Stats;

public sealed class StatsGrainTests
{
    [Theory]
    [InlineData("hour", "hour")]
    [InlineData("DAY", "day")]
    [InlineData(" Week ", "week")]
    [InlineData("month", "month")]
    public void A_grain_is_read_ignoring_case_and_spaces(string typed, string expected) =>
        Assert.Equal(expected, StatsGrain.Parse(typed));

    [Theory]
    [InlineData("year", "\"year\" is not a grain. Use hour, day, week or month.")]
    [InlineData("", "\"\" is not a grain. Use hour, day, week or month.")]
    [InlineData("  ", "\"\" is not a grain. Use hour, day, week or month.")]
    public void Anything_else_is_not_a_grain(string typed, string message)
    {
        CliException error = Assert.Throws<CliException>(() => StatsGrain.Parse(typed));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void A_key_typed_as_a_grain_is_not_repeated()
    {
        CliException error = Assert.Throws<CliException>(() => StatsGrain.Parse(CliHarness.ApiKey));

        Assert.DoesNotContain(CliHarness.SecretPart, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, "hour")]
    [InlineData(36, "hour")]
    [InlineData(37, "day")]
    [InlineData(36 * 24, "day")]
    [InlineData((36 * 24) + 1, "week")]
    [InlineData(252 * 24, "week")]
    [InlineData((252 * 24) + 1, "month")]
    [InlineData(731 * 24, "month")]
    public void The_automatic_grain_keeps_the_curve_within_36_buckets(int hours, string expected) =>
        Assert.Equal(expected, StatsGrain.Auto(TimeSpan.FromHours(hours)));

    [Fact]
    public void The_plurals_name_the_buckets()
    {
        Assert.Equal(["hours", "days", "weeks", "months"], StatsGrain.All.Select(StatsGrain.Plural).ToArray());
    }
}
