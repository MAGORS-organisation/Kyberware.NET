using System.Globalization;
using Kyberware.Domain.Primitives;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Rules;

/// <summary>
/// Checks a set of routing rules before it is sent (§3.3): the server's own validation, then advice
/// that never blocks.
/// </summary>
/// <remarks>
/// <para>
/// The mirror is <see cref="RoutingRuleValidator"/> itself, the code the server runs, so the CLI
/// refuses every broken action and condition value the server would refuse and with the same paths.
/// A three-letter ISO 3166-1 country code adds the two-letter code to use.
/// </para>
/// <para>
/// Advice points out valid condition values that can still surprise: surrounding white space, which
/// the edge ignores, and language subtags beyond the primary subtag.
/// </para>
/// </remarks>
internal static class RulesValidator
{
    /// <summary>The message for an empty list of link rules.</summary>
    public const string EmptyListMessage =
        "The list holds no rules. An empty list would reset the link to one web rule to its target URL; write that rule instead.";

    private const string CountryPrefix = "when.country[";

    /// <summary>Checks rules.</summary>
    /// <param name="rules">The rules.</param>
    /// <param name="lint">
    /// Which rules the advice looks at, by 0-based index; <see langword="null"/> for every rule.
    /// The server's own checks always cover every rule.
    /// </param>
    /// <param name="map">Where the rules are in their file, for line numbers; <see langword="null"/> when they come from no file.</param>
    /// <param name="allowEmpty">
    /// Whether an empty list is acceptable, as it is for a template (no rules); for a link it would
    /// reset the rules to one web rule, so it is refused.
    /// </param>
    /// <returns>
    /// The problems sorted by rule and position, <see cref="RuleProblemSource.Advice"/> entries
    /// included; empty when the rules can be sent as they are.
    /// </returns>
    public static IReadOnlyList<RuleProblem> Validate(
        IReadOnlyList<RoutingRule> rules, Func<int, bool>? lint, RulesSourceMap? map, bool allowEmpty = false)
    {
        ArgumentNullException.ThrowIfNull(rules);

        List<RuleProblem> problems = [];
        if (rules.Count == 0)
        {
            if (!allowEmpty)
            {
                problems.Add(At(map, RulesSchema.RulesKey, EmptyListMessage, RuleProblemSource.Shape));
            }

            return problems;
        }

        HashSet<string> invalidPaths = new(StringComparer.Ordinal);
        foreach (RoutingValidationError error in RoutingRuleValidator.Validate(rules))
        {
            invalidPaths.Add(error.Path);
            string message = CountrySuggestion(rules, error.Path) is { } alpha2
                ? error.Message + " Use " + alpha2 + "."
                : error.Message;
            problems.Add(At(map, error.Path, message, RuleProblemSource.Validator));
        }

        for (int i = 0; i < rules.Count; i++)
        {
            if (rules[i]?.When is { } when && (lint is null || lint(i)))
            {
                AdviceCondition(when, Path(i), map, invalidPaths, problems);
            }
        }

        return RuleProblemFormatter.Sort(problems);
    }

    /// <summary>Collects non-blocking advice on valid condition values.</summary>
    private static void AdviceCondition(
        RuleCondition when,
        string path,
        RulesSourceMap? map,
        HashSet<string> invalidPaths,
        List<RuleProblem> problems)
    {
        AdviceSpaces(when.Platform, path + ".platform", map, invalidPaths, problems);
        AdviceSpaces(when.Country, path + ".country", map, invalidPaths, problems);
        AdviceSpaces(when.Region, path + ".region", map, invalidPaths, problems);
        AdviceSpaces(when.Language, path + ".language", map, invalidPaths, problems);
        AdviceSpaces(when.Channel, path + ".channel", map, invalidPaths, problems);

        if (when.Language is { } languages)
        {
            for (int k = 0; k < languages.Length; k++)
            {
                string itemPath = Item(path + ".language", k);
                if (!invalidPaths.Contains(itemPath) && LanguageAdvice(languages[k]) is { } advice)
                {
                    problems.Add(At(map, itemPath, advice, RuleProblemSource.Advice));
                }
            }
        }
    }

