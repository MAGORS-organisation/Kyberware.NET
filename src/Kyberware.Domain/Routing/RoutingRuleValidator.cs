using System.Text.Encodings.Web;

namespace Kyberware.Domain.Routing;

/// <summary>
/// Write-time validation of a rule set.
/// </summary>
/// <remarks>
/// <para>
/// This runs in the control plane before a link is stored, never on the resolve hot path. Its purpose
/// is to make the edge's job total: once a rule set has passed, the engine can assume there is exactly
/// one default rule, that every action has the URLs it needs, and that no URL can carry a scheme other
/// than <c>http</c> or <c>https</c>.
/// </para>
/// <para>
/// It also makes every condition mean what it says. A condition value the engine cannot compare — an
/// unknown platform or channel, a country that is not an ISO code, a version that is not a number — is
/// not an error at resolve time; the rule just never matches. A rule whose <c>when</c> constrains
/// nothing is the opposite failure: it matches everyone and hides every rule after it. Both are
/// refused here, against the vocabulary of <see cref="RoutingEngine"/> itself.
/// </para>
/// <para>
/// The rejection of a rule set without a default rule is the important one. Without it, a client that
/// matches nothing would silently receive <c>404</c> for a link the marketer believes is live — the
/// single most common way a hand-written rule set fails in production.
/// </para>
/// </remarks>
public static class RoutingRuleValidator
{
    /// <summary>Maximum number of rules per link. Beyond this the evaluation cost stops being predictable.</summary>
    public const int MaxRules = 50;

    /// <summary>
    /// The most bytes of all rules of a link together, as JSON without white space. The resolve index limits them only after the
    /// compression, so a text that repeats itself could be very long, and the edge node reads the rules again for each visit.
    /// </summary>
    public const int MaxJsonBytes = 64 * 1024;

    /// <summary>Longest deep link path, of a rule and of a link.</summary>
    public const int MaxDeeplinkPathLength = 2048;

    /// <summary>
    /// Longest referrer template. The edge node expands it for each visit, and only the first
    /// <see cref="RoutingUrlBuilder.MaxEncodedReferrerLength"/> characters of the result can reach the store.
    /// </summary>
    public const int MaxReferrerTemplateLength = 2048;

    private static readonly IReadOnlyList<RoutingValidationError> NoErrors = [];

