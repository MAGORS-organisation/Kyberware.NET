using Kyberware.Cli.Watch;

namespace Kyberware.Cli.Tests.Watch;

public sealed class MetricSeriesTests
{
    [Fact]
    public void A_new_series_has_no_samples()
    {
        Assert.Empty(new MetricSeries().Samples);
    }

    [Fact]
    public void Samples_are_kept_oldest_first()
    {
        MetricSeries series = new();

        series.Add(3);
        series.Add(1);
        series.Add(2);

        Assert.Equal([3L, 1L, 2L], series.Samples.ToArray());
    }

    [Fact]
    public void At_most_120_samples_are_kept_and_the_oldest_go_first()
    {
        MetricSeries series = new();

        for (long value = 1; value <= 130; value++)
        {
            series.Add(value);
        }

        Assert.Equal(MetricSeries.Capacity, series.Samples.Count);
        Assert.Equal(120, MetricSeries.Capacity);
        Assert.Equal(11L, series.Samples[0]);
        Assert.Equal(130L, series.Samples[^1]);
        Assert.Equal(Enumerable.Range(11, 120).Select(value => (long)value).ToArray(), series.Samples.ToArray());
    }

    [Fact]
    public void The_samples_are_a_copy()
    {
        MetricSeries series = new();
        series.Add(1);
        IReadOnlyList<long> before = series.Samples;

        series.Add(2);

        Assert.Equal([1L], before.ToArray());
    }
}