    /// <summary>Advises on valid list entries that carry leading or trailing white space.</summary>
    private static void AdviceSpaces(
        string?[]? values,
        string path,
        RulesSourceMap? map,
        HashSet<string> invalidPaths,
        List<RuleProblem> problems)
    {
        if (values is null)
        {
            return;
        }

        for (int k = 0; k < values.Length; k++)
        {
            string itemPath = Item(path, k);
            string? value = values[k];
            if (!invalidPaths.Contains(itemPath)
                && !string.IsNullOrWhiteSpace(value)
                && !string.Equals(value, value.Trim(), StringComparison.Ordinal))
            {
                problems.Add(At(
                    map,
                    itemPath,
                    "\"" + value + "\" has spaces around it; the edge ignores them. Remove them.",
                    RuleProblemSource.Advice));
            }
        }
    }

    /// <summary>Finds the two-letter country code when a rejected country entry is a known alpha-3 code.</summary>
    private static string? CountrySuggestion(IReadOnlyList<RoutingRule> rules, string path)
    {
        if (!RuleProblemFormatter.TrySplitRulePath(path, out int ruleIndex, out string rest)
            || ruleIndex < 0
            || ruleIndex >= rules.Count
            || !rest.StartsWith(CountryPrefix, StringComparison.Ordinal)
            || !rest.EndsWith(']')
            || !int.TryParse(
                rest.AsSpan(CountryPrefix.Length, rest.Length - CountryPrefix.Length - 1),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out int itemIndex))
        {
            return null;
        }

        string[]? countries = rules[ruleIndex]?.When?.Country;
        if (countries is null || itemIndex < 0 || itemIndex >= countries.Length || string.IsNullOrWhiteSpace(countries[itemIndex]))
        {
            return null;
        }

        return CountryCodes.FromAlpha3(countries[itemIndex].Trim());
    }

    /// <summary>The advice for a valid language written with a subtag, such as <c>sk-SK</c>.</summary>
    /// <param name="value">The value, or <see langword="null"/>.</param>
    /// <returns>The advice, or <see langword="null"/>.</returns>
    private static string? LanguageAdvice(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || PrimarySubtag(value) is not { } primary)
        {
            return null;
        }

        string trimmed = value.Trim();
        if (trimmed.Length == primary.Length)
        {
            return null;
        }

        return "Only the language part counts: \"" + value + "\" matches every " + primary
            + " client. Write " + primary + ".";
    }

    /// <summary>The primary subtag of a language value, as the routing engine cuts it.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The primary subtag in lower case when it is 2 or 3 ASCII letters, else <see langword="null"/>.</returns>
    internal static string? PrimarySubtag(string value)
    {
        ReadOnlySpan<char> span = value.AsSpan().Trim();
        int separator = span.IndexOfAny('-', '_');
        ReadOnlySpan<char> primary = separator < 0 ? span : span[..separator];
        if (primary.Length is < 2 or > 3)
        {
            return null;
        }

        foreach (char c in primary)
        {
            if (!char.IsAsciiLetter(c))
            {
                return null;
            }
        }

        return primary.ToString().ToLowerInvariant();
    }

    /// <summary>Creates a problem with the position from the source map.</summary>
    /// <param name="map">The source map, or <see langword="null"/>.</param>
    /// <param name="path">The path.</param>
    /// <param name="message">The message.</param>
    /// <param name="source">The source.</param>
    /// <returns>The problem.</returns>
    internal static RuleProblem At(RulesSourceMap? map, string path, string message, RuleProblemSource source)
    {
        (int Line, int Column)? position = map?.Find(path);
        return new RuleProblem(path, message, position?.Line, position?.Column, source);
    }

    /// <summary>The path of a rule's condition.</summary>
    /// <param name="index">The 0-based rule index.</param>
    /// <returns><c>rules[index].when</c>.</returns>
    private static string Path(int index) => string.Create(CultureInfo.InvariantCulture, $"rules[{index}].when");

    /// <summary>The path of a list item.</summary>
    /// <param name="path">The path of the list.</param>
    /// <param name="index">The 0-based index.</param>
    /// <returns><c>path[index]</c>.</returns>
    private static string Item(string path, int index) => string.Create(CultureInfo.InvariantCulture, $"{path}[{index}]");
}
