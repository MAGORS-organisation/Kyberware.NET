namespace Kyberware.Domain.Routing;

/// <summary>
/// Canonical platform names shared by the JSON rule format and the routing engine.
/// </summary>
/// <remarks>
/// Like <see cref="ChannelNames"/>, the names are part of the public wire contract: they appear in
/// <c>routing_rules</c> authored by customers. <see cref="RoutingEngine"/> compares a rule against
/// the name produced here, and <see cref="RoutingRuleValidator"/> accepts exactly the names produced
/// here, so a rule cannot name a platform the engine never reports and then silently match nothing.
/// </remarks>
public static class PlatformNames
{
    /// <summary>Maps a classified platform to its canonical lowercase name.</summary>
    /// <param name="platform">The platform produced by the client classifier.</param>
    /// <returns>The canonical name; <c>"unknown"</c> for <see cref="Platform.Unknown"/> and any value that is not a defined member.</returns>
    public static string From(Platform platform) => platform switch
    {
        Platform.Ios => "ios",
        Platform.Android => "android",
        Platform.Desktop => "desktop",
        Platform.Other => "other",
        _ => "unknown",
    };
}
