using System.Globalization;
using System.Text;
using Kyberware.Domain.Routing;

namespace Kyberware.Cli.Rules;

/// <summary>
/// Describes routing rules in short English (§3.4), for the <c>Routing</c> sections, the
/// <c>Routing</c> column of <c>links list</c> and the table of <c>links rules show</c>.
/// </summary>
/// <remarks>
/// Values are shown as they are stored; the output writer makes them safe for the terminal.
/// </remarks>
internal static class RuleDescriber
{
    /// <summary>Separates the parts of a description.</summary>
    private const string Separator = " · ";

    /// <summary>The short names of the days of the week, 0 = Sunday.</summary>
    private static readonly string[] DayNames = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"];

    /// <summary>
    /// Summarizes a rule set in a few words: <c>none</c>; the short action of a lone default rule
    /// (<c>web</c>, <c>app or store</c>, <c>store</c>, <c>app</c>, <c>blocked</c>); otherwise
    /// <c>3 rules: ios/android → app or store</c> for the first rule with a condition, labelled by its
    /// platforms or else its id.
    /// </summary>
    /// <param name="rules">The rules.</param>
    /// <returns>The summary.</returns>
    public static string Summary(IReadOnlyList<RoutingRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        if (rules.Count == 0)
        {
            return "none";
        }

        if (rules.Count == 1 && rules[0].When is null)
        {
            return ShortAction(rules[0].Then);
        }

        RoutingRule first = rules.FirstOrDefault(rule => rule.When is not null) ?? rules[0];
        string[] platforms = Present(first.When?.Platform);
        string label = platforms.Length > 0 ? string.Join('/', platforms) : first.Id;
        string count = rules.Count == 1
            ? "1 rule"
            : string.Create(CultureInfo.InvariantCulture, $"{rules.Count} rules");
        return count + ": " + label + " → " + ShortAction(first.Then);
    }

