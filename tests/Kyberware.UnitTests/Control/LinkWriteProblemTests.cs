using Kyberware.Control.Features.Links;
using Kyberware.Domain.Contracts;

using Xunit;

namespace Kyberware.UnitTests.Control;

/// <summary>
/// Covers <see cref="LinkWriteProblem.ToBulkLine"/>: a bulk line has no <c>errors</c> member, so the field
/// messages a single-link problem document carries there have to reach the integrator through the detail.
/// </summary>
public sealed class LinkWriteProblemTests
{
    [Fact]
    public void ToBulkLine_RoutingRuleFieldErrors_AreFoldedIntoTheDetailInOrdinalOrder()
    {
        // Inserted out of order, the way nothing guarantees a dictionary enumerates them.
        LinkWriteOutcome outcome = LinkWriteOutcome.Failure(
            LinkWriteError.InvalidRoutingRules,
            "The routing rules are invalid.",
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["routing_rules[1].then.url"] = ["The url must be absolute, including the scheme and host."],
                ["routing_rules[0].when.region[0]"] = ["The region must be an ISO 3166-2 code.", "The region is listed twice."],
            });

        BulkLinkResult line = LinkWriteProblem.ToBulkLine("row-7", outcome);

        Assert.Equal("row-7", line.Ref);
        Assert.False(line.Ok);
        Assert.Equal(ProblemCodes.InvalidRoutingRules, line.Error);
        Assert.Equal(
            "The routing rules are invalid. "
            + "routing_rules[0].when.region[0]: The region must be an ISO 3166-2 code.; "
            + "routing_rules[0].when.region[0]: The region is listed twice.; "
            + "routing_rules[1].then.url: The url must be absolute, including the scheme and host.",
            line.Detail);
    }

    [Fact]
    public void ToBulkLine_MoreFieldErrorsThanTheCap_ListsTheFirstAndCountsTheRest()
    {
        string[] messages = [.. Enumerable.Range(1, LinkWriteProblem.MaxBulkFieldErrors + 2).Select(static i => $"Problem {i}.")];

        LinkWriteOutcome outcome = LinkWriteOutcome.Failure(
            LinkWriteError.InvalidRoutingRules,
            "The routing rules are invalid.",
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["routing_rules[0].then"] = messages,
            });

        string? detail = LinkWriteProblem.ToBulkLine(reference: null, outcome).Detail;

        Assert.NotNull(detail);
        Assert.StartsWith("The routing rules are invalid. routing_rules[0].then: Problem 1.; ", detail, StringComparison.Ordinal);
        Assert.Contains($"routing_rules[0].then: Problem {LinkWriteProblem.MaxBulkFieldErrors}.; and 2 more", detail, StringComparison.Ordinal);
        Assert.DoesNotContain($"Problem {LinkWriteProblem.MaxBulkFieldErrors + 1}.", detail, StringComparison.Ordinal);
        Assert.EndsWith("; and 2 more", detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ToBulkLine_WithoutFieldErrors_KeepsTheDetail()
    {
        LinkWriteOutcome outcome = LinkWriteOutcome.Failure(LinkWriteError.SlugTaken, "The slug is already in use.");

        BulkLinkResult line = LinkWriteProblem.ToBulkLine("row-1", outcome);

        Assert.Equal(ProblemCodes.SlugTaken, line.Error);
        Assert.Equal("The slug is already in use.", line.Detail);
    }
}
