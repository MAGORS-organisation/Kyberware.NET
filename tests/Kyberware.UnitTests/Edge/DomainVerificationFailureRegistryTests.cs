using Kyberware.Edge.Telemetry;
using Xunit;

namespace Kyberware.UnitTests.Edge;

public sealed class DomainVerificationFailureRegistryTests
{
    /// <summary>A domain has two association files, and each of them can fail on its own.</summary>
    [Fact]
    public void ADomain_CountsOnce_UntilBothOfItsFilesWork()
    {
        const string Ios = "apple-app-site-association";
        const string Android = "assetlinks.json";
        DomainVerificationFailureRegistry registry = new();

        registry.Report("go.example.com", Android, failed: true);
        registry.Report("go.example.com", Android, failed: true);
        registry.Report("go.example.com", Ios, failed: true);
        Assert.Equal(1, registry.Count);

        registry.Report("go.example.com", Ios, failed: false);
        registry.Report("app.example.com", Android, failed: false);
        Assert.Equal(1, registry.Count);

        registry.Report("go.example.com", Android, failed: false);
        Assert.Equal(0, registry.Count);
    }
}
