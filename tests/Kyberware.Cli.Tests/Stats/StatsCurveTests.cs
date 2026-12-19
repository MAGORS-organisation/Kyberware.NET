using Kyberware.Cli.Stats;
using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Tests.Stats;

public sealed class StatsCurveTests
{
    private static readonly DateTimeOffset From = new(2026, 11, 5, 17, 42, 13, TimeSpan.Zero);

    [Fact]
    public void A_leading_partial_bucket_is_left_out()
    {
        IReadOnlyList<TimeSeriesPoint> points = Days(new DateTimeOffset(2026, 11, 5, 0, 0, 0, TimeSpan.Zero), 31);

        IReadOnlyList<TimeSeriesPoint> drawn = StatsCurve.Select(points, From);

        Assert.Equal(30, drawn.Count);
        Assert.Equal(points[1], drawn[0]);
        Assert.Equal(30, StatsCurve.Available(points, From));
        Assert.Equal("Per day", StatsCurve.Header("day", drawn.Count, StatsCurve.Available(points, From)));
    }

    [Fact]
    public void The_only_bucket_is_kept_even_when_it_is_partial()
    {
        IReadOnlyList<TimeSeriesPoint> points = Days(new DateTimeOffset(2026, 11, 5, 0, 0, 0, TimeSpan.Zero), 1);

        Assert.Single(StatsCurve.Select(points, From));
        Assert.Equal(1, StatsCurve.Available(points, From));
    }

    [Fact]
    public void A_first_bucket_that_starts_with_the_period_is_kept()
    {
        DateTimeOffset start = new(2026, 11, 5, 0, 0, 0, TimeSpan.Zero);
        IReadOnlyList<TimeSeriesPoint> points = Days(start, 10);

        Assert.Equal(10, StatsCurve.Select(points, start).Count);
    }

    [Fact]
    public void Only_the_newest_36_buckets_are_drawn()
    {
        DateTimeOffset start = new(2026, 11, 5, 18, 0, 0, TimeSpan.Zero);
        IReadOnlyList<TimeSeriesPoint> points = [.. Enumerable.Range(0, 721).Select(i => new TimeSeriesPoint(start.AddHours(i), i, 0, 0))];

        IReadOnlyList<TimeSeriesPoint> drawn = StatsCurve.Select(points, new DateTimeOffset(2026, 11, 5, 17, 42, 13, TimeSpan.Zero) + TimeSpan.FromMinutes(18));

        Assert.Equal(StatsCurve.MaxPoints, drawn.Count);
        Assert.Equal(points[^1], drawn[^1]);
        Assert.Equal(points[^36], drawn[0]);
        Assert.Equal("Last 36 hours", StatsCurve.Header("hour", drawn.Count, 721));
    }

    [Fact]
    public void No_bucket_draws_nothing()
    {
        Assert.Empty(StatsCurve.Select([], From));
        Assert.Equal("Per week", StatsCurve.Header("week", 0, 0));
    }

    private static IReadOnlyList<TimeSeriesPoint> Days(DateTimeOffset first, int count) =>
        [.. Enumerable.Range(0, count).Select(i => new TimeSeriesPoint(first.AddDays(i), 100 + i, 10, 1))];
}
