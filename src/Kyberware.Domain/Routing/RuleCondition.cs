namespace Kyberware.Domain.Routing;

/// <summary>
/// The conditions of a routing rule. The rule matches when all of them are true. An answer can have a member that is
/// not in this list: a condition that only a later release knows. A request with such a member is refused.
/// </summary>
/// <remarks>
/// <para>
/// Every property is optional. A property left <see langword="null"/> (or set to an empty array)
/// means "do not care" and is skipped during evaluation. Within a single property the listed
/// values are OR-ed; across properties the results are AND-ed. A condition with no property set
/// at all therefore matches every client. The only way to express the catch-all rule is
/// <see cref="RoutingRule.When"/> being <see langword="null"/>, which is what
/// <see cref="RoutingRuleValidator"/> recognises as the mandatory default rule; it refuses an empty
/// condition, because on any other rule it would shadow every rule after it.
/// </para>
/// <para>
/// Comparisons are culture independent: platforms and channels are matched against their canonical
/// lowercase names, countries against ISO-3166-1 alpha-2 codes, and languages against the primary
/// subtag only, so a rule that lists <c>"sk"</c> also matches a client that announced <c>sk-SK</c>.
/// </para>
/// </remarks>
public sealed record RuleCondition
{
    /// <summary>The platforms: <c>ios</c>, <c>android</c>, <c>desktop</c>, <c>other</c> or <c>unknown</c>.</summary>
    public string[]? Platform { get; init; }

    /// <summary>The version of the operating system.</summary>
    public VersionPredicate? OsVersion { get; init; }

    /// <summary>
    /// The version of the app. Only a request of the app itself has it: <c>POST /v1/resolve-link</c>, or a request to
    /// the short link with a user agent such as <c>KyberwareSdk/3.2.0</c>. A click in a browser never matches.
    /// </summary>
    public VersionPredicate? AppVersion { get; init; }

    /// <summary>The countries, as ISO 3166-1 codes with two capital letters, for example <c>SK</c>.</summary>
    public string[]? Country { get; init; }

    /// <summary>The regions in a country: the second part of an ISO 3166-2 code, for example <c>BL</c> for SK-BL.</summary>
    public string[]? Region { get; init; }

    /// <summary>
    /// The languages, for example <c>sk</c>. The rule compares only the first part of a tag such as <c>sk-SK</c>.
    /// </summary>
    public string[]? Language { get; init; }

    /// <summary>The channels, for example <c>browser</c> or <c>in_app_ig</c>.</summary>
    public string[]? Channel { get; init; }

    /// <summary>The time, in UTC.</summary>
    public TimeWindowPredicate? TimeWindow { get; init; }

    /// <summary>
    /// A deterministic A/B test. The variants divide the A/B buckets from 0 to 99 in their order. If the percentages
    /// are less than 100, the rule does not match the other buckets, and the next rule follows.
    /// </summary>
    public AbVariant[]? Ab
    {
        get => _ab as AbVariant[] ?? (_ab as AbAndUnknown)?.Ab;
        init => _ab = Unknown is { } unknown ? new AbAndUnknown(value, unknown) : value;
    }

    /// <summary>
    /// The conditions that this release does not know, by their names: a later release added them. <see langword="null"/>
    /// without such a condition.
    /// </summary>
    /// <remarks>
    /// <see cref="RoutingEngine"/> does not apply a rule that has one, except when the rule blocks. Each document that is
    /// written from this object has them again, thus no release removes a condition of a later one. The body of a request
    /// cannot have one (<see cref="KyberwareJson.AddRequestRules"/>).
    /// </remarks>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Unknown
    {
        get => (_ab as AbAndUnknown)?.Unknown;
        init => _ab = value is null ? Ab : new AbAndUnknown(Ab, value);
    }

    /// <summary>
    /// The A/B split, or an <see cref="AbAndUnknown"/>. One field has both, because an edge node reads each condition again
    /// for each visit, and nearly no condition has an unknown member. A second field would cost memory for all of them.
    /// </summary>
    private readonly object? _ab;

    private sealed record AbAndUnknown(AbVariant[]? Ab, Dictionary<string, JsonElement> Unknown);
}
