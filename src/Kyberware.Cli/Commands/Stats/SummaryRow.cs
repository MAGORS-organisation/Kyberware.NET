namespace Kyberware.Cli.Commands.Stats;

/// <summary>One row of the table of <c>kyberware stats summary</c>, every cell as shown.</summary>
/// <param name="Label">The metric, for example <c>Clicks</c>.</param>
/// <param name="Total">The total of the period, for example <c>52,431</c>.</param>
/// <param name="Curve">The sparkline of the buckets; empty for the conversion rate.</param>
/// <param name="Change">The change against the comparison period, for example <c>▲ 12.4%</c>.</param>
internal sealed record SummaryRow(string Label, string Total, string Curve, string Change);
