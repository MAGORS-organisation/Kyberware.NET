using Kyberware.Domain.Attribution;

namespace Kyberware.Control.Features.Attribution;

/// <summary>
/// The four deferred matching strategies, in the order the default configuration tries
/// them.
/// </summary>
/// <remarks>
/// This is not the same thing as <see cref="Kyberware.Domain.Attribution.MatchType"/>. A match type says
/// what produced an attribution and is a persisted, public value; a strategy says what the engine
/// is about to attempt. <see cref="Kyberware.Domain.Attribution.MatchType.DirectOpen"/> has no strategy
/// here because it is not deferred at all: it arrives as a <c>link_open</c> event on
/// <c>POST /v1/events</c>.
/// </remarks>
public enum AttributionStrategy
{
    /// <summary>The configured name was not recognised.</summary>
    Unknown = 0,

    /// <summary>S1 — the Android Play Install Referrer carries the click identifier. Deterministic.</summary>
    InstallReferrer = 1,

    /// <summary>S2 — an account hash reported after sign-in matches one recorded with a click. Deterministic.</summary>
    Login = 2,

    /// <summary>S3 — the user typed the code shown on the interstitial page. Deterministic.</summary>
    ClaimCode = 3,

    /// <summary>S4 — device signals resemble a recent click. Never deterministic, opt-in, consent gated.</summary>
    Probabilistic = 4,
}

/// <summary>
/// Configuration names of the strategies, as they appear in <c>Kyberware:Attribution:Strategies</c>.
/// </summary>
/// <remarks>
/// The names deliberately equal the corresponding <see cref="Kyberware.Domain.Attribution.MatchTypeNames"/>
/// values, so an operator reading a configuration file and an analyst reading the
/// <c>attributions.match_type</c> column are looking at the same vocabulary.
/// </remarks>
public static class AttributionStrategyNames
{
    /// <summary>Configuration name of <see cref="AttributionStrategy.InstallReferrer"/>.</summary>
    public const string InstallReferrer = MatchTypeNames.InstallReferrer;

    /// <summary>Configuration name of <see cref="AttributionStrategy.Login"/>.</summary>
    public const string Login = MatchTypeNames.Login;

    /// <summary>Configuration name of <see cref="AttributionStrategy.ClaimCode"/>.</summary>
    public const string ClaimCode = MatchTypeNames.ClaimCode;

    /// <summary>Configuration name of <see cref="AttributionStrategy.Probabilistic"/>.</summary>
    public const string Probabilistic = MatchTypeNames.Probabilistic;

    private static readonly Dictionary<string, AttributionStrategy> Strategies = new(StringComparer.OrdinalIgnoreCase)
    {
        [InstallReferrer] = AttributionStrategy.InstallReferrer,
        [Login] = AttributionStrategy.Login,
        [ClaimCode] = AttributionStrategy.ClaimCode,
        [Probabilistic] = AttributionStrategy.Probabilistic,
    };

    /// <summary>Each name that a configuration can have.</summary>
    public static IReadOnlyCollection<string> All => Strategies.Keys;

    /// <summary>Parses a configured strategy name.</summary>
    /// <param name="value">The name as configured. Matching is case insensitive and surrounding
    /// whitespace is ignored.</param>
    /// <returns>The strategy, or <see cref="AttributionStrategy.Unknown"/> for anything else. The
    /// parser fails closed: an unrecognised name never silently becomes a strategy that runs.</returns>
    public static AttributionStrategy Parse(string? value) =>
        value is not null && Strategies.TryGetValue(value.Trim(), out AttributionStrategy strategy) ? strategy : AttributionStrategy.Unknown;
}
