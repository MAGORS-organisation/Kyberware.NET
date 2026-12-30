using Kyberware.Cli.Stats;
using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Tests.Stats;

public sealed class StatsMergeTests
{
    [Fact]
    public void Funnels_are_summed_with_the_rate_of_the_server()
    {
        FunnelSummary merged = StatsMerge.Funnel([new FunnelSummary(1000, 100, 80, 10, 0.0100m), new FunnelSummary(3000, 200, 150, 20, 0.0067m)]);

        Assert.Equal(new FunnelSummary(4000, 300, 230, 30, 0.0075m), merged);
        Assert.Equal("0.0075", merged.ConversionRate.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Attributed_installs_never_exceed_the_installs()
    {
        FunnelSummary merged = StatsMerge.Funnel([new FunnelSummary(10, 5, 5, 0, 0m), new FunnelSummary(10, 1, 3, 0, 0m)]);

        Assert.Equal(6, merged.Attributed);
    }

    [Fact]
    public void The_rate_rounds_half_away_from_zero()
    {
        FunnelSummary merged = StatsMerge.Funnel([new FunnelSummary(10000, 0, 0, 1, 0.0001m), new FunnelSummary(10000, 0, 0, 0, 0m)]);

        // 1 / 20000 = 0.00005
        Assert.Equal(0.0001m, merged.ConversionRate);
    }

    [Fact]
    public void Without_clicks_the_rate_is_zero()
    {
        FunnelSummary merged = StatsMerge.Funnel([new FunnelSummary(0, 3, 1, 2, 0m), new FunnelSummary(0, 1, 0, 1, 0m)]);

        Assert.Equal(0m, merged.ConversionRate);
        Assert.Equal(3, merged.Conversions);
    }

    [Fact]
    public void One_part_is_kept_as_the_server_sent_it()
    {
        FunnelSummary part = new(52431, 6523, 5102, 812, 0.0155m);

        Assert.Same(part, StatsMerge.Funnel([part]));
    }

    [Fact]
    public void Buckets_two_parts_share_are_summed_and_ordered()
    {
        DateTimeOffset week = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset month = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        IReadOnlyList<TimeSeriesPoint> first = [new(week.AddDays(-7), 5, 1, 0), new(week, 10, 2, 1)];
        IReadOnlyList<TimeSeriesPoint> second = [new(week.ToOffset(TimeSpan.FromHours(1)), 3, 1, 1), new(month, 4, 0, 0)];

        IReadOnlyList<TimeSeriesPoint> merged = StatsMerge.Points([first, second]);

        Assert.Equal(3, merged.Count);
        Assert.Equal(new TimeSeriesPoint(week.AddDays(-7), 5, 1, 0), merged[0]);
        Assert.Equal(week, merged[1].Bucket);
        Assert.Equal((13L, 3L, 2L), (merged[1].Clicks, merged[1].Installs, merged[1].Conversions));
        Assert.Equal(month, merged[2].Bucket);
    }

    [Fact]
    public void Breakdown_rows_are_merged_by_key_and_values_are_empty_only_when_both_are()
    {
        IReadOnlyList<BreakdownRow> first = [Row("SK", 10, 2), Row("CZ", 8, 1), Row("DE", 3, 0, ("EUR", 5.5000m))];
        IReadOnlyList<BreakdownRow> second = [Row("SK", 5, 1, ("EUR", 2.2500m)), Row("CZ", 1, 0), Row("AT", 9, 0)];

        IReadOnlyList<BreakdownRow> merged = StatsMerge.Breakdown([first, second]);

        Assert.Equal(["SK 15 3 [EUR=2.2500]", "AT 9 0 []", "CZ 9 1 []", "DE 3 0 [EUR=5.5000]"], StatsFixtures.Texts(merged));
    }

    [Fact]
    public void Rows_with_the_same_clicks_are_ordered_by_key_ordinally()
    {
        IReadOnlyList<BreakdownRow> part = [Row("b", 5, 0), Row("B", 5, 0), Row("a", 5, 0), Row("z", 6, 0)];

        IReadOnlyList<BreakdownRow> merged = StatsMerge.Breakdown([part]);

        Assert.Equal(["z", "B", "a", "b"], merged.Select(row => row.Key).ToArray());
    }

    [Fact]
    public void Two_values_are_added_only_when_they_have_the_same_currency()
    {
        IReadOnlyList<BreakdownRow> merged = StatsMerge.Breakdown(
        [
            [Row("SK", 1, 0, ("EUR", 1.5000m), ("USD", 4.0000m), (null, 1.0000m))],
            [Row("SK", 1, 0, ("CZK", 9.0000m), ("EUR", 2.2500m), (null, 0.5000m))],
        ]);

        Assert.Equal(["SK 2 0 [CZK=9.0000;EUR=3.7500;USD=4.0000;unknown=1.5000]"], StatsFixtures.Texts(merged));
    }

    [Fact]
    public void A_row_is_marked_when_one_part_does_not_have_all_its_amounts()
    {
        IReadOnlyList<BreakdownRow> merged = StatsMerge.Breakdown(
        [
            [Row("SK", 3, 0) with { ValuesTruncated = true }, Row("CZ", 2, 0), Row("AT", 1, 0)],
            [Row("SK", 3, 0), Row("CZ", 2, 0) with { ValuesTruncated = true }, Row("AT", 1, 0)],
        ]);

        Assert.Equal([("SK", true), ("CZ", true), ("AT", (bool?)null)], merged.Select(row => (row.Key, row.ValuesTruncated)));
    }

    private static BreakdownRow Row(string key, long clicks, long installs, params (string? Currency, decimal Value)[] amounts) =>
        new(key, clicks, installs) { Values = StatsFixtures.Amounts(amounts) };
}
