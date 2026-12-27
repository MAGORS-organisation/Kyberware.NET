using Kyberware.Persistence.Fast.Configuration;

namespace Kyberware.Edge.Configuration;

/// <summary>The settings of the edge node that have a new name.</summary>
internal static class RenamedEdgeSettings
{
    /// <summary>One entry for each old name.</summary>
    internal static IReadOnlyList<RenamedSetting> All { get; } =
    [
        new("Kyberware:Edge:Interstitial:AutoRedirectMs", "Kyberware:Edge:Interstitial:AutoRedirectMilliseconds", "1200"),
        new("Kyberware:Edge:BotDetection:VerificationTimeoutMs", "Kyberware:Edge:BotDetection:VerificationTimeoutMilliseconds", "750"),
    ];
}
