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

    /// <summary>Every canonical name.</summary>
    public static IReadOnlyList<string> All { get; } = [.. Enum.GetValues<Platform>().Select(From).Distinct()];

    /// <summary>Maps a canonical name back to a platform.</summary>
    /// <param name="name">A name. The case and the white space around it do not matter.</param>
    /// <param name="platform">The platform, when there is one with this name.</param>
    /// <returns><see langword="true"/> for a name of <see cref="All"/>.</returns>
    public static bool TryParse(string? name, out Platform platform)
    {
        foreach (Platform candidate in Enum.GetValues<Platform>())
        {
            if (string.Equals(name?.Trim(), From(candidate), StringComparison.OrdinalIgnoreCase))
            {
                platform = candidate;
                return true;
            }
        }

        platform = Platform.Unknown;
        return false;
    }
}
