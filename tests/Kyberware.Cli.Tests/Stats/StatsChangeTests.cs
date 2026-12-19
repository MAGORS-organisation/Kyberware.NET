using Kyberware.Cli.Stats;
using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Tests.Stats;

public sealed class StatsChangeTests
{
    [Theory]
    [InlineData(52431, 46651, "▲ 12.4%")]
    [InlineData(812, 837, "▼ 3.0%")]
    [InlineData(10, 10, "no change")]
    [InlineData(0, 0, "no change")]
    [InlineData(5, 0, "new")]
    [InlineData(0, 5, "▼ 100.0%")]
    [InlineData(300, 100, "▲ 200.0%")]
    public void A_count_changes_by_a_percentage_of_the_comparison_period(long current, long previous, string expected) =>
        Assert.Equal(expected, StatsChange.Count(current, previous));

    [Fact]
    public void A_rate_changes_by_points()
    {
        Assert.Equal("▼ 0.2 points", StatsChange.Rate(Funnel(52431, 0.0155m), Funnel(46651, 0.0179m)));
        Assert.Equal("▲ 1.5 points", StatsChange.Rate(Funnel(100, 0.0300m), Funnel(100, 0.0150m)));
    }

    [Fact]
    public void Equal_rates_are_no_change()
    {
        Assert.Equal("no change", StatsChange.Rate(Funnel(100, 0.0200m), Funnel(300, 0.02m)));
    }

    [Fact]
    public void A_rate_against_a_period_without_clicks_is_new_or_no_change()
    {
        Assert.Equal("new", StatsChange.Rate(Funnel(10, 0.1000m), Funnel(0, 0m)));
        Assert.Equal("no change", StatsChange.Rate(Funnel(0, 0m), Funnel(0, 0m)));
    }

    private static FunnelSummary Funnel(long clicks, decimal rate) => new(clicks, 0, 0, 0, rate);
}
