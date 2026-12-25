using System.Net;
using System.Text;

using Kyberware.Domain.Clients;
using Kyberware.Domain.Ports;
using Kyberware.Edge.Clients;
using Kyberware.Edge.Configuration;
using Kyberware.Edge.Telemetry;
using Kyberware.Persistence.Fast.Telemetry;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Xunit;

namespace Kyberware.UnitTests.Edge;

/// <summary>
/// The database file changes while the edge node runs: the control plane replaces it, or an operator
/// copies a new one over it. The node must take the new data without a restart, and whatever happens to
/// the file must never cost it the data it has, or the process.
/// </summary>
public sealed class MaxMindGeoIpResolverTests : IDisposable
{
    private static readonly DateTimeOffset Built = new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);
    private static readonly IPAddress Client = IPAddress.Parse("203.0.113.9");

    private readonly string _directory = Directory.CreateTempSubdirectory("kyberware-geoip-").FullName;
    private readonly EdgeMetrics _metrics = new(meterFactory: null, new DomainVerificationFailureRegistry());
    private readonly RecordingLogger _log = new();

    private string DatabasePath => Path.Combine(_directory, "geoip.mmdb");

    public void Dispose()
    {
        _metrics.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void ACountryEdition_AnswersForBothAddressFamilies()
    {
        Install(TestGeoIpDatabase.Build(
            "GeoLite2-Country", Built, ("203.0.113.0/24", "SK", null), ("2001:db8::/32", "CZ", null)));

        using MaxMindGeoIpResolver resolver = Create();

        Assert.Equal("SK", resolver.Resolve(Client)?.Country);
        Assert.Equal("CZ", resolver.Resolve(IPAddress.Parse("2001:db8::1"))?.Country);
        Assert.Null(resolver.Resolve(IPAddress.Parse("198.51.100.1")));
    }

    [Fact]
    public void ACityEdition_AlsoAnswersWithTheRegion()
    {
        Install(TestGeoIpDatabase.Build("GeoLite2-City", Built, ("203.0.113.0/24", "SK", "BL")));

        using MaxMindGeoIpResolver resolver = Create();

        GeoLocation? location = resolver.Resolve(Client);

        Assert.Equal("SK", location?.Country);
        Assert.Equal("BL", location?.Region);
    }

    [Fact]
    public void AReplacedFile_IsLoadedWithoutARestart()
    {
        Install(Country("SK"));
        using MaxMindGeoIpResolver resolver = Create();
        Assert.False(resolver.Reload(), "nothing changed yet");

        Install(Country("CZ"), later: 1);

        Assert.Equal("SK", resolver.Resolve(Client)?.Country);
        Assert.True(resolver.Reload());
        Assert.Equal("CZ", resolver.Resolve(Client)?.Country);
        Assert.False(resolver.Reload(), "the same file is not loaded twice");
        Assert.Equal("CZ", resolver.Resolve(Client)?.Country);
    }

    [Fact]
    public void AFileThatIsOverwrittenInPlace_DoesNotStopTheNode()
    {
        // `cp new.mmdb geoip.mmdb` empties the file first. With a mapped file, a lookup at this moment ends
        // the process on Linux ("Fatal error. System.AccessViolationException"): no test fails, the run dies.
        Install(Country("SK"));
        using MaxMindGeoIpResolver resolver = Create();

        using (new FileStream(DatabasePath, FileMode.Truncate, FileAccess.Write, FileShare.ReadWrite))
        {
            Assert.Equal("SK", resolver.Resolve(Client)?.Country);
        }

        Assert.False(resolver.Reload(), "an empty file is not a database");
        Assert.Equal("SK", resolver.Resolve(Client)?.Country);

        File.WriteAllBytes(DatabasePath, Country("CZ"));

        Assert.True(resolver.Reload());
        Assert.Equal("CZ", resolver.Resolve(Client)?.Country);
    }

    [Theory]
    [InlineData("an HTML page")]
    [InlineData("half a database")]
    [InlineData("an edition without countries")]
    public void AFileThatCannotBeUsed_KeepsTheLoadedDatabase(string replacement)
    {
        Install(Country("SK"));
        using MaxMindGeoIpResolver resolver = Create();

        byte[] database = Country("CZ");
        Install(
            replacement switch
            {
                "an HTML page" => Encoding.UTF8.GetBytes("<html><body>Rate limited</body></html>"),
                "half a database" => database[..(database.Length / 2)],
                _ => TestGeoIpDatabase.Build("GeoLite2-ASN", Built, ("203.0.113.0/24", "CZ", null)),
            },
            later: 1);

        Assert.False(resolver.Reload());
        Assert.False(resolver.Reload());

        Assert.True(resolver.IsAvailable);
        Assert.Equal("SK", resolver.Resolve(Client)?.Country);
        Assert.Single(_log.Events, 1012);
    }

    [Theory]
    [InlineData("GeoLite2-ASN")]
    [InlineData("GeoIP2-Enterprise")]
    public void AnEditionThatTheNodeCannotAsk_IsNotAvailable(string type)
    {
        // Before, it counted as available, and each lookup threw and caught an exception.
        Install(TestGeoIpDatabase.Build(type, Built, ("203.0.113.0/24", "SK", null)));

        using MaxMindGeoIpResolver resolver = Create();

        Assert.False(resolver.IsAvailable);
        Assert.Null(resolver.Resolve(Client));
    }

    [Fact]
    public void AFileThatIsNotThereYet_IsReportedOnce_AndLoadedWhenItArrives()
    {
        using MaxMindGeoIpResolver resolver = Create();

        Assert.False(resolver.Reload());
        Assert.False(resolver.Reload());
        Assert.False(resolver.IsAvailable);
        Assert.Single(_log.Events, 1011);

        Install(Country("SK"));

        Assert.True(resolver.Reload());
        Assert.Equal("SK", resolver.Resolve(Client)?.Country);
    }

    [Fact]
    public void AFileThatGoesAwayAgain_IsReportedAgain_AndCostsNoData()
    {
        // A file server that is not there for a while, two times.
        Install(Country("SK"));
        using MaxMindGeoIpResolver resolver = Create();

        for (int outage = 1; outage <= 2; outage++)
        {
            File.Move(DatabasePath, DatabasePath + ".away");
            Assert.False(resolver.Reload());
            Assert.False(resolver.Reload());

            Assert.Equal(outage, _log.Events.Count(static id => id == 1011));
            Assert.True(resolver.IsAvailable);
            Assert.Equal("SK", resolver.Resolve(Client)?.Country);

            File.Move(DatabasePath + ".away", DatabasePath);
            Assert.False(resolver.Reload(), "it is the file that is loaded already");
        }
    }

    [Fact]
    public void TheMetrics_SayWhetherADatabaseIsLoadedAndHowOldItIs()
    {
        using PrometheusMetricsCollector collector = new([EdgeMetrics.MeterName]);
        using EdgeMetrics metrics = new(meterFactory: null, new DomainVerificationFailureRegistry());
        using MaxMindGeoIpResolver resolver = Create(metrics);

        string before = collector.Scrape();
        Install(Country("SK"));
        _ = resolver.Reload();
        string after = collector.Scrape();

        Assert.Contains("kyberware_geoip_available 0\n", before, StringComparison.Ordinal);
        Assert.DoesNotContain("kyberware_geoip_build_timestamp_seconds ", before, StringComparison.Ordinal);
        Assert.Contains("kyberware_geoip_available 1\n", after, StringComparison.Ordinal);
        Assert.Contains(
            FormattableString.Invariant($"kyberware_geoip_build_timestamp_seconds {Built.ToUnixTimeSeconds()}\n"),
            after,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("/geoip/geoip.mmdb", true)]
    public void TheNodeWatchesAFile_OnlyWhenOneIsNamed(string? path, bool watched)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Kyberware:Edge:GeoIp:Path"] = path })
            .Build();
        ServiceCollection services = new();

        services.AddKyberwareEdgeCore(configuration);

        Assert.Equal(watched, services.Any(static s => s.ImplementationType == typeof(GeoIpDatabaseRefresher)));
        Assert.Equal(
            !watched,
            services.Any(static s => s.ServiceType == typeof(IGeoIpResolver) && s.ImplementationInstance is NullGeoIpResolver));
    }

    private static byte[] Country(string code) =>
        TestGeoIpDatabase.Build("GeoLite2-Country", Built, ("203.0.113.0/24", code, null));

    /// <summary>Replaces the file in one step, as the control plane does.</summary>
    private void Install(byte[] content, int later = 0)
    {
        string temporary = DatabasePath + ".new";
        File.WriteAllBytes(temporary, content);
        File.SetLastWriteTimeUtc(temporary, Built.UtcDateTime.AddMinutes(later));
        File.Move(temporary, DatabasePath, overwrite: true);
    }

    private MaxMindGeoIpResolver Create(EdgeMetrics? metrics = null) =>
        new(Options.Create(new GeoIpOptions { Path = DatabasePath }), metrics ?? _metrics, _log);

    private sealed class RecordingLogger : ILogger<MaxMindGeoIpResolver>
    {
        internal List<int> Events { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) => Events.Add(eventId.Id);
    }
}
