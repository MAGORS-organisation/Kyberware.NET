namespace Kyberware.Domain.Contracts;

/// <summary>What a simulation did with one routing rule: an item of <c>trace</c>.</summary>
public sealed record SimulationStep
{
    /// <summary>The place of the rule in <c>routing_rules</c>. The first rule has the number 1.</summary>
    public required int RuleNumber { get; init; }

    /// <summary>The <c>id</c> of the rule.</summary>
    public required string RuleId { get; init; }

    /// <summary><c>matched</c>, <c>not_matched</c> or <c>not_evaluated</c>. Only one rule can match.</summary>
    public required string Result { get; init; }

    /// <summary>
    /// Why the rule has this result. <c>matched</c>: <c>conditions_met</c> or <c>default_rule</c>. <c>not_matched</c>: the
    /// first member of <c>when</c> that does not agree with the client, for example <c>platform</c> or <c>os_version</c>. It
    /// can also be a condition that only a later release knows. Or <c>no_action</c>, for a rule without an action.
    /// <c>not_evaluated</c>: <c>earlier_rule_matched</c>. A later release can have more values.
    /// </summary>
    public required string Reason { get; init; }

    /// <summary>
    /// The reason as an English sentence for a person. The text can change in each release. Absent when it would say
    /// nothing more than <c>reason</c>.
    /// </summary>
    public string? Detail { get; init; }
}

/// <summary>The values of <see cref="SimulationStep.Result"/>.</summary>
public static class SimulationResults
{
    /// <summary>The rule is the one that decides.</summary>
    public const string Matched = "matched";

    /// <summary>The rule does not agree with the client.</summary>
    public const string NotMatched = "not_matched";

    /// <summary>Nobody asked the rule, because one before it matched.</summary>
    public const string NotEvaluated = "not_evaluated";
}

/// <summary>The values of <see cref="SimulationStep.Reason"/>.</summary>
/// <remarks>
/// They are texts and not an enumeration: a new condition of a rule brings a new reason, and a client must accept it.
/// </remarks>
public static class SimulationReasons
{
    /// <summary>Each condition that this release knows agrees with the client.</summary>
    public const string ConditionsMet = "conditions_met";

    /// <summary>The rule has no condition, so it matches each client.</summary>
    public const string DefaultRule = "default_rule";

    /// <summary>The rule has no action, so it cannot decide. The API does not store such a rule.</summary>
    public const string NoAction = "no_action";

    /// <summary>A rule before this one matched.</summary>
    public const string EarlierRuleMatched = "earlier_rule_matched";

    /// <summary>The reason for a condition that does not agree with the client: the name of the member in <c>when</c>.</summary>
    /// <param name="failed">The field on which the engine stopped.</param>
    /// <returns>The name of the member, for example <c>os_version</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// No field failed, the field has no name yet, or it is <see cref="RuleConditionField.Unknown"/>: then
    /// <see cref="RuleCondition.Unknown"/> has the name.
    /// </exception>
    public static string From(RuleConditionField failed) => failed switch
    {
        RuleConditionField.Platform => "platform",
        RuleConditionField.Country => "country",
        RuleConditionField.Region => "region",
        RuleConditionField.Language => "language",
        RuleConditionField.Channel => "channel",
        RuleConditionField.OsVersion => "os_version",
        RuleConditionField.AppVersion => "app_version",
        RuleConditionField.TimeWindow => "time_window",
        RuleConditionField.Ab => "ab",
        _ => throw new ArgumentOutOfRangeException(nameof(failed), failed, "This field is not a reason."),
    };
}
