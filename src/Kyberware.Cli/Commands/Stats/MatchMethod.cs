namespace Kyberware.Cli.Commands.Stats;

/// <summary>One matching method of the attribution quality table.</summary>
/// <param name="Method">The method's name (<c>StatsQuality.MethodName</c>), safe for a terminal.</param>
/// <param name="Installs">The installs matched this way.</param>
/// <param name="Confidence">The mean confidence of those matches.</param>
internal sealed record MatchMethod(string Method, long Installs, decimal Confidence);
