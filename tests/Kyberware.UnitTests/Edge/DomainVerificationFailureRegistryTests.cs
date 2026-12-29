using Kyberware.Edge.Telemetry;
using Xunit;

namespace Kyberware.UnitTests.Edge;

public sealed class DomainVerificationFailureRegistryTests
{
    /// <summary>While PostgreSQL does not answer, a request for a host that nobody has fails too, and each visitor can name many.</summary>
    [Fact]
    public void TheRegistry_KeepsOnlySomeHosts_AndHasPlaceAgainWhenOneOfThemWorks()
    {
        DomainVerificationFailureRegistry registry = new();

        for (int i = 0; i < 1_500; i++)
        {
            registry.Report($"{i}.example.test", failed: true);
        }

        Assert.Equal(1_000, registry.Count);

        registry.Report("0.example.test", failed: false);
        registry.Report("late.example.test", failed: true);

        Assert.Equal(1_000, registry.Count);
        Assert.True(registry.IsFailing("late.example.test"));
    }
}
