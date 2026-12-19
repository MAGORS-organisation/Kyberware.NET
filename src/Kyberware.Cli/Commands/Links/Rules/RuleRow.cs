using System.Globalization;
using System.Text.Json;

using Kyberware.Cli.Output;
using Kyberware.Cli.Rules;
using Kyberware.Domain.Routing;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Commands.Links.Rules;

/// <summary>
/// One routing rule as a row of <c>kyberware links rules show</c>: its 1-based position and the rule,
/// with the columns of the table and of the CSV format.
/// </summary>
/// <param name="Position">The 1-based position of the rule; rules are checked in this order.</param>
/// <param name="Rule">The rule.</param>
/// <param name="OnlyRule">Whether the rule is the link's only rule, so a default rule matches everyone.</param>
internal sealed record RuleRow(int Position, RoutingRule Rule, bool OnlyRule)
{
    /// <summary>The table columns: <c>#</c> (right-aligned), <c>ID</c>, <c>When</c>, <c>Then</c>.</summary>
    public static IReadOnlyList<Column<RuleRow>> TableColumns { get; } =
    [
        new("#", row => row.Position.ToString(CultureInfo.InvariantCulture), AlignRight: true),
        new("ID", row => row.Rule.Id),
        new("When", row => RuleDescriber.DescribeCondition(row.Rule.When, row.OnlyRule)),
        new("Then", row => RuleDescriber.DescribeAction(row.Rule.Then)),
    ];

    /// <summary>
    /// The CSV columns: <c>position,id,when,action,url,store_url,deeplink_path,interstitial</c>, with the
    /// action and the interstitial mode in their wire spelling (<c>app_or_store</c>, <c>auto</c>).
    /// </summary>
    public static IReadOnlyList<Column<RuleRow>> CsvColumns { get; } =
    [
        new("position", row => row.Position.ToString(CultureInfo.InvariantCulture)),
        new("id", row => row.Rule.Id),
        new("when", row => RuleDescriber.DescribeCondition(row.Rule.When, row.OnlyRule)),
        new("action", row => WireName(row.Rule.Then.Action)),
        new("url", row => row.Rule.Then.Url),
        new("store_url", row => row.Rule.Then.StoreUrl),
        new("deeplink_path", row => row.Rule.Then.DeeplinkPath),
        new("interstitial", row => WireName(row.Rule.Then.Interstitial)),
    ];

    /// <summary>The rows of a rule set, numbered from 1.</summary>
    /// <param name="rules">The rules in evaluation order.</param>
    /// <returns>One row per rule.</returns>
    public static List<RuleRow> From(IReadOnlyList<RoutingRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        List<RuleRow> rows = new(rules.Count);
        for (int i = 0; i < rules.Count; i++)
        {
            rows.Add(new RuleRow(i + 1, rules[i], rules.Count == 1));
        }

        return rows;
    }

    /// <summary>The wire spelling of an enum value, as the API and <c>--json</c> write it.</summary>
    /// <typeparam name="TEnum">The enum type.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>For example <c>app_or_store</c>; an undefined value as its number.</returns>
    private static string WireName<TEnum>(TEnum value)
        where TEnum : struct, Enum
    {
        JsonElement element = JsonSerializer.SerializeToElement(value, KyberwareJson.Default);
        return element.ValueKind == JsonValueKind.String ? element.GetString() ?? string.Empty : element.GetRawText();
    }
}
