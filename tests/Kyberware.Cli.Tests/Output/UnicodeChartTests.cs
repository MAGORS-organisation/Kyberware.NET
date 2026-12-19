using Kyberware.Cli.Output;

namespace Kyberware.Cli.Tests.Output;

public sealed class UnicodeChartTests
{
    [Fact]
    public void The_ticks_are_the_eight_lower_blocks()
    {
        Assert.Equal("▁▂▃▄▅▆▇█", UnicodeChart.Ticks);
        Assert.Equal(8, UnicodeChart.Ticks.Length);
    }

    [Fact]
    public void The_smallest_value_is_the_lowest_tick_and_the_largest_the_full_block()
    {
        Assert.Equal("▁▂▃▄▅▆▇█", UnicodeChart.Sparkline([0, 1, 2, 3, 4, 5, 6, 7], 8));
        Assert.Equal("█▁", UnicodeChart.Sparkline([10, 3], 2));
    }

    [Fact]
    public void Values_between_are_placed_on_a_straight_line_and_rounded()
    {
        // (v - 10) * 7 / 100: 0, 0.35, 3.5, 6.3, 7
        Assert.Equal("▁▁▅▇█", UnicodeChart.Sparkline([10, 15, 60, 100, 110], 5));
    }

    [Fact]
    public void Only_the_last_values_that_fit_are_drawn_and_scaled_among_themselves()
    {
        Assert.Equal("▁█", UnicodeChart.Sparkline([1000, 0, 5, 9], 2));
        Assert.Equal("▁▅█", UnicodeChart.Sparkline([1, 2, 3], 10));
    }

    [Fact]
    public void Equal_values_are_the_lowest_tick_for_zero_and_the_middle_one_otherwise()
    {
        Assert.Equal("▁▁▁", UnicodeChart.Sparkline([0, 0, 0], 3));
        Assert.Equal("▄▄▄▄", UnicodeChart.Sparkline([42, 42, 42, 42], 4));
        Assert.Equal("▄", UnicodeChart.Sparkline([7], 1));
    }

    [Fact]
    public void Extreme_values_do_not_overflow()
    {
        Assert.Equal("▁█", UnicodeChart.Sparkline([long.MinValue, long.MaxValue], 2));
    }

    [Fact]
    public void No_values_or_no_width_draw_nothing()
    {
        Assert.Equal(string.Empty, UnicodeChart.Sparkline([], 10));
        Assert.Equal(string.Empty, UnicodeChart.Sparkline([1, 2, 3], 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => UnicodeChart.Sparkline([1], -1));
    }

    [Theory]
    [InlineData("1", 20, "████████████████████")]
    [InlineData("0.5", 20, "██████████")]
    [InlineData("0.5", 3, "█▌")]
    [InlineData("0.0625", 2, "▏")]
    [InlineData("0.125", 2, "▎")]
    [InlineData("0.1875", 2, "▍")]
    [InlineData("0.25", 2, "▌")]
    [InlineData("0.3125", 2, "▋")]
    [InlineData("0.375", 2, "▊")]
    [InlineData("0.4375", 2, "▉")]
    [InlineData("0.34", 20, "██████▊")]
    [InlineData("0", 20, "")]
    [InlineData("0.001", 20, "")]
    [InlineData("1.5", 4, "████")]
    [InlineData("-0.5", 4, "")]
    [InlineData("0.5", 0, "")]
    public void A_bar_is_full_blocks_and_at_most_one_eighth_block(string share, int width, string expected) =>
        Assert.Equal(expected, UnicodeChart.Bar(decimal.Parse(share, System.Globalization.CultureInfo.InvariantCulture), width));

    [Fact]
    public void A_negative_bar_width_is_a_programming_error() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => UnicodeChart.Bar(0.5m, -1));

    [Fact]
    public void The_full_characters_are_the_default()
    {
        Assert.Equal(UnicodeChart.Sparkline([0, 3, 7], 3, ChartGlyphs.Full), UnicodeChart.Sparkline([0, 3, 7], 3));
        Assert.Equal(UnicodeChart.Bar(0.34m, 20, ChartGlyphs.Full), UnicodeChart.Bar(0.34m, 20));
    }

    [Fact]
    public void A_basic_sparkline_has_three_heights_on_a_straight_line()
    {
        // v * 2 / 7, rounded: 0, 0.29, 0.57, 0.86, 1.14, 1.43, 1.71, 2
        Assert.Equal("__▄▄▄▄██", UnicodeChart.Sparkline([0, 1, 2, 3, 4, 5, 6, 7], 8, ChartGlyphs.Basic));
        Assert.Equal("___", UnicodeChart.Sparkline([0, 0, 0], 3, ChartGlyphs.Basic));
        Assert.Equal("▄▄", UnicodeChart.Sparkline([42, 42], 2, ChartGlyphs.Basic));
    }

    [Theory]
    [InlineData("1", 20, "████████████████████")]
    [InlineData("0.5", 3, "█▌")]
    [InlineData("0.34", 20, "███████")]
    [InlineData("0.33", 20, "██████▌")]
    [InlineData("0.125", 2, "▌")]
    [InlineData("0.1", 2, "")]
    [InlineData("0.375", 2, "█")]
    public void A_basic_bar_is_full_blocks_and_at_most_one_half_block(string share, int width, string expected) =>
        Assert.Equal(
            expected,
            UnicodeChart.Bar(decimal.Parse(share, System.Globalization.CultureInfo.InvariantCulture), width, ChartGlyphs.Basic));

    [Fact]
    public void The_basic_characters_are_all_in_consolas()
    {
        // The block characters Consolas has (checked in its character map): the lower half, the full block and the
        // left half; the underscore is ASCII.
        const string InConsolas = "_▄█▌";
        string basic = ChartGlyphs.Basic.Ticks + ChartGlyphs.Basic.Steady + ChartGlyphs.Basic.Partials;
        Assert.All(basic, character => Assert.Contains(character, InConsolas));
    }
}