    /// <summary>Describes every rule on its own line: <c>1. platform ios → app or store https://…</c>.</summary>
    /// <param name="rules">The rules.</param>
    /// <returns>One line per rule, numbered from 1.</returns>
    /// <remarks>
    /// The server does not check the rules of a template, so another client can store a <c>null</c>
    /// entry or a rule without its action. Such an entry is described as <c>empty rule</c>, and a
    /// missing action as <c>no action</c>, instead of failing the command.
    /// </remarks>
    public static IReadOnlyList<string> Describe(IReadOnlyList<RoutingRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        List<string> lines = [];
        for (int i = 0; i < rules.Count; i++)
        {
            RoutingRule? rule = rules[i];
            string text = rule is null
                ? "empty rule"
                : DescribeCondition(rule.When, rules.Count == 1) + " → " + (rule.Then is null ? "no action" : DescribeAction(rule.Then));
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"{i + 1}. {text}"));
        }

        return lines;
    }

    /// <summary>
    /// Describes the <c>when</c> of a rule: its parts joined with <c> · </c>, for example
    /// <c>platform android · country SK, CZ</c>.
    /// </summary>
    /// <param name="when">The condition; <see langword="null"/> for the default rule.</param>
    /// <param name="onlyRule">Whether the rule is the only one, so the default rule matches everyone, not everyone else.</param>
    /// <returns>
    /// The description; <c>everyone else</c> (or <c>everyone</c>) for the default rule and
    /// <c>every client</c> for a condition with nothing in it.
    /// </returns>
    public static string DescribeCondition(RuleCondition? when, bool onlyRule = false)
    {
        if (when is null)
        {
            return onlyRule ? "everyone" : "everyone else";
        }

        List<string> parts = [];
        AddList(parts, "platform", when.Platform);
        AddList(parts, "country", when.Country);
        AddList(parts, "region", when.Region);
        AddList(parts, "language", when.Language);
        AddList(parts, "channel", when.Channel);
        AddVersion(parts, "OS version", when.OsVersion);
        AddVersion(parts, "app version", when.AppVersion);
        if (when.TimeWindow is { } window)
        {
            if (window.From is { } from)
            {
                parts.Add("from " + Utc(from));
            }

            if (window.To is { } to)
            {
                parts.Add("until " + Utc(to));
            }

            if (window.HoursUtc is { Length: > 0 } hours)
            {
                parts.Add("hours " + Runs(hours, 0, 23, null) + " UTC");
            }

            if (window.DaysOfWeekUtc is { Length: > 0 } days)
            {
                parts.Add("days " + Runs(days, 0, 6, DayNames) + " UTC");
            }
        }

        // A null variant can only come from a template, whose rules the server does not check.
        AbVariant[] variants = when.Ab is null ? [] : when.Ab.Where(variant => variant is not null).ToArray();
        if (variants.Length > 0)
        {
            parts.Add("A/B " + string.Join(
                ", ",
                variants.Select(variant => string.Create(CultureInfo.InvariantCulture, $"{variant.Variant} {variant.Percent}%"))));
        }

        // Only a later release knows such a condition. Without it here, the rule would look as if it matched more clients.
        AddList(parts, "unknown condition", when.Unknown?.Keys.ToArray());

        return parts.Count == 0 ? "every client" : string.Join(Separator, parts);
    }

    /// <summary>
    /// Describes the <c>then</c> of a rule: <c>web &lt;url&gt;</c>, <c>app or store &lt;store_url&gt;</c>
    /// (with <c> · interstitial always</c> or <c>never</c> when not automatic),
    /// <c>store &lt;store_url&gt;</c>, <c>app only</c> or <c>blocked</c>, followed by
    /// <c> · deep link &lt;path&gt;</c> when set.
    /// </summary>
    /// <param name="then">The action.</param>
    /// <returns>The description.</returns>
    public static string DescribeAction(RuleAction then)
    {
        ArgumentNullException.ThrowIfNull(then);

        StringBuilder builder = new();
        switch (then.Action)
        {
            case RoutingActionKind.Web:
                builder.Append("web");
                AppendValue(builder, then.Url);
                break;

            case RoutingActionKind.AppOrStore:
                builder.Append("app or store");
                AppendValue(builder, then.StoreUrl);
                if (then.Interstitial == InterstitialMode.Always)
                {
                    builder.Append(Separator).Append("interstitial always");
                }
                else if (then.Interstitial == InterstitialMode.Never)
                {
                    builder.Append(Separator).Append("interstitial never");
                }

                break;

            case RoutingActionKind.StoreOnly:
                builder.Append("store");
                AppendValue(builder, then.StoreUrl);
                break;

            case RoutingActionKind.AppOnly:
                builder.Append("app only");
                break;

            case RoutingActionKind.Block:
                builder.Append("blocked");
                break;

            default:
                builder.Append("unknown action");
                break;
        }

        if (!string.IsNullOrEmpty(then.DeeplinkPath))
        {
            builder.Append(Separator).Append("deep link ").Append(then.DeeplinkPath);
        }

        return builder.ToString();
    }

    /// <summary>The action in one or two words, for <see cref="Summary(IReadOnlyList{RoutingRule})"/>.</summary>
    /// <param name="then">The action.</param>
    /// <returns><c>web</c>, <c>app or store</c>, <c>store</c>, <c>app</c> or <c>blocked</c>.</returns>
    private static string ShortAction(RuleAction? then) => then?.Action switch
    {
        RoutingActionKind.Web => "web",
        RoutingActionKind.AppOrStore => "app or store",
        RoutingActionKind.StoreOnly => "store",
        RoutingActionKind.AppOnly => "app",
        RoutingActionKind.Block => "blocked",
        null => "none",
        _ => "unknown action",
    };

    /// <summary>Adds <c>&lt;label&gt; a, b</c> for a list with values.</summary>
    /// <param name="parts">The parts so far.</param>
    /// <param name="label">The label.</param>
    /// <param name="values">The list, or <see langword="null"/>.</param>
    private static void AddList(List<string> parts, string label, string[]? values)
    {
        string[] present = Present(values);
        if (present.Length > 0)
        {
            parts.Add(label + " " + string.Join(", ", present));
        }
    }

    /// <summary>Adds <c>&lt;label&gt; &gt;= 17, &lt; 18</c> for a predicate with bounds.</summary>
    /// <param name="parts">The parts so far.</param>
    /// <param name="label">The label.</param>
    /// <param name="predicate">The predicate, or <see langword="null"/>.</param>
    private static void AddVersion(List<string> parts, string label, VersionPredicate? predicate)
    {
        if (predicate is null)
        {
            return;
        }

        List<string> bounds = [];
        AddBound(bounds, "=", predicate.Eq);
        AddBound(bounds, ">", predicate.Gt);
        AddBound(bounds, ">=", predicate.Gte);
        AddBound(bounds, "<", predicate.Lt);
        AddBound(bounds, "<=", predicate.Lte);
        if (bounds.Count > 0)
        {
            parts.Add(label + " " + string.Join(", ", bounds));
        }
    }

    /// <summary>Adds <c>&lt;operator&gt; &lt;value&gt;</c> for a set bound.</summary>
    /// <param name="bounds">The bounds so far.</param>
    /// <param name="symbol">The operator.</param>
    /// <param name="value">The bound, or <see langword="null"/>.</param>
    private static void AddBound(List<string> bounds, string symbol, string? value)
    {
        if (value is not null)
        {
            bounds.Add(symbol + " " + value);
        }
    }

    /// <summary>Appends a space and a value when the value is set.</summary>
    /// <param name="builder">The builder.</param>
    /// <param name="value">The value, or <see langword="null"/>.</param>
    private static void AppendValue(StringBuilder builder, string? value)
    {
        if (!string.IsNullOrEmpty(value))
        {
            builder.Append(' ').Append(value);
        }
    }

    /// <summary>The values of a list without null entries.</summary>
    /// <param name="values">The list, or <see langword="null"/>.</param>
    /// <returns>The values.</returns>
    private static string[] Present(string[]? values) =>
        values is null ? [] : values.Where(value => value is not null).ToArray();

    /// <summary>An instant in UTC as <c>yyyy-MM-ddTHH:mm:ssZ</c>.</summary>
    /// <param name="value">The instant.</param>
    /// <returns>The text.</returns>
    private static string Utc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    /// Writes whole numbers sorted, without repeats, with runs of two or more as <c>a-b</c>:
    /// <c>9-17</c>, <c>8, 12, 18</c>, <c>Mon-Fri</c>.
    /// </summary>
    /// <param name="values">The numbers.</param>
    /// <param name="min">The smallest number that has a name or belongs in a run.</param>
    /// <param name="max">The largest such number.</param>
    /// <param name="names">The names of the numbers from <paramref name="min"/>, or <see langword="null"/> to write the numbers.</param>
    /// <returns>The text.</returns>
    private static string Runs(int[] values, int min, int max, string[]? names)
    {
        int[] sorted = values.Distinct().Order().ToArray();
        List<string> parts = [];
        int i = 0;
        while (i < sorted.Length)
        {
            int start = sorted[i];
            int end = start;
            if (start >= min && start <= max)
            {
                while (i + 1 < sorted.Length && sorted[i + 1] == end + 1 && sorted[i + 1] <= max)
                {
                    i++;
                    end = sorted[i];
                }
            }

            parts.Add(end > start ? Name(start, min, max, names) + "-" + Name(end, min, max, names) : Name(start, min, max, names));
            i++;
        }

        return string.Join(", ", parts);
    }

    /// <summary>The name of a number, or the number itself.</summary>
    /// <param name="value">The number.</param>
    /// <param name="min">The number of the first name.</param>
    /// <param name="max">The number of the last name.</param>
    /// <param name="names">The names, or <see langword="null"/>.</param>
    /// <returns>The text.</returns>
    private static string Name(int value, int min, int max, string[]? names) =>
        names is not null && value >= min && value <= max
            ? names[value - min]
            : value.ToString(CultureInfo.InvariantCulture);
}
