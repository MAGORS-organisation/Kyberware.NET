namespace Kyberware.Domain.Routing;

/// <summary>
/// The field of a <see cref="RuleCondition"/> whose check failed, as reported by
/// <see cref="RoutingEngine.FirstFailingField"/>.
/// </summary>
/// <remarks>
/// The members are listed in the order the engine checks the fields. The first failing field is the
/// one the engine stopped on, so an explanation built from it can never disagree with the decision.
/// </remarks>
public enum RuleConditionField
{
    /// <summary>Every field that is set held: the condition matches.</summary>
    None = 0,

    /// <summary><see cref="RuleCondition.Platform"/> did not hold.</summary>
    Platform = 1,

    /// <summary><see cref="RuleCondition.Country"/> did not hold.</summary>
    Country = 2,

    /// <summary><see cref="RuleCondition.Region"/> did not hold.</summary>
    Region = 3,

    /// <summary><see cref="RuleCondition.Language"/> did not hold.</summary>
    Language = 4,

    /// <summary><see cref="RuleCondition.Channel"/> did not hold.</summary>
    Channel = 5,

    /// <summary><see cref="RuleCondition.OsVersion"/> did not hold.</summary>
    OsVersion = 6,

    /// <summary><see cref="RuleCondition.AppVersion"/> did not hold.</summary>
    AppVersion = 7,

    /// <summary><see cref="RuleCondition.TimeWindow"/> did not hold.</summary>
    TimeWindow = 8,

    /// <summary>The A/B bucket fell outside the share <see cref="RuleCondition.Ab"/> declares.</summary>
    Ab = 9,

    /// <summary>
    /// Each other field held, but <see cref="RuleCondition.Unknown"/> has a condition that this release cannot check, and the
    /// rule does not block.
    /// </summary>
    Unknown = 10,
}
