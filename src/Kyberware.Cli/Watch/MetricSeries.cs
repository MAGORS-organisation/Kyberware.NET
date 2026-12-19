namespace Kyberware.Cli.Watch;

/// <summary>The samples of one number of the panel, one per stream event: at most <see cref="Capacity"/>, oldest first.</summary>
internal sealed class MetricSeries
{
    /// <summary>The most samples kept: more than the widest sparkline draws.</summary>
    public const int Capacity = 120;

    /// <summary>The samples, oldest first.</summary>
    private readonly Queue<long> _values = new(Capacity);

    /// <summary>A copy of the samples, oldest first, newest last.</summary>
    public IReadOnlyList<long> Samples => [.. _values];

    /// <summary>Adds the newest sample; the oldest goes when there are <see cref="Capacity"/> already.</summary>
    /// <param name="value">The number.</param>
    public void Add(long value)
    {
        if (_values.Count == Capacity)
        {
            _ = _values.Dequeue();
        }

        _values.Enqueue(value);
    }
}
