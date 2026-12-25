using Xunit;

namespace Kyberware.UnitTests.Edge;

/// <summary>
/// The tests that load a GeoIP database into the instruments of the edge node. They do not run at the same time: a
/// metrics collector reads every meter of the process with the same name, so it would also see the database of the
/// other test.
/// </summary>
[CollectionDefinition(Name)]
public sealed class EdgeGeoIpMetrics
{
    internal const string Name = "Edge GeoIP metrics";
}
