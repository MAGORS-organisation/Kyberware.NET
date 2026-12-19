using System.Net;

using Kyberware.Domain.Analytics;
using Kyberware.Domain.Clients;
using Kyberware.Domain.Ports;
using Kyberware.Edge.Configuration;
using Kyberware.Edge.Health;

using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

using Xunit;

namespace Kyberware.UnitTests.Edge;

/// <summary>
/// The edge's readiness report has to tell an operator about a real loss of quality and stay quiet
/// about a deliberate choice: a geographic database that was configured and failed to load is
/// degraded, a deployment that configured none is healthy.
/// </summary>
/// <remarks>
/// The shipped configuration is the MaxMind provider with an empty path, which the documentation
/// describes as the supported "no geography" setup. Before this was decided by the path, every fresh
/// install reported <c>Degraded</c> from its first request on, which teaches an operator to ignore
/// the one signal that would later tell them their geo rules stopped working.
/// </remarks>
public sealed class ResolvePipelineHealthCheckTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task NoDatabaseNamed_IsHealthy_EvenThoughTheProviderIsMaxMind(string? path)
    {
        HealthCheckResult result = await CheckAsync("MaxMindMmap", path, geoAvailable: false, dropped: 0);

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Equal(false, result.Data["geoip_configured"]);
    }

    [Fact]
    public async Task ADatabaseNamedButNotLoaded_IsDegraded()
    {
        HealthCheckResult result = await CheckAsync("MaxMindMmap", "/geoip/GeoLite2-Country.mmdb", geoAvailable: false, dropped: 0);

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Equal(true, result.Data["geoip_configured"]);
        Assert.Contains("geographic database is unavailable", result.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADatabaseNamedAndLoaded_IsHealthy()
    {
        HealthCheckResult result = await CheckAsync("MaxMindMmap", "/geoip/GeoLite2-Country.mmdb", geoAvailable: true, dropped: 0);

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    [Fact]
    public async Task TheProviderSwitchedOff_IsHealthy_WhateverThePathSays()
    {
        HealthCheckResult result = await CheckAsync("None", "/geoip/GeoLite2-Country.mmdb", geoAvailable: false, dropped: 0);

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    [Fact]
    public async Task DroppedClickEvents_AreDegraded_WithOrWithoutADatabase()
    {
        HealthCheckResult result = await CheckAsync("MaxMindMmap", path: null, geoAvailable: false, dropped: 3);

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Contains("Click events are being dropped", result.Description, StringComparison.Ordinal);
    }

    private static async Task<HealthCheckResult> CheckAsync(string provider, string? path, bool geoAvailable, long dropped)
    {
        var check = new ResolvePipelineHealthCheck(
            new FixedGeoIp(geoAvailable),
            new CountingSink(dropped),
            Options.Create(new GeoIpOptions { Provider = provider, Path = path }));

        return await check.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);
    }

    private sealed class FixedGeoIp(bool available) : IGeoIpResolver
    {
        public bool IsAvailable => available;

        public GeoLocation? Resolve(IPAddress? address) => null;
    }

    private sealed class CountingSink(long dropped) : IClickEventSink
    {
        public long DroppedCount => dropped;

        public bool TryWrite(ClickEvent clickEvent) => true;
    }
}
