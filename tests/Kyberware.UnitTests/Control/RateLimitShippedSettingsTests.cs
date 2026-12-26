using System.Globalization;
using System.Text.Json;

using Kyberware.Control.Features.Attribution;

using Microsoft.Extensions.Configuration;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// The limits for each caller network have one default, whichever way the control plane is installed. The operator of a
/// relay server changes the three together, so each deployment file has the three.
/// </summary>
public sealed class RateLimitShippedSettingsTests
{
    [Theory]
    [InlineData("ResolvePerNetworkPerMinute", "KYBERWARE_RESOLVE_PER_NETWORK_PER_MINUTE")]
    [InlineData("LinkResolvePerNetworkPerMinute", "KYBERWARE_LINK_RESOLVE_PER_NETWORK_PER_MINUTE")]
    [InlineData("EventsPerNetworkPerMinute", "KYBERWARE_EVENTS_PER_NETWORK_PER_MINUTE")]
    public void EachDeploymentFile_HasTheCodedDefault(string setting, string variable)
    {
        string coded = Convert.ToString(
            typeof(AttributionRateLimitOptions).GetProperty(setting)!.GetValue(new AttributionRateLimitOptions()),
            CultureInfo.InvariantCulture)!;
        string control = ShippedSettingsTests.PathOf("Kyberware.Control");
        string helm = char.ToLowerInvariant(setting[0]) + setting[1..];

        Assert.Equal(coded, new ConfigurationBuilder().AddJsonFile(control).Build()["Kyberware:RateLimits:" + setting]);
        Assert.Contains($"\n{variable}={coded}\n", Deploy(".env.example"), StringComparison.Ordinal);
        Assert.Contains($"\n      Kyberware__RateLimits__{setting}: ${{{variable}:-{coded}}}\n", Deploy("docker-compose.yml"), StringComparison.Ordinal);
        Assert.Contains($"\n      {helm}: {coded}\n", Deploy("helm", "kyberware", "values.yaml"), StringComparison.Ordinal);
        Assert.Contains(
            $"\"Kyberware:RateLimits:{setting}\" \"value\" .Values.control.config.rateLimits.{helm})",
            Deploy("helm", "kyberware", "templates", "configmap.yaml"),
            StringComparison.Ordinal);

        using JsonDocument schema = JsonDocument.Parse(Deploy("helm", "kyberware", "values.schema.json"));
        _ = schema.RootElement.GetProperty("properties").GetProperty("control").GetProperty("properties").GetProperty("config")
            .GetProperty("properties").GetProperty("rateLimits").GetProperty("properties").GetProperty(helm);

        string Deploy(params string[] path) => File
            .ReadAllText(Path.Combine([Path.GetDirectoryName(control)!, "..", "..", "deploy", .. path]))
            .ReplaceLineEndings("\n");
    }
}
