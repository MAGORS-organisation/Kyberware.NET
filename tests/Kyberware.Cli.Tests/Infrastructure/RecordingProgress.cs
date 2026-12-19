namespace Kyberware.Cli.Tests.Infrastructure;

/// <summary>
/// A progress that records every report at once, on the thread that reports it (unlike
/// <see cref="Progress{T}"/>, which posts its reports), so a test can compare them in order.
/// </summary>
internal sealed class RecordingProgress : IProgress<long>
{
    private readonly List<long> _values = [];

    private readonly Lock _gate = new();

    /// <summary>The reported values, in order.</summary>
    public IReadOnlyList<long> Values
    {
        get
        {
            lock (_gate)
            {
                return [.. _values];
            }
        }
    }

    public void Report(long value)
    {
        lock (_gate)
        {
            _values.Add(value);
        }
    }
}
