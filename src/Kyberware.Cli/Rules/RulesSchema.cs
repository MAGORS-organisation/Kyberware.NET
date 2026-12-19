namespace Kyberware.Cli.Rules;

/// <summary>
/// The shape of a routing-rules document: the keys allowed in each mapping, the keys a mapping must
/// have, the values of the two enumerations, and the messages for a document of the wrong shape.
/// </summary>
/// <remarks>
/// Names are the API's wire names, so a document is the same in YAML and in JSON. The keys are
/// listed in the order the API documents them, which is also the order of the <c>Allowed here</c>
/// lists in the messages.
/// </remarks>
internal static class RulesSchema
{
    /// <summary>The only key of the root mapping.</summary>
    public const string RulesKey = "rules";

    /// <summary>The message for a root that is neither a <c>rules:</c> mapping nor a list.</summary>
    public const string RootMessage = "The file must hold a \"rules:\" list.";

    /// <summary>The message for a value that must be a list.</summary>
    public const string ExpectedList = "Expected a list.";

    /// <summary>The message for a value that must be a mapping.</summary>
    public const string ExpectedMapping = "Expected a mapping.";

    /// <summary>The message for a value that must be a single value.</summary>
    public const string ExpectedScalar = "Expected a single value, not a list or mapping.";

    /// <summary>The message for a value that must be a whole number.</summary>
    public const string ExpectedWholeNumber = "Expected a whole number.";

    /// <summary>The keys of the root mapping.</summary>
    public static IReadOnlyList<string> RootKeys { get; } = [RulesKey];

    /// <summary>The keys of a rule.</summary>
    public static IReadOnlyList<string> RuleKeys { get; } = ["id", "when", "then"];

    /// <summary>The keys of a rule's <c>when</c> mapping.</summary>
    public static IReadOnlyList<string> ConditionKeys { get; } =
        ["platform", "country", "region", "language", "channel", "os_version", "app_version", "time_window", "ab"];

    /// <summary>The <c>when</c> keys that hold a list of strings (a single value is read as a one-item list).</summary>
    public static IReadOnlyList<string> ConditionListKeys { get; } = ["platform", "country", "region", "language", "channel"];

    /// <summary>The <c>when</c> keys that hold a version predicate.</summary>
    public static IReadOnlyList<string> ConditionVersionKeys { get; } = ["os_version", "app_version"];

    /// <summary>The keys of a version predicate, in the order the CLI describes them.</summary>
    public static IReadOnlyList<string> VersionKeys { get; } = ["eq", "gt", "gte", "lt", "lte"];

    /// <summary>The keys of a <c>time_window</c> mapping.</summary>
    public static IReadOnlyList<string> TimeWindowKeys { get; } = ["from", "to", "hours_utc", "days_of_week_utc"];

    /// <summary>The <c>time_window</c> keys that hold an instant.</summary>
    public static IReadOnlyList<string> TimeWindowInstantKeys { get; } = ["from", "to"];

    /// <summary>The keys of one A/B variant; both are required.</summary>
    public static IReadOnlyList<string> AbKeys { get; } = ["variant", "percent"];

    /// <summary>The keys of a rule's <c>then</c> mapping.</summary>
    public static IReadOnlyList<string> ActionKeys { get; } =
        ["action", "url", "store_url", "deeplink_path", "referrer_template", "interstitial"];

    /// <summary>The <c>then</c> keys that hold a string.</summary>
    public static IReadOnlyList<string> ActionStringKeys { get; } = ["url", "store_url", "deeplink_path", "referrer_template"];

    /// <summary>The values of <c>then.action</c>.</summary>
    public static IReadOnlyList<string> Actions { get; } = ["web", "app_or_store", "store_only", "app_only", "block"];

    /// <summary>The values of <c>then.interstitial</c>; <c>auto</c> is the default.</summary>
    public static IReadOnlyList<string> InterstitialModes { get; } = ["auto", "always", "never"];

    /// <summary>Whether a key is one of a list of keys (exact, case-sensitive).</summary>
    /// <param name="keys">The allowed keys.</param>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> when the key is listed.</returns>
    public static bool IsOneOf(IReadOnlyList<string> keys, string key)
    {
        ArgumentNullException.ThrowIfNull(keys);
        foreach (string candidate in keys)
        {
            if (string.Equals(candidate, key, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Reads an enumeration value the forgiving way: surrounding white space ignored, any case, and
    /// <c>-</c> accepted for <c>_</c> (<c>App-Or-Store</c> is <c>app_or_store</c>).
    /// </summary>
    /// <param name="value">The value as written.</param>
    /// <param name="allowed">The canonical values.</param>
    /// <returns>The canonical value, or <see langword="null"/> when the value is not one of them.</returns>
    public static string? NormalizeEnum(string value, IReadOnlyList<string> allowed)
    {
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(allowed);

        string normalized = value.Trim().Replace('-', '_').ToLowerInvariant();
        return IsOneOf(allowed, normalized) ? normalized : null;
    }

    /// <summary>The message for a key that is not allowed in its mapping.</summary>
    /// <param name="key">The key as written.</param>
    /// <param name="allowed">The keys allowed there.</param>
    /// <returns>The message.</returns>
    public static string UnknownField(string key, IReadOnlyList<string> allowed) =>
        "Unknown field \"" + key + "\". Allowed here: " + string.Join(", ", allowed) + ".";

    /// <summary>The message for a required key that is missing.</summary>
    /// <param name="key">The key.</param>
    /// <returns>The message.</returns>
    public static string MissingField(string key) => "The field \"" + key + "\" is missing.";

    /// <summary>The message for an unknown <c>then.action</c>.</summary>
    /// <param name="value">The value as written.</param>
    /// <returns>The message.</returns>
    public static string UnknownAction(string value) =>
        "Unknown action \"" + value + "\". Allowed: " + string.Join(", ", Actions) + ".";

    /// <summary>The message for an unknown <c>then.interstitial</c>.</summary>
    /// <param name="value">The value as written.</param>
    /// <returns>The message.</returns>
    public static string UnknownInterstitial(string value) =>
        "Unknown interstitial mode \"" + value + "\". Allowed: " + string.Join(", ", InterstitialModes) + ".";
}