    /// <summary>
    /// Writes an ampersand or a letter with a diacritic as itself, as a client sends it. By default, .NET writes six characters for it.
    /// </summary>
    private static readonly KyberwareDomainJsonContext AsSent = new(
        new JsonSerializerOptions(KyberwareDomainJsonContext.Default.Options) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    /// <summary>
    /// The platform names a rule may list: exactly the names <see cref="PlatformNames.From"/> produces
    /// for the members of <see cref="Platform"/>, so the vocabulary cannot drift from what the engine
    /// compares a rule against.
    /// </summary>
    private static readonly string[] PlatformVocabulary = NamesOf<Platform>(PlatformNames.From);

    /// <summary>The channel names a rule may list, derived from <see cref="ChannelNames.From"/> the same way.</summary>
    private static readonly string[] ChannelVocabulary = NamesOf<ClientChannel>(ChannelNames.From);

    /// <summary>
    /// Validates a rule set and returns every problem found, rather than stopping at the first one, so
    /// the API can answer with a complete RFC 9457 problem document.
    /// </summary>
    /// <param name="rules">The rule set to check. <see langword="null"/> and empty are both invalid.</param>
    /// <returns>An empty list when the rule set may be stored; otherwise one entry per problem.</returns>
    public static IReadOnlyList<RoutingValidationError> Validate(IReadOnlyList<RoutingRule>? rules)
    {
        var errors = new List<RoutingValidationError>();

        if (rules is null || rules.Count == 0)
        {
            errors.Add(new RoutingValidationError(
                "rules",
                "A link needs at least one rule, and one of them must be the default rule (a rule without \"when\")."));

            return errors;
        }

        if (rules.Count > MaxRules)
        {
            errors.Add(new RoutingValidationError(
                "rules",
                FormattableString.Invariant($"A link may declare at most {MaxRules} rules; {rules.Count} were supplied.")));
        }

        if (AreTooLong(rules))
        {
            errors.Add(new RoutingValidationError(
                "rules",
                FormattableString.Invariant($"All rules together can have at most {MaxJsonBytes / 1024} KiB of JSON.")));

            // Such rules can have more than a hundred thousand values, and each of them could add an error.
            return errors;
        }

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        int defaultCount = 0;

        for (int i = 0; i < rules.Count; i++)
        {
            RoutingRule rule = rules[i];

            if (rule is null)
            {
                errors.Add(new RoutingValidationError(RulePath(i, string.Empty), "The rule is null."));
                continue;
            }

            ValidateId(rule, i, seenIds, errors);

            if (rule.When is null)
            {
                defaultCount++;

                if (i != rules.Count - 1)
                {
                    errors.Add(new RoutingValidationError(
                        RulePath(i, string.Empty),
                        "The default rule (a rule without \"when\") must be the last rule; rules after it can never match."));
                }
            }
            else
            {
                ValidateCondition(rule.When, i, errors);
            }

            ValidateAction(rule.Then, i, errors);
        }

        if (defaultCount == 0)
        {
            errors.Add(new RoutingValidationError(
                "rules",
                "A default rule is required: exactly one rule must omit \"when\" so that every client resolves to a target."));
        }
        else if (defaultCount > 1)
        {
            errors.Add(new RoutingValidationError(
                "rules",
                FormattableString.Invariant($"Exactly one default rule is allowed; {defaultCount} rules omit \"when\".")));
        }

        return errors.Count == 0 ? NoErrors : errors;
    }

    /// <summary>Whether the rules are together longer than <see cref="MaxJsonBytes"/>.</summary>
    /// <param name="rules">The rules. Each of them can be incomplete.</param>
    /// <returns><see langword="true"/> when nobody can store them.</returns>
    public static bool AreTooLong(IReadOnlyList<RoutingRule> rules) =>
        JsonSerializer.SerializeToUtf8Bytes([.. rules], AsSent.RoutingRuleArray).Length > MaxJsonBytes;

    /// <summary>Convenience wrapper around <see cref="Validate"/>.</summary>
    /// <param name="rules">The rule set to check.</param>
    /// <returns><see langword="true"/> when the rule set may be stored.</returns>
    public static bool IsValid(IReadOnlyList<RoutingRule>? rules) => Validate(rules).Count == 0;

    private static void ValidateId(RoutingRule rule, int index, HashSet<string> seenIds, List<RoutingValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(rule.Id))
        {
            errors.Add(new RoutingValidationError(
                RulePath(index, ".id"),
                "The rule id is required; it must be unique within the link, and the simulator names the rule that matched by it."));

            return;
        }

        if (!seenIds.Add(rule.Id))
        {
            errors.Add(new RoutingValidationError(
                RulePath(index, ".id"),
                FormattableString.Invariant($"Duplicate rule id \"{rule.Id}\"; ids must be unique within a link.")));
        }
    }

    private static void ValidateAction(RuleAction? action, int index, List<RoutingValidationError> errors)
    {
        if (action is null)
        {
            errors.Add(new RoutingValidationError(RulePath(index, ".then"), "The \"then\" action is required."));
            return;
        }

        if (!Enum.IsDefined(action.Action))
        {
            errors.Add(new RoutingValidationError(
                RulePath(index, ".then.action"),
                "Unknown action. Allowed: web, app_or_store, store_only, app_only, block."));
        }

        if (!Enum.IsDefined(action.Interstitial))
        {
            errors.Add(new RoutingValidationError(
                RulePath(index, ".then.interstitial"),
                "Unknown interstitial mode. Allowed: auto, always, never."));
        }

        if (action.Action == RoutingActionKind.Web && string.IsNullOrWhiteSpace(action.Url))
        {
            errors.Add(new RoutingValidationError(
                RulePath(index, ".then.url"),
                "The \"web\" action requires an absolute http or https url."));
        }

        if (action.Action is RoutingActionKind.AppOrStore or RoutingActionKind.StoreOnly
            && string.IsNullOrWhiteSpace(action.StoreUrl))
        {
            errors.Add(new RoutingValidationError(
                RulePath(index, ".then.store_url"),
                "The \"app_or_store\" and \"store_only\" actions require an absolute http or https store_url."));
        }

        ValidateUrl(action.Url, RulePath(index, ".then.url"), errors);
        ValidateUrl(action.StoreUrl, RulePath(index, ".then.store_url"), errors);
        ValidateDeeplinkPath(action.DeeplinkPath, index, errors);

        if (action.ReferrerTemplate?.Length > MaxReferrerTemplateLength)
        {
            errors.Add(new RoutingValidationError(
                RulePath(index, ".then.referrer_template"),
                FormattableString.Invariant($"The referrer template must be at most {MaxReferrerTemplateLength} characters.")));
        }
    }

