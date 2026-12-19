namespace Kyberware.Cli.Domains;

/// <summary>The counts of a verification run that <see cref="VerificationReport.Write"/> printed.</summary>
/// <param name="Ok">
/// Whether the run passed: the server reported it ok and no check failed (warnings are tolerated).
/// </param>
/// <param name="Failed">How many checks failed.</param>
/// <param name="Warnings">How many checks passed with a warning.</param>
/// <param name="Total">How many checks ran.</param>
internal sealed record VerificationSummary(bool Ok, int Failed, int Warnings, int Total);
