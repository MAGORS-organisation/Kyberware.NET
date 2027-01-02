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
[Collection(EdgeGeoIpMetrics.Name)]
public sealed class MaxMindGeoIpResolverTests : IDisposable
{
    private static readonly DateTimeOffset Built = new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);
    private static readonly IPAddress Client = IPAddress.Parse("203.0.113.9");
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(5);

    private readonly string _directory = Directory.CreateTempSubdirectory("kyberware-geoip-").FullName;
    private readonly EdgeMetrics _metrics = new(meterFactory: null, new DomainVerificationFailureRegistry());
    private readonly MovingClock _clock = new();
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

        _clock.Advance(RefreshInterval);
        Assert.False(resolver.Reload(), "the same file is not loaded twice");
        Assert.Equal("CZ", resolver.Resolve(Client)?.Country);
    }

    [Fact]
    public void AReplacedDatabase_IsReleasedByTheNextLook_ButNotDuringALookup()
    {
        Install(Country("SK"));
        using MaxMindGeoIpResolver resolver = Create();

        Install(Country("CZ"), later: 1);
        Assert.True(resolver.Reload());
        Assert.True(resolver.HoldsReplacedDatabase);

        // The load took longer than the interval, so the next look comes at once. A lookup that started before
        // the swap can still use the old data, and to release them now would end the process.
        Install(Country("AT"), later: 2);
        Assert.False(resolver.Reload());
        Assert.True(resolver.HoldsReplacedDatabase);
        Assert.Equal("CZ", resolver.Resolve(Client)?.Country);

        _clock.Advance(RefreshInterval);
        Assert.True(resolver.Reload(), "the look after it does the work");
        Assert.Equal("AT", resolver.Resolve(Client)?.Country);

        _clock.Advance(RefreshInterval);
        Assert.False(resolver.Reload());
        Assert.False(resolver.HoldsReplacedDatabase, "the memory of the old data is free after one interval");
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

    [Fact]
    public void AFileThatTheReaderRefused_IsNotOpenedAgain_UntilItChanges()
    {
        Install(WithDamagedMetadata(Country("SK")));
        using MaxMindGeoIpResolver resolver = Create();
        Assert.Single(_log.Events, 1012);

        // Nobody else can open the file now, so a second try would fail for another reason and log it.
        using (new FileStream(DatabasePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(resolver.Reload());
        }

        Assert.Single(_log.Events, 1012);
        Assert.False(resolver.IsAvailable);

        Install(Country("SK"), later: 1);
        Assert.True(resolver.Reload());
        Assert.Equal("SK", resolver.Resolve(Client)?.Country);
    }

    [Fact]
    public void AFileThatDoesNotFitIntoTheMemory_KeepsTheLoadedDatabase_AndIsNotReadAgain()
    {
        Install(Country("SK"));
        long size = new FileInfo(DatabasePath).Length;
        using MaxMindGeoIpResolver resolver = Create(memoryLimit: MaxMindGeoIpResolver.ReservedBytes + (3 * size));

        Install(Padded(Country("CZ"), (2 * size) + 1), later: 1);

        // Nobody can open the file now, so a try to read it would fail for another reason.
        using (new FileStream(DatabasePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.False(resolver.Reload());
            Assert.False(resolver.Reload());
        }

        Assert.Equal("SK", resolver.Resolve(Client)?.Country);
        Assert.Single(_log.Events, 1012);
        Assert.Contains("KYBERWARE_EDGE_MEMORY", _log.Exceptions[^1]?.Message, StringComparison.Ordinal);

        Install(Padded(Country("CZ"), 2 * size), later: 2);

        Assert.True(resolver.Reload(), "the largest file that fits beside the loaded one");
        Assert.Equal("CZ", resolver.Resolve(Client)?.Country);
    }

    [Fact]
    public void AtTheStart_AFileThatDoesNotFitIntoTheMemory_IsNoDatabase()
    {
        Install(Country("SK"));
        using MaxMindGeoIpResolver resolver = Create(
            memoryLimit: MaxMindGeoIpResolver.ReservedBytes + new FileInfo(DatabasePath).Length - 1);

        Assert.False(resolver.IsAvailable);
        Assert.Null(resolver.Resolve(Client));
        Assert.Single(_log.Events, 1012);
    }

    /// <summary>The system gives a link the length of its own path, and the time of its own creation.</summary>
    [Fact]
    public void ALink_HasTheSizeAndTheTimeOfItsFile()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows permits a link only to some users.");

        string file = Path.Combine(_directory, "GeoLite2-Country.mmdb");
        File.WriteAllBytes(file, Country("SK"));
        _ = File.CreateSymbolicLink(DatabasePath, file);
        long size = new FileInfo(file).Length;

        using MaxMindGeoIpResolver small = Create(memoryLimit: MaxMindGeoIpResolver.ReservedBytes + size - 1);
        Assert.False(small.IsAvailable);

        using MaxMindGeoIpResolver resolver = Create(memoryLimit: MaxMindGeoIpResolver.ReservedBytes + (2 * size));
        Assert.Equal("SK", resolver.Resolve(Client)?.Country);

        File.WriteAllBytes(file, Country("CZ"));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
        Assert.True(resolver.Reload());
        Assert.Equal("CZ", resolver.Resolve(Client)?.Country);
    }

    /// <summary>The library never releases the copy of a file that it refuses, so each one leaves less room.</summary>
    [Fact]
    public void TheCopiesOfRefusedFiles_CountAsUsedMemory()
    {
        byte[] damaged = WithDamagedMetadata(Country("SK"));
        Install(damaged);
        using MaxMindGeoIpResolver resolver = Create(memoryLimit: MaxMindGeoIpResolver.ReservedBytes + (2 * damaged.Length));

        Install(damaged, later: 1);
        Assert.False(resolver.Reload());
        Assert.DoesNotContain("KYBERWARE_EDGE_MEMORY", _log.Exceptions[^1]?.Message, StringComparison.Ordinal);

        Install(damaged, later: 2);
        Assert.False(resolver.Reload());
        Assert.Contains("KYBERWARE_EDGE_MEMORY", _log.Exceptions[^1]?.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The runtime knows 75% of the limit of a container. The manual asks for 384 MiB, and for two times the size of a large
    /// City edition more. Each such file must be there after the start and after each refresh.
    /// </summary>
    [Theory]
    [InlineData(384, 8)]
    [InlineData(384, 80)]
    [InlineData(384 + (2 * 80), 80)]
    [InlineData(384 + (2 * 130), 130)]
    [InlineData(384 + (2 * 320), 320)]
    public void TheMemoryOfTheManual_IsEnoughForTheFileAndForItsRefresh(int containerMiB, int fileMiB)
    {
        long known = ((long)containerMiB << 20) * 3 / 4;

        Assert.True(known - MaxMindGeoIpResolver.ReservedBytes >= 2 * ((long)fileMiB << 20));
    }

    [Fact]
    public void AFileThatIsStillLocked_IsTriedAgain()
    {
        // The file is good. Only its owner has not released it yet, and this does not change its size or its time.
        Install(Country("SK"));
        FileStream owner = new(DatabasePath, FileMode.Open, FileAccess.Read, FileShare.None);
        using MaxMindGeoIpResolver resolver = Create();
        Assert.False(resolver.IsAvailable);

        owner.Dispose();

        Assert.True(resolver.Reload());
        Assert.Equal("SK", resolver.Resolve(Client)?.Country);
    }

    [Theory]
    [InlineData("half a database", 0)]
    [InlineData("a database with damaged metadata", 1)]
    public void AFileThatCannotBeUsed_DoesNotUseUpTheMemory(string file, int permittedCopies)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The test reads the mappings of the process from /proc.");

        // The library never releases the copy of a file that it refuses. The size tells the copies of this file from
        // those of the other tests, which have one page.
        byte[] content = new byte[(file == "half a database" ? 40 : 41) * Environment.SystemPageSize];
        byte[] database = WithDamagedMetadata(Country("SK"));

        if (permittedCopies > 0)
        {
            database.CopyTo(content, content.Length - database.Length);
        }

        Install(content);
        using MaxMindGeoIpResolver resolver = Create();

        for (int look = 0; look < 10; look++)
        {
            Assert.False(resolver.Reload());
        }

        Assert.InRange(CopiesInMemory(content.Length), 0, permittedCopies);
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

    /// <summary>The same database with zeros between its data and its metadata.</summary>
    private static byte[] Padded(byte[] database, long length)
    {
        int marker = database.AsSpan().LastIndexOf("MaxMind.com"u8) - 3;
        byte[] padded = new byte[length];
        database.AsSpan(0, marker).CopyTo(padded);
        database.AsSpan(marker).CopyTo(padded.AsSpan((int)length - (database.Length - marker)));

        return padded;
    }

    /// <summary>A file that looks like a database at its end, but whose metadata is not readable.</summary>
    private static byte[] WithDamagedMetadata(byte[] database)
    {
        byte[] damaged = [.. database];
        int marker = damaged.AsSpan().LastIndexOf("MaxMind.com"u8);

        // The first byte says that a map follows. Now it says that a text does.
        damaged[marker + "MaxMind.com".Length] = 0x41;

        return damaged;
    }

    /// <summary>How many private copies of a file of this size the process holds.</summary>
    private static int CopiesInMemory(long size) =>
        File.ReadLines("/proc/self/maps").Count(line =>
        {
            string[] range = line.Split(' ', 2)[0].Split('-');

            return line.Contains("dotnet_", StringComparison.Ordinal)
                && Convert.ToInt64(range[1], 16) - Convert.ToInt64(range[0], 16) == size;
        });

    /// <summary>Replaces the file in one step, as the control plane does.</summary>
    private void Install(byte[] content, int later = 0)
    {
        string temporary = DatabasePath + ".new";
        File.WriteAllBytes(temporary, content);
        File.SetLastWriteTimeUtc(temporary, Built.UtcDateTime.AddMinutes(later));
        File.Move(temporary, DatabasePath, overwrite: true);
    }

    private MaxMindGeoIpResolver Create(EdgeMetrics? metrics = null, long memoryLimit = long.MaxValue) =>
        new(Options.Create(new GeoIpOptions { Path = DatabasePath }), metrics ?? _metrics, _clock, _log, () => memoryLimit);

    /// <summary>A clock that stands still until the test moves it.</summary>
    private sealed class MovingClock : TimeProvider
    {
        private long _elapsed;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _elapsed;

        internal void Advance(TimeSpan time) => _elapsed += time.Ticks;
    }

    private sealed class RecordingLogger : ILogger<MaxMindGeoIpResolver>
    {
        internal List<int> Events { get; } = [];

        internal List<Exception?> Exceptions { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Events.Add(eventId.Id);
            Exceptions.Add(exception);
        }
    }
}
