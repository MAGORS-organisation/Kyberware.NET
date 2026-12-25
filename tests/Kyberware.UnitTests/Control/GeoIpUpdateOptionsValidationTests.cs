using System.Globalization;

using Kyberware.Control.Workers;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// A refresh that is switched on with half a configuration must refuse to start. Before, the worker said that
/// it was disabled, and the operator found out weeks later that the database never changed.
/// </summary>
public sealed class GeoIpUpdateOptionsValidationTests
{
    private static readonly string DatabasePath = Path.Combine(Path.GetTempPath(), "geoip.mmdb");

    [Fact]
    public void TheDefaults_AreValid_AndKeepTheRefreshOff()
    {
        WorkerOptions options = Bind([]);

        Assert.False(options.GeoIpUpdate.Enabled);
        Assert.True(options.GeoIpUpdate.RunAtStartup, "the first download does not wait for the first interval");
        Assert.Equal(7 * 24 * 60, options.GeoIpUpdate.IntervalMinutes);
    }

    [Fact]
    public void ACompleteConfiguration_IsValid()
    {
        WorkerOptions options = Bind(Complete());

        Assert.True(options.GeoIpUpdate.Enabled);
    }

    [Theory]
    [InlineData("DownloadUrl", null, "DownloadUrl")]
    [InlineData("DownloadUrl", "", "DownloadUrl")]
    [InlineData("DownloadUrl", "download.maxmind.com", "DownloadUrl")]
    [InlineData("DownloadUrl", "http://download.maxmind.com/a", "DownloadUrl")]
    [InlineData("DownloadUrl", "https://user:key@download.maxmind.com/a", "DownloadUrl")]
    [InlineData("ChecksumUrl", "http://download.maxmind.com/a", "ChecksumUrl")]
    [InlineData("AccountId", "", "AccountId and LicenseKey")]
    [InlineData("LicenseKey", "", "AccountId and LicenseKey")]
    [InlineData("DatabasePath", null, "DatabasePath")]
    [InlineData("DatabasePath", "geoip.mmdb", "DatabasePath")]
    [InlineData("IntervalMinutes", "43201", "IntervalMinutes")]
    [InlineData("TimeoutSeconds", "0", "TimeoutSeconds")]
    [InlineData("MaxDownloadBytes", "1", "MaxDownloadBytes")]
    public void AMistake_IsRefusedAtTheStart(string key, string? value, string named)
    {
        Dictionary<string, string?> settings = Complete();
        settings[key] = value;

        OptionsValidationException failure = Assert.Throws<OptionsValidationException>(() => Bind(settings));

        // README.md tells the operator to look for this key.
        Assert.Contains("Kyberware:Workers:GeoIpUpdate:" + named, failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("licence-secret", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DownloadUrl", "")]
    [InlineData("LicenseKey", "")]
    [InlineData("IntervalMinutes", "100000")]
    [InlineData("TimeoutSeconds", "0")]
    [InlineData("MaxDownloadBytes", "0")]
    public void AMistake_DoesNotMatter_WhileTheRefreshIsOff(string key, string value)
    {
        // The second case is a replica that serves only the API: the same settings, but no worker.
        foreach ((bool refresh, bool workers) in ((bool, bool)[])[(false, true), (true, false)])
        {
            Dictionary<string, string?> settings = Complete();
            settings["Enabled"] = refresh ? "true" : "false";
            settings[key] = value;

            Assert.Equal(refresh, Bind(settings, workers).GeoIpUpdate.Enabled);
        }
    }

    [Fact]
    public void AMirrorInTheOwnNetwork_MayUseHttp_WhenTheOperatorSaysSo()
    {
        Dictionary<string, string?> settings = Complete();
        settings["DownloadUrl"] = "http://mirror/geoip.mmdb.gz";
        settings["ChecksumUrl"] = "";
        settings["AccountId"] = "";
        settings["LicenseKey"] = "";
        settings["AllowPrivateSource"] = "true";

        Assert.True(Bind(settings).GeoIpUpdate.AllowPrivateSource);
    }

    [Theory]
    [InlineData(7 * 24 * 60, 6 * 60)]
    [InlineData(500, 250)]
    [InlineData(60, 60)]
    [InlineData(0, 1)]
    public async Task ADownloadThatFailed_IsTriedAgainOnTheSameDay(int intervalMinutes, int minutesBetweenPasses)
    {
        // The worker itself says it, and not only its options. It has no database here, so no pass can start.
        Dictionary<string, string?> settings = Complete();
        settings["IntervalMinutes"] = intervalMinutes.ToString(CultureInfo.InvariantCulture);
        using StartOfAWorker started = new();
        await using ServiceProvider provider = Build(settings, workers: true, started);
        using GeoIpUpdateWorker worker = ActivatorUtilities.CreateInstance<GeoIpUpdateWorker>(provider);

        await worker.StartAsync(TestContext.Current.CancellationToken);
        TimeSpan interval = await started.Interval.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await worker.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.FromMinutes(minutesBetweenPasses), interval);
    }

    private static Dictionary<string, string?> Complete() => new(StringComparer.Ordinal)
    {
        ["Enabled"] = "true",
        ["DownloadUrl"] = "https://download.maxmind.com/geoip/databases/GeoLite2-Country/download?suffix=tar.gz",
        ["ChecksumUrl"] = "https://download.maxmind.com/geoip/databases/GeoLite2-Country/download?suffix=tar.gz.sha256",
        ["AccountId"] = "123456",
        ["LicenseKey"] = "licence-secret",
        ["DatabasePath"] = DatabasePath,
    };

    private static WorkerOptions Bind(Dictionary<string, string?> settings, bool workers = true)
    {
        using ServiceProvider provider = Build(settings, workers);
        return provider.GetRequiredService<IOptions<WorkerOptions>>().Value;
    }

    private static ServiceProvider Build(Dictionary<string, string?> settings, bool workers, ILoggerProvider? logs = null)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(static s => "Kyberware:Workers:GeoIpUpdate:" + s.Key, static s => s.Value))
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = "Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none",
                ["Kyberware:Workers:Enabled"] = workers ? "true" : "false",
            })
            .Build();

        ServiceCollection services = new();
        services.AddLogging(logging =>
        {
            if (logs is not null)
            {
                logging.AddProvider(logs);
            }
        });
        services.AddKyberwareWorkers(configuration);

        return services.BuildServiceProvider();
    }

    /// <summary>Waits for the line that a worker writes at its start, and keeps the interval in it.</summary>
    private sealed class StartOfAWorker : ILoggerProvider, ILogger
    {
        private readonly TaskCompletionSource<TimeSpan> _interval = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task<TimeSpan> Interval => _interval.Task;

        public ILogger CreateLogger(string categoryName) => this;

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
            if (eventId.Id == 5611 && state is IEnumerable<KeyValuePair<string, object?>> values)
            {
                _ = _interval.TrySetResult((TimeSpan)values.First(static value => value.Key == "Interval").Value!);
            }
        }

        public void Dispose()
        {
        }
    }
}
