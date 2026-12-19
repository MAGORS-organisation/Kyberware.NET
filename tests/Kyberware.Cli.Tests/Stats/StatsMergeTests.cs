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
    public void Breakdown_rows_are_merged_by_key_and_values_are_absent_only_when_both_are()
    {
        IReadOnlyList<BreakdownRow> first = [new("SK", 10, 2, null), new("CZ", 8, 1, null), new("DE", 3, 0, 5.5000m)];
        IReadOnlyList<BreakdownRow> second = [new("SK", 5, 1, 2.2500m), new("CZ", 1, 0, null), new("AT", 9, 0, null)];

        IReadOnlyList<BreakdownRow> merged = StatsMerge.Breakdown([first, second]);

        Assert.Equal(
            [
                new BreakdownRow("SK", 15, 3, 2.2500m),
                new BreakdownRow("AT", 9, 0, null),
                new BreakdownRow("CZ", 9, 1, null),
                new BreakdownRow("DE", 3, 0, 5.5000m),
            ],
            merged);
    }

    [Fact]
    public void Rows_with_the_same_clicks_are_ordered_by_key_ordinally()
    {
        IReadOnlyList<BreakdownRow> part = [new("b", 5, 0, null), new("B", 5, 0, null), new("a", 5, 0, null), new("z", 6, 0, null)];

        IReadOnlyList<BreakdownRow> merged = StatsMerge.Breakdown([part]);

        Assert.Equal(["z", "B", "a", "b"], merged.Select(row => row.Key).ToArray());
    }

    [Fact]
    public void Two_values_are_added()
    {
        IReadOnlyList<BreakdownRow> merged = StatsMerge.Breakdown([[new("SK", 1, 0, 1.5000m)], [new("SK", 1, 0, 2.2500m)]]);

        Assert.Equal(3.7500m, Assert.Single(merged).Value);
    }
}
