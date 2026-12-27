namespace Kyberware.Domain.Analytics;

/// <summary>The matches of one kind.</summary>
/// <remarks>
/// This report exists because commercial mobile measurement partners systematically blur the
/// line between a deterministic and a probabilistic match. Reporting the two separately, with
/// the average confidence attached, is a product feature rather than a diagnostic.
/// </remarks>
/// <param name="MatchType">How the control plane found the match, for example <c>install_referrer</c>.</param>
/// <param name="Count">The number of the matches.</param>
/// <param name="AverageConfidence">The mean confidence of these matches, with two decimal places. It is 1.00 for each
/// deterministic kind.</param>
public sealed record MatchTypeSummary(string MatchType, long Count, decimal AverageConfidence);
