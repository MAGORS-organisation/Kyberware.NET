namespace Kyberware.Control.Features.Links;

/// <summary>
/// The sentences the rule simulator explains itself with. English is the only language of the
/// management API.
/// </summary>
/// <remarks>
/// <para>
/// The simulator answers a human question — "why did rule 2 lose?" — so its output is prose and
/// therefore user-facing text. The alternative, a machine readable diff every client would have to
/// render into sentences, moves the wording into each client and lets them drift apart.
/// </para>
/// <para>
/// The templates are positional rather than named, and are formatted with
/// <see cref="CultureInfo.InvariantCulture"/>: the values interpolated into them are identifiers and
/// codes — a platform name, a country code, a rule identifier — not numbers or dates whose spelling
/// should follow a locale.
/// </para>
/// </remarks>
internal sealed class SimulationVocabulary
{
    /// <summary>The vocabulary every simulation uses.</summary>
    internal static SimulationVocabulary English { get; } = new()
    {
        Matched = "Rule {0} \"{1}\" matched: every condition held.",
        DefaultMatched = "Rule {0} \"{1}\" is the default rule, so it matches every client.",
        NotEvaluated = "Rule {0} \"{1}\" was not evaluated because rule {2} had already matched.",
        NotMatched = "Rule {0} \"{1}\" did not match: {2}.",
        NoRules = "This link has no routing rules, so nothing can match and the link answers 404.",
        NoMatch = "No rule matched. A link without a default rule cannot happen through this API, so "
            + "this rule set was written directly to the database.",
        ReasonPlatform = "the client is {0} and the rule requires {1}",
        ReasonCountry = "the client is in {0} and the rule requires {1}",
        ReasonRegion = "the client region is {0} and the rule requires {1}",
        ReasonLanguage = "the client language is {0} and the rule requires {1}",
        ReasonChannel = "the client arrived through {0} and the rule requires {1}",
        ReasonOsVersion = "the operating system version {0} is outside the range the rule requires",
        ReasonAppVersion = "the application version {0} is outside the range the rule requires",
        ReasonTimeWindow = "{0} is outside the rule's time window",
        ReasonAbBucket = "the A/B bucket {0} falls outside the share this rule takes",
        Unknown = "unknown",
        AbSelected = "A/B variant \"{0}\" was selected for bucket {1}.",
    };

    /// <summary>Template for a rule whose conditions all held.</summary>
    public required string Matched { get; init; }

    /// <summary>Template for the default rule when it is the one that matched.</summary>
    public required string DefaultMatched { get; init; }

    /// <summary>Template for a rule that came after the winner.</summary>
    public required string NotEvaluated { get; init; }

    /// <summary>Template for a rule that was evaluated and lost.</summary>
    public required string NotMatched { get; init; }

    /// <summary>Sentence used when the link declares no rules at all.</summary>
    public required string NoRules { get; init; }

    /// <summary>Sentence used when no rule matched and there was no default rule.</summary>
    public required string NoMatch { get; init; }

    /// <summary>Reason template for a platform mismatch.</summary>
    public required string ReasonPlatform { get; init; }

    /// <summary>Reason template for a country mismatch.</summary>
    public required string ReasonCountry { get; init; }

    /// <summary>Reason template for a region mismatch.</summary>
    public required string ReasonRegion { get; init; }

    /// <summary>Reason template for a language mismatch.</summary>
    public required string ReasonLanguage { get; init; }

    /// <summary>Reason template for a channel mismatch.</summary>
    public required string ReasonChannel { get; init; }

    /// <summary>Reason template for an operating system version outside the predicate.</summary>
    public required string ReasonOsVersion { get; init; }

    /// <summary>Reason template for an application version outside the predicate.</summary>
    public required string ReasonAppVersion { get; init; }

    /// <summary>Reason template for an instant outside the rule's time window.</summary>
    public required string ReasonTimeWindow { get; init; }

    /// <summary>Reason template for an A/B bucket outside the rule's share.</summary>
    public required string ReasonAbBucket { get; init; }

    /// <summary>Word used where the client supplied no value for a dimension.</summary>
    public required string Unknown { get; init; }

    /// <summary>Template announcing which A/B variant the bucket selected.</summary>
    public required string AbSelected { get; init; }

    /// <summary>Formats a template with invariant culture.</summary>
    /// <param name="template">One of the templates on this vocabulary.</param>
    /// <param name="arguments">The values to interpolate.</param>
    /// <returns>The formatted sentence.</returns>
    internal static string Format(string template, params object?[] arguments) =>
        string.Format(CultureInfo.InvariantCulture, template, arguments);
}
