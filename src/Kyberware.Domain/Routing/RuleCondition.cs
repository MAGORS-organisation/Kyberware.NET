namespace Kyberware.Domain.Routing;

/// <summary>
/// The <c>when</c> half of a routing rule. An answer can have a member that is not in this list: a condition that only a
/// later release knows. A request with such a member is refused.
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
    /// <summary>
    /// Platforms the rule applies to, using the canonical names in <see cref="PlatformNames"/>:
    /// <c>"ios"</c>, <c>"android"</c>, <c>"desktop"</c>, <c>"other"</c>, <c>"unknown"</c>.
    /// </summary>
    public string[]? Platform { get; init; }

    /// <summary>Constraint on the operating system version reported by the client.</summary>
    public VersionPredicate? OsVersion { get; init; }

    /// <summary>
    /// Constraint on the host application version. Only the application knows it, so this matches
    /// only a request the application made: a direct open the SDK resolves through
    /// <c>POST /v1/resolve-link</c>, or a request to the link whose user agent carries the version
    /// as <c>KyberwareSdk/3.2.0</c>. A click in a browser or an in-app browser has no application
    /// version, so it never matches and falls through to the next rule.
    /// </summary>
    public VersionPredicate? AppVersion { get; init; }

    /// <summary>Countries the rule applies to, as ISO-3166-1 alpha-2 codes in upper case, for example <c>"SK"</c>.</summary>
    public string[]? Country { get; init; }

    /// <summary>
    /// Sub-national regions the rule applies to, in the notation produced by the GeoIP provider: the
    /// subdivision part of an ISO 3166-2 code, for example <c>"BL"</c> for SK-BL.
    /// </summary>
    public string[]? Region { get; init; }

    /// <summary>
    /// Languages the rule applies to, as lowercase primary subtags, for example <c>"sk"</c>. A longer tag
    /// such as <c>"sk-SK"</c> is accepted and compared on its primary subtag.
    /// </summary>
    public string[]? Language { get; init; }

    /// <summary>Client channels the rule applies to, using the canonical names in <see cref="ChannelNames"/>.</summary>
    public string[]? Channel { get; init; }

    /// <summary>Time constraint evaluated in UTC.</summary>
    public TimeWindowPredicate? TimeWindow { get; init; }

    /// <summary>
    /// Deterministic A/B split. The variants are laid out as consecutive percentage ranges over the
    /// bucket space produced by <see cref="ConsistentBucket.Of(string)"/>; if the bucket falls beyond the
    /// accumulated total, the rule does not match and evaluation continues with the next rule.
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
