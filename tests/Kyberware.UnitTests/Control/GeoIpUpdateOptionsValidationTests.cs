using Kyberware.Control.Workers;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
    [InlineData("TimeoutSeconds", "0", "TimeoutSeconds")]
    [InlineData("MaxDownloadBytes", "1", "MaxDownloadBytes")]
    public void AMistake_IsRefusedAtTheStart(string key, string? value, string named)
    {
        Dictionary<string, string?> settings = Complete();
        settings[key] = value;

        OptionsValidationException failure = Assert.Throws<OptionsValidationException>(() => Bind(settings));

        Assert.Contains(named, failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("licence-secret", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AMistake_DoesNotMatter_WhileTheRefreshIsOff()
    {
        Dictionary<string, string?> settings = Complete();
        settings["Enabled"] = "false";
        settings["DownloadUrl"] = "";

        Assert.False(Bind(settings).GeoIpUpdate.Enabled);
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
    [InlineData(60, 60)]
    [InlineData(0, 1)]
    public void ADownloadThatFailed_IsTriedAgainOnTheSameDay(int intervalMinutes, int minutesBetweenPasses) =>
        Assert.Equal(
            TimeSpan.FromMinutes(minutesBetweenPasses),
            GeoIpUpdateWorker.PassInterval(new GeoIpUpdateWorkerOptions { IntervalMinutes = intervalMinutes }));

    private static Dictionary<string, string?> Complete() => new(StringComparer.Ordinal)
    {
        ["Enabled"] = "true",
        ["DownloadUrl"] = "https://download.maxmind.com/geoip/databases/GeoLite2-Country/download?suffix=tar.gz",
        ["ChecksumUrl"] = "https://download.maxmind.com/geoip/databases/GeoLite2-Country/download?suffix=tar.gz.sha256",
        ["AccountId"] = "123456",
        ["LicenseKey"] = "licence-secret",
        ["DatabasePath"] = DatabasePath,
    };

    private static WorkerOptions Bind(Dictionary<string, string?> settings)
    {
        IConfiguration configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.ToDictionary(static s => "Kyberware:Workers:GeoIpUpdate:" + s.Key, static s => s.Value))
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = "Host=127.0.0.1;Port=1;Database=none;Username=none;Password=none",
            })
            .Build();

        ServiceCollection services = new();
        services.AddKyberwareWorkers(configuration);

        using ServiceProvider provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IOptions<WorkerOptions>>().Value;
    }
}
