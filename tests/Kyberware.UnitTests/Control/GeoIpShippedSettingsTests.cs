using System.Reflection;

using Kyberware.Control.Workers;
using Kyberware.Edge.Clients;
using Kyberware.Edge.Configuration;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// README.md tells the operator how often the GeoIP database is refreshed and how long the edge node takes to
/// notice it. A service has these numbers from its <c>appsettings.json</c> file, and a host without this file has
/// the coded ones, so both must be the documented ones.
/// </summary>
public sealed class GeoIpShippedSettingsTests
{
    [Fact]
    public void TheControlPlane_HasTheDocumentedDefaults()
    {
        GeoIpUpdateWorkerOptions shipped = new();
        Settings("Kyberware.Control", "appsettings.json").GetSection("Kyberware:Workers:GeoIpUpdate").Bind(shipped);

        AssertSame(new GeoIpUpdateWorkerOptions(), shipped);
        Assert.False(shipped.Enabled);
        Assert.True(shipped.RunAtStartup);
        Assert.Equal(7 * 24 * 60, shipped.IntervalMinutes);
        Assert.Equal(600, shipped.TimeoutSeconds);
    }

    [Fact]
    public void TheEdgeNode_HasTheDocumentedDefaults()
    {
        GeoIpOptions shipped = new();
        Settings("Kyberware.Edge", "appsettings.json").GetSection("Kyberware:Edge:GeoIp").Bind(shipped);

        AssertSame(new GeoIpOptions(), shipped);
        Assert.True(shipped.AutoUpdate);
        Assert.Equal(5, shipped.RefreshMinutes);
    }

    [Fact]
    public void TheLocalStack_AlsoWatchesTheConfiguredFile()
    {
        // docker-compose.dev.yml starts the edge node in the Development environment, with KYBERWARE_GEOIP_PATH.
        IConfiguration configuration = new ConfigurationBuilder()
            .AddConfiguration(Settings("Kyberware.Edge", "appsettings.json", "appsettings.Development.json"))
            .AddInMemoryCollection([new("Kyberware:Edge:GeoIp:Path", "/geoip/geoip.mmdb")])
            .Build();
        ServiceCollection services = new();

        services.AddKyberwareEdgeCore(configuration);

        Assert.Contains(services, static service => service.ImplementationType == typeof(GeoIpDatabaseRefresher));
    }

    /// <summary>Compares each public setting. An empty text means the same as no value.</summary>
    private static void AssertSame<TOptions>(TOptions coded, TOptions shipped)
    {
        foreach (PropertyInfo setting in typeof(TOptions).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            object? codedValue = setting.GetValue(coded);
            object? shippedValue = setting.GetValue(shipped);

            Assert.True(
                Equals(codedValue, shippedValue) || (codedValue is null && shippedValue is ""),
                $"{typeof(TOptions).Name}.{setting.Name} defaults to {codedValue}, but appsettings.json sets {shippedValue}.");
        }
    }

    private static IConfiguration Settings(string project, params string[] files)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Kyberware.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);

        ConfigurationBuilder builder = new();

        foreach (string file in files)
        {
            builder.AddJsonFile(Path.Combine(directory.FullName, "src", project, file), optional: false, reloadOnChange: false);
        }

        return builder.Build();
    }
}
