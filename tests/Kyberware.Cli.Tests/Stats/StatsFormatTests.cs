using System.Globalization;

using Kyberware.Cli.Analytics;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Stats;

namespace Kyberware.Cli.Tests.Stats;

public sealed class StatsFormatTests
{
    [Fact]
    public void A_share_cell_is_a_padded_bar_a_space_and_a_padded_percentage()
    {
        Assert.Equal(new string('█', 20) + "  34.0%", StatsFormat.ShareCell(1m, 0.34m, ChartGlyphs.Full));
        Assert.Equal(UnicodeChart.Bar(0.25m, 20).PadRight(20) + "   9.0%", StatsFormat.ShareCell(0.25m, 0.09m, ChartGlyphs.Full));
        Assert.Equal(new string(' ', 20) + "   0.0%", StatsFormat.ShareCell(0m, 0m, ChartGlyphs.Full));
        Assert.Equal(new string('█', 20) + " 100.0%", StatsFormat.ShareCell(1m, 1m, ChartGlyphs.Full));
    }

    [Fact]
    public void A_rate_cell_is_a_padded_bar_two_spaces_and_the_rate_with_its_base()
    {
        Assert.Equal(new string('█', 20), StatsFormat.RateCell(1m, null, string.Empty, ChartGlyphs.Full).TrimEnd());
        Assert.Equal(
            UnicodeChart.Bar(0.142m, 20).PadRight(20) + "  14.2% of clicks",
            StatsFormat.RateCell(0.142m, 0.142m, "of clicks", ChartGlyphs.Full));
        Assert.Equal(UnicodeChart.Bar(0.037m, 20).PadRight(20) + "   3.7% of clicks", StatsFormat.RateCell(0.037m, 0.0372m, "of clicks", ChartGlyphs.Full));
    }

    [Fact]
    public void Values_confidences_and_points_use_the_invariant_culture_whatever_the_current_one()
    {
        CultureInfo german = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        german.NumberFormat.NumberDecimalSeparator = ",";
        german.NumberFormat.NumberGroupSeparator = ".";
        german.NumberFormat.PercentDecimalSeparator = ",";
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = german;

            Assert.Equal(
                "1,204.50 EUR, -5.00 USD, 3.00",
                StatsFormat.Values(StatsFixtures.Amounts(("EUR", 1204.5000m), ("USD", -5.0000m), (null, 3.0000m))));
            Assert.Null(StatsFormat.Values([]));
            Assert.Equal("0.71", StatsFormat.Confidence(0.71m));
            Assert.Equal("1.00", StatsFormat.Confidence(1m));
            Assert.Equal("0.2 points", StatsFormat.Points(-0.0024m));
            Assert.Equal("1.5 points", StatsFormat.Points(0.015m));
            Assert.Equal("0.3400", StatsFormat.Share(17826, 52431).ToString(CultureInfo.InvariantCulture));
            Assert.Equal("1204.5000", StatsFormat.Raw(1204.5000m));
            Assert.Equal("52431", StatsFormat.Raw(52431L));
            Assert.Equal("2026-11-05T17:42:13.0000000+00:00", StatsFormat.Instant(new DateTimeOffset(2026, 11, 5, 18, 42, 13, TimeSpan.FromHours(1))));
            Assert.Equal("1,204", DisplayFormat.Count(1204));
            Assert.Equal("▲ 12.4%", StatsChange.Count(52431, 46651));
            Assert.Equal("2026-11-05 18:42 to 2026-12-05 18:42", StatsScope.Period(
                new TimeWindow(new DateTimeOffset(2026, 11, 5, 17, 42, 13, TimeSpan.Zero), new DateTimeOffset(2026, 12, 5, 17, 42, 13, TimeSpan.Zero)),
                utcDays: false,
                StatsFixtures.Bratislava));
            Assert.Equal("day", StatsGrain.Parse("DAY"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void A_share_has_four_decimals_and_is_zero_of_nothing()
    {
        Assert.Equal("1.0000", StatsFormat.Share(5, 5).ToString(CultureInfo.InvariantCulture));
        Assert.Equal("0.3333", StatsFormat.Share(1, 3).ToString(CultureInfo.InvariantCulture));
        Assert.Equal("0.6667", StatsFormat.Share(2, 3).ToString(CultureInfo.InvariantCulture));
        Assert.Equal(0m, StatsFormat.Share(0, 0));
    }
}