    private static void ValidateUrl(string? url, string path, List<RoutingValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            errors.Add(new RoutingValidationError(path, "The url must be absolute, including the scheme and host."));
            return;
        }

        if (uri.Scheme is not ("http" or "https"))
        {
            errors.Add(new RoutingValidationError(
                path,
                FormattableString.Invariant($"Scheme \"{uri.Scheme}\" is not allowed; the url must be an absolute http or https URL.")));
        }
    }

    /// <summary>
    /// A deep link path is a path, never a URL. Accepting an absolute or protocol-relative value here
    /// would turn <c>deeplink_path</c> into an open redirect that bypasses the target URL policy.
    /// </summary>
    /// <summary>
    /// Validates a deep-link relative path against open-redirect, scheme smuggling, whitespace, and
    /// path-traversal payloads.
    /// </summary>
    /// <param name="deeplinkPath">Candidate deep-link path.</param>
    /// <returns>
    /// <see langword="null"/> when the value is null, empty, or valid; otherwise a human-readable
    /// error message explaining why it was refused.
    /// </returns>
    public static string? ValidateDeeplinkPath(string? deeplinkPath)
    {
        if (string.IsNullOrEmpty(deeplinkPath))
        {
            return null;
        }

        if (deeplinkPath.Length > MaxDeeplinkPathLength)
        {
            return FormattableString.Invariant($"The deep link path must be at most {MaxDeeplinkPathLength} characters.");
        }

        foreach (char c in deeplinkPath)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c))
            {
                return "The deep link path must not contain control characters or whitespace.";
            }
        }

        if (deeplinkPath.Contains('\\', StringComparison.Ordinal)
            || deeplinkPath.Contains("://", StringComparison.Ordinal)
            || deeplinkPath.StartsWith("//", StringComparison.Ordinal))
        {
            return "The deep link path must be a path such as \"/product/123\", not an absolute or "
                + "protocol-relative URL.";
        }

        int colon = deeplinkPath.IndexOf(':');
        int delimiter = deeplinkPath.IndexOfAny(['/', '?', '#']);

        if (colon >= 0 && (delimiter < 0 || colon < delimiter))
        {
            return "The deep link path must not begin with a URL scheme.";
        }

        string pathOnly = delimiter >= 0 && deeplinkPath[delimiter] != '/'
            ? deeplinkPath[..delimiter]
            : deeplinkPath.Split(['?', '#'], 2)[0];

        foreach (string segment in pathOnly.Split('/'))
        {
            if (segment.Equals("..", StringComparison.Ordinal)
                || segment.Equals("%2e%2e", StringComparison.OrdinalIgnoreCase)
                || segment.Equals(".%2e", StringComparison.OrdinalIgnoreCase)
                || segment.Equals("%2e.", StringComparison.OrdinalIgnoreCase))
            {
                return "The deep link path must not contain path traversal segments.";
            }
        }

        return null;
    }

    private static void ValidateDeeplinkPath(string? deeplinkPath, int index, List<RoutingValidationError> errors)
    {
        string? error = ValidateDeeplinkPath(deeplinkPath);

        if (error is not null)
        {
            errors.Add(new RoutingValidationError(RulePath(index, ".then.deeplink_path"), error));
        }
    }

    /// <summary>
    /// Checks every condition value against what <see cref="RoutingEngine"/> can actually compare it
    /// with. A value outside that vocabulary is not an error at resolve time — it simply never matches —
    /// which is exactly why it has to be refused here: a rule scoped to <c>"iphone"</c> would otherwise
    /// be stored, shown as live, and send nobody anywhere.
    /// </summary>
    private static void ValidateCondition(RuleCondition when, int index, List<RoutingValidationError> errors)
    {
        if (IsCatchAll(when))
        {
            errors.Add(new RoutingValidationError(
                RulePath(index, ".when"),
                "The condition is empty, so the rule matches every client and no rule after it can ever match. "
                + "Add at least one condition, or omit \"when\" to make this the default rule."));
        }

        ValidateValues(when.Platform, index, ".when.platform", CheckPlatform, errors);
        ValidateValues(when.Channel, index, ".when.channel", CheckChannel, errors);
        ValidateValues(when.Country, index, ".when.country", CheckCountry, errors);
        ValidateValues(when.Region, index, ".when.region", CheckRegion, errors);
        ValidateValues(when.Language, index, ".when.language", CheckLanguage, errors);
        ValidateVersion(when.OsVersion, index, ".when.os_version", errors);
        ValidateVersion(when.AppVersion, index, ".when.app_version", errors);
        ValidateAb(when.Ab, index, errors);
        ValidateTimeWindow(when.TimeWindow, index, errors);
    }

    /// <summary>
    /// True when no property of the condition constrains anything. <see cref="RoutingEngine"/> skips a
    /// property that is absent, an empty array, a version predicate without a bound or a time window
    /// without a component, so such a condition matches every client: on a rule that is not the
    /// default, it shadows every rule after it, the default included.
    /// </summary>
    private static bool IsCatchAll(RuleCondition when) =>
        when.Platform is not { Length: > 0 }
        && when.OsVersion is not { HasBound: true }
        && when.AppVersion is not { HasBound: true }
        && when.Country is not { Length: > 0 }
        && when.Region is not { Length: > 0 }
        && when.Language is not { Length: > 0 }
        && when.Channel is not { Length: > 0 }
        && when.TimeWindow is not { HasConstraint: true }
        && when.Ab is not { Length: > 0 }
        && when.Unknown is not { Count: > 0 };

    /// <summary>
    /// Checks each entry of a list-valued condition. The engine trims an entry and ignores its case, so
    /// the check does too; a blank entry is refused because the engine skips it, and a list holding
    /// nothing else can then never match.
    /// </summary>
    private static void ValidateValues(
        string[]? values,
        int index,
        string field,
        Func<string, string?> check,
        List<RoutingValidationError> errors)
    {
        if (values is null)
        {
            return;
        }

        for (int v = 0; v < values.Length; v++)
        {
            string? value = values[v];
            string? error = string.IsNullOrWhiteSpace(value)
                ? "An empty value can never match; remove it."
                : check(value.Trim());

            if (error is not null)
            {
                errors.Add(new RoutingValidationError(RulePath(index, FormattableString.Invariant($"{field}[{v}]")), error));
            }
        }
    }

    private static string? CheckPlatform(string value) =>
        IsOneOf(value, PlatformVocabulary)
            ? null
            : FormattableString.Invariant($"Unknown platform \"{value}\". Allowed: {string.Join(", ", PlatformVocabulary)}.");

    private static string? CheckChannel(string value) =>
        IsOneOf(value, ChannelVocabulary)
            ? null
            : FormattableString.Invariant($"Unknown channel \"{value}\". Allowed: {string.Join(", ", ChannelVocabulary)}.");

    /// <summary>The GeoIP lookup reports ISO 3166-1 alpha-2 codes; the engine compares them ignoring case.</summary>
    private static string? CheckCountry(string value) =>
        value.Length == 2 && char.IsAsciiLetter(value[0]) && char.IsAsciiLetter(value[1])
            ? null
            : FormattableString.Invariant($"\"{value}\" is not an ISO 3166-1 alpha-2 country code such as \"SK\".");

    /// <summary>
    /// The GeoIP lookup reports the subdivision part of an ISO 3166-2 code, which is one to three
    /// letters or digits: <c>"BL"</c> for SK-BL, never the whole code.
    /// </summary>
    private static string? CheckRegion(string value) =>
        value.Length is >= 1 and <= 3 && IsAsciiLettersOrDigits(value)
            ? null
            : FormattableString.Invariant(
                $"\"{value}\" is not a region code. Use the subdivision part of an ISO 3166-2 code as the GeoIP database reports it: one to three letters or digits, such as \"BL\" for SK-BL.");

    /// <summary>
    /// The engine compares the primary subtag only, which is a two- or three-letter ISO 639 code in
    /// every tag a browser announces. Further subtags, separated by <c>'-'</c> or <c>'_'</c> as the
    /// engine accepts, are allowed but play no part in the match.
    /// </summary>
    private static string? CheckLanguage(string value)
    {
        string[] subtags = value.Split(['-', '_']);
        bool wellFormed = subtags[0].Length is 2 or 3 && IsAsciiLetters(subtags[0]);

        for (int s = 1; wellFormed && s < subtags.Length; s++)
        {
            wellFormed = subtags[s].Length is >= 1 and <= 8 && IsAsciiLettersOrDigits(subtags[s]);
        }

        return wellFormed
            ? null
            : FormattableString.Invariant(
                $"\"{value}\" is not a language tag such as \"sk\" or \"sk-SK\"; the rule is matched on its two- or three-letter primary subtag.");
    }

    /// <summary>
    /// Checks each bound against <see cref="VersionComparer"/>, and the bounds against each other: a
    /// predicate that no version can satisfy is a rule that never matches.
    /// </summary>
    private static void ValidateVersion(VersionPredicate? predicate, int index, string field, List<RoutingValidationError> errors)
    {
        if (predicate is null)
        {
            return;
        }

        bool wellFormed = ValidateBound(predicate.Eq, index, field + ".eq", errors);
        wellFormed &= ValidateBound(predicate.Gt, index, field + ".gt", errors);
        wellFormed &= ValidateBound(predicate.Gte, index, field + ".gte", errors);
        wellFormed &= ValidateBound(predicate.Lt, index, field + ".lt", errors);
        wellFormed &= ValidateBound(predicate.Lte, index, field + ".lte", errors);

        if (wellFormed && !IsSatisfiable(predicate))
        {
            errors.Add(new RoutingValidationError(
                RulePath(index, field),
                "The version bounds exclude every version, so the rule can never match."));
        }
    }

    private static bool ValidateBound(string? bound, int index, string field, List<RoutingValidationError> errors)
    {
        if (bound is null || VersionComparer.IsWellFormed(bound))
        {
            return true;
        }

        errors.Add(new RoutingValidationError(
            RulePath(index, field),
            FormattableString.Invariant(
                $"\"{bound}\" is not a version such as \"17.4\"; a bound is compared numerically, one dot-separated component at a time.")));

        return false;
    }

    /// <summary>
    /// Whether at least one version satisfies every bound. With <c>eq</c> set only that version can,
    /// so it decides on its own; otherwise the strictest lower bound has to sit below the strictest
    /// upper bound, or at it when both are inclusive.
    /// </summary>
    private static bool IsSatisfiable(VersionPredicate predicate)
    {
        if (predicate.Eq is { } eq)
        {
            return predicate.Matches(eq);
        }

        string? lower = predicate.Gte;
        bool lowerInclusive = true;

        if (predicate.Gt is { } gt && (lower is null || VersionComparer.Compare(gt, lower) >= 0))
        {
            lower = gt;
            lowerInclusive = false;
        }

        string? upper = predicate.Lte;
        bool upperInclusive = true;

        if (predicate.Lt is { } lt && (upper is null || VersionComparer.Compare(lt, upper) <= 0))
        {
            upper = lt;
            upperInclusive = false;
        }

        if (lower is null || upper is null)
        {
            return true;
        }

        int order = VersionComparer.Compare(lower, upper);

        return order < 0 || (order == 0 && lowerInclusive && upperInclusive);
    }

    private static bool IsOneOf(string value, string[] vocabulary)
    {
        foreach (string candidate in vocabulary)
        {
            if (string.Equals(candidate, value, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAsciiLetters(string value)
    {
        foreach (char c in value)
        {
            if (!char.IsAsciiLetter(c))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsAsciiLettersOrDigits(string value)
    {
        foreach (char c in value)
        {
            if (!char.IsAsciiLetterOrDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Every distinct name a mapping produces over the members of an enumeration, in member order.</summary>
    private static string[] NamesOf<TEnum>(Func<TEnum, string> name)
        where TEnum : struct, Enum
    {
        var names = new List<string>();

        foreach (TEnum member in Enum.GetValues<TEnum>())
        {
            string candidate = name(member);

            if (!names.Contains(candidate))
            {
                names.Add(candidate);
            }
        }

        return [.. names];
    }

    private static void ValidateAb(AbVariant[]? variants, int index, List<RoutingValidationError> errors)
    {
        if (variants is null || variants.Length == 0)
        {
            return;
        }

        var seenVariants = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int total = 0;

        for (int v = 0; v < variants.Length; v++)
        {
            AbVariant variant = variants[v];

            if (variant is null)
            {
                errors.Add(new RoutingValidationError(RulePath(index, FormattableString.Invariant($".when.ab[{v}]")), "The variant is null."));
                continue;
            }

            if (string.IsNullOrWhiteSpace(variant.Variant))
            {
                errors.Add(new RoutingValidationError(
                    RulePath(index, FormattableString.Invariant($".when.ab[{v}].variant")),
                    "The variant name is required; a simulation names the variant that was selected."));
            }
            else if (!seenVariants.Add(variant.Variant.Trim()))
            {
                errors.Add(new RoutingValidationError(
                    RulePath(index, FormattableString.Invariant($".when.ab[{v}].variant")),
                    FormattableString.Invariant($"Duplicate variant name \"{variant.Variant}\"; names must be unique within a rule.")));
            }

            if (variant.Percent is < 1 or > 100)
            {
                errors.Add(new RoutingValidationError(
                    RulePath(index, FormattableString.Invariant($".when.ab[{v}].percent")),
                    FormattableString.Invariant($"Percent must be between 1 and 100; {variant.Percent} was supplied.")));
            }
            else
            {
                total += variant.Percent;
            }
        }

        if (total > 100)
        {
            errors.Add(new RoutingValidationError(
                RulePath(index, ".when.ab"),
                FormattableString.Invariant($"The variant percentages sum to {total}; the sum must not exceed 100.")));
        }
    }

    private static void ValidateTimeWindow(TimeWindowPredicate? window, int index, List<RoutingValidationError> errors)
    {
        if (window is null)
        {
            return;
        }

        if (window.From is { } from && window.To is { } to && to <= from)
        {
            errors.Add(new RoutingValidationError(
                RulePath(index, ".when.time_window.to"),
                "The end of the window must be later than its start."));
        }

        if (window.HoursUtc is { } hours)
        {
            for (int h = 0; h < hours.Length; h++)
            {
                if (hours[h] is < 0 or > 23)
                {
                    errors.Add(new RoutingValidationError(
                        RulePath(index, FormattableString.Invariant($".when.time_window.hours_utc[{h}]")),
                        FormattableString.Invariant($"An hour must be between 0 and 23; {hours[h]} was supplied.")));
                }
            }
        }

        if (window.DaysOfWeekUtc is { } days)
        {
            for (int d = 0; d < days.Length; d++)
            {
                if (days[d] is < 0 or > 6)
                {
                    errors.Add(new RoutingValidationError(
                        RulePath(index, FormattableString.Invariant($".when.time_window.days_of_week_utc[{d}]")),
                        FormattableString.Invariant($"A day must be between 0 (Sunday) and 6 (Saturday); {days[d]} was supplied.")));
                }
            }
        }
    }

    private static string RulePath(int index, string suffix) =>
        string.Create(CultureInfo.InvariantCulture, $"rules[{index}]{suffix}");
}
