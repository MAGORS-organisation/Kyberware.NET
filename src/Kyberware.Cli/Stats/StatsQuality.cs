using Kyberware.Cli.Output;
using Kyberware.Domain.Attribution;

using MatchType = Kyberware.Domain.Attribution.MatchType;

namespace Kyberware.Cli.Stats;

/// <summary>
/// The words of the attribution quality: the matching methods, and the group the server counts each in
/// (<see cref="MatchTypeNames.Parse"/>: an unknown method counts as not matched).
/// </summary>
internal static class StatsQuality
{
    /// <summary>The group of the methods that match with certainty.</summary>
    public const string Deterministic = "deterministic";

    /// <summary>The group of the estimated matches.</summary>
    public const string Probabilistic = "probabilistic";

    /// <summary>The group of the installs that were not matched.</summary>
    public const string Unmatched = "unmatched";

    /// <summary>
    /// The name of a method: <c>install referrer</c>, <c>login</c>, <c>claim code</c>, <c>direct open</c>,
    /// <c>estimate</c>, <c>none</c>, or the name the server sent with <c> (counted as not matched)</c>.
    /// </summary>
    /// <param name="matchType">The method as the server sent it.</param>
    /// <returns>The name, safe for a terminal.</returns>
    public static string MethodName(string matchType)
    {
        ArgumentNullException.ThrowIfNull(matchType);

        string name = matchType.Trim();
        return Known(name, MatchTypeNames.InstallReferrer) ? "install referrer"
            : Known(name, MatchTypeNames.Login) ? "login"
            : Known(name, MatchTypeNames.ClaimCode) ? "claim code"
            : Known(name, MatchTypeNames.DirectOpen) ? "direct open"
            : Known(name, MatchTypeNames.Probabilistic) ? "estimate"
            : Known(name, MatchTypeNames.None) ? "none"
            : TerminalText.Reveal(matchType) + " (counted as not matched)";
    }

    /// <summary>The group the server counts a method in.</summary>
    /// <param name="matchType">The method as the server sent it.</param>
    /// <returns><see cref="Deterministic"/>, <see cref="Probabilistic"/> or <see cref="Unmatched"/>.</returns>
    public static string Group(string matchType) => MatchTypeNames.Parse(matchType) switch
    {
        MatchType.InstallReferrer or MatchType.Login or MatchType.ClaimCode or MatchType.DirectOpen => Deterministic,
        MatchType.Probabilistic => Probabilistic,
        _ => Unmatched,
    };

    /// <summary>Whether a trimmed name is a method's name, ignoring case.</summary>
    /// <param name="name">The trimmed name.</param>
    /// <param name="known">The method's name.</param>
    /// <returns><see langword="true"/> when they are equal.</returns>
    private static bool Known(string name, string known) => string.Equals(name, known, StringComparison.OrdinalIgnoreCase);
}
