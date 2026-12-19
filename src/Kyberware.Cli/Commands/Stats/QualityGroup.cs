namespace Kyberware.Cli.Commands.Stats;

/// <summary>One group of the attribution quality table.</summary>
/// <param name="Match">The group: <c>With certainty</c>, <c>Estimated</c> or <c>Not matched</c>.</param>
/// <param name="Installs">The installs of the group.</param>
/// <param name="Share">The share cell (<c>StatsFormat.ShareCell</c>).</param>
internal sealed record QualityGroup(string Match, long Installs, string Share);
