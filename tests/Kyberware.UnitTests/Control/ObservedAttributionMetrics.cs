using System.Diagnostics.Metrics;

using Kyberware.Control.Features.Attribution;

using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// The attribution instruments for one test, with the outcomes that the code under test counts on them.
/// </summary>
/// <remarks>
/// An operator sees only these names, and an alert depends on them. The factory is the scope of the meter, so a suite
/// that runs in parallel does not mix in here.
/// </remarks>
internal sealed class ObservedAttributionMetrics : IDisposable
{
    private readonly ServiceProvider _services = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly MeterListener _listener = new();
    private readonly List<string> _outcomes = [];

    internal ObservedAttributionMetrics()
    {
        IMeterFactory factory = _services.GetRequiredService<IMeterFactory>();

        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (ReferenceEquals(instrument.Meter.Scope, factory))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
        {
            foreach (KeyValuePair<string, object?> tag in tags)
            {
                if (string.Equals(tag.Key, "outcome", StringComparison.Ordinal))
                {
                    _outcomes.Add(instrument.Name + ":" + tag.Value);
                }
            }
        });
        _listener.Start();

        Instruments = new AttributionMetrics(factory);
    }

    /// <summary>The instruments for the code under test.</summary>
    internal AttributionMetrics Instruments { get; }

    /// <summary>Each counted outcome as <c>instrument:outcome</c>, in order.</summary>
    internal IReadOnlyList<string> Outcomes => _outcomes;

    public void Dispose()
    {
        _listener.Dispose();
        Instruments.Dispose();
        _services.Dispose();
    }
}
