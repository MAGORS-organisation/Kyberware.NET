namespace Kyberware.Cli.Commands.Stats;

/// <summary>One step of the funnel table.</summary>
/// <param name="Step">The step: <c>Clicks</c>, <c>Installs</c>, <c>Attributed</c> or <c>Conversions</c>.</param>
/// <param name="Count">The count.</param>
/// <param name="Rate">The rate cell: a bar and, after the first step, the rate with its base.</param>
internal sealed record FunnelStep(string Step, long Count, string Rate);
