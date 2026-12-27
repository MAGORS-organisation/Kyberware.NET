namespace Kyberware.Control.Features.Links;

/// <summary>
/// The sentences for <see cref="SimulationStep.Detail"/>. English is the only language of the
/// management API.
/// </summary>
/// <remarks>
/// <para>
/// A program reads <see cref="SimulationStep.Reason"/>. A person asks "why did rule 2 lose?", and the
/// sentence answers with the value of the client and the values that the rule requires. The server
/// writes it, so each client shows the same one.
/// </para>
/// <para>
/// The templates are positional rather than named, and are formatted with
/// <see cref="CultureInfo.InvariantCulture"/>: the values interpolated into them are identifiers and
/// codes — a platform name, a country code, a version — not numbers or dates whose spelling should
/// follow a locale.
/// </para>
/// </remarks>
internal sealed class SimulationVocabulary
{
    /// <summary>The vocabulary every simulation uses.</summary>
    internal static SimulationVocabulary English { get; } = new()
    {
        ReasonPlatform = "The client is {0} and the rule requires {1}.",
        ReasonCountry = "The country of the client is {0} and the rule requires {1}.",
        ReasonRegion = "The region of the client is {0} and the rule requires {1}.",
        ReasonLanguage = "The language of the client is {0} and the rule requires {1}.",
        ReasonChannel = "The channel of the client is {0} and the rule requires {1}.",
        ReasonOsVersion = "The operating system version of the client is {0}. The rule requires a different one.",
        ReasonAppVersion = "The app version of the client is {0}. The rule requires a different one.",
        ReasonTimeWindow = "The time {0} is outside the time window of the rule.",
        ReasonAbBucket = "The A/B bucket {0} is outside the share of the rule.",
        ReasonUnknown = "The rule does not match, because this release does not know these conditions: {0}.",
        BlocksWithoutUnknown = "The rule blocks, although this release does not know these conditions: {0}.",
        Unknown = "unknown",
    };

    /// <summary>Template for a platform mismatch.</summary>
    public required string ReasonPlatform { get; init; }

    /// <summary>Template for a country mismatch.</summary>
    public required string ReasonCountry { get; init; }

    /// <summary>Template for a region mismatch.</summary>
    public required string ReasonRegion { get; init; }

    /// <summary>Template for a language mismatch.</summary>
    public required string ReasonLanguage { get; init; }

    /// <summary>Template for a channel mismatch.</summary>
    public required string ReasonChannel { get; init; }

    /// <summary>Template for an operating system version outside the predicate.</summary>
    public required string ReasonOsVersion { get; init; }

    /// <summary>Template for an application version outside the predicate.</summary>
    public required string ReasonAppVersion { get; init; }

    /// <summary>Template for an instant outside the rule's time window.</summary>
    public required string ReasonTimeWindow { get; init; }

    /// <summary>Template for an A/B bucket outside the rule's share.</summary>
    public required string ReasonAbBucket { get; init; }

    /// <summary>Template for conditions that only a later release knows, in a rule that does not block.</summary>
    public required string ReasonUnknown { get; init; }

    /// <summary>Template for conditions that only a later release knows, in a rule that blocks.</summary>
    public required string BlocksWithoutUnknown { get; init; }

    /// <summary>Word used where the client supplied no value for a dimension.</summary>
    public required string Unknown { get; init; }

    /// <summary>Formats a template with invariant culture.</summary>
    /// <param name="template">One of the templates on this vocabulary.</param>
    /// <param name="arguments">The values to interpolate.</param>
    /// <returns>The formatted sentence.</returns>
    internal static string Format(string template, params object?[] arguments) =>
        string.Format(CultureInfo.InvariantCulture, template, arguments);
}
