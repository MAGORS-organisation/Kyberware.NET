using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Commands.Stats;

/// <summary>One row of a ranked table: the summary's channels or a breakdown.</summary>
/// <param name="Label">The label of the value, safe for a terminal, for example <c>Instagram in-app</c>.</param>
/// <param name="Clicks">The clicks.</param>
/// <param name="Share">The share cell (<c>StatsFormat.ShareCell</c>): a bar and a percentage.</param>
/// <param name="Installs">The installs.</param>
/// <param name="Values">The summed conversion values, one amount for each currency; empty when there was none.</param>
internal sealed record ShareRow(string Label, long Clicks, string Share, long Installs, IReadOnlyList<CurrencyAmount> Values);
