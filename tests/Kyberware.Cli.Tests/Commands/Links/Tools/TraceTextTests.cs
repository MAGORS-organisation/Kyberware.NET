using Kyberware.Cli.Commands.Links.Tools;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

public sealed class TraceTextTests
{
    [Theory]
    [InlineData(SimulationResults.Matched, "✓ matched")]
    [InlineData(SimulationResults.NotMatched, "✗ not matched")]
    [InlineData(SimulationResults.NotEvaluated, "· not evaluated")]
    [InlineData("postponed", "postponed")] // A newer server can have more results.
    public void The_result_column_pairs_a_symbol_with_its_words(string result, string expected) =>
        Assert.Equal(expected, TraceText.Result(Step(result, "why")));

    [Theory]
    [InlineData(SimulationReasons.ConditionsMet, "Each condition holds.")]
    [InlineData(SimulationReasons.DefaultRule, "The default rule matches each client.")]
    [InlineData(SimulationReasons.NoAction, "The rule has no action.")]
    [InlineData(SimulationReasons.EarlierRuleMatched, "An earlier rule matched.")]
    [InlineData("platform", "platform")]
    [InlineData("weather", "weather")]
    public void A_reason_without_a_sentence_of_the_server_gets_one_when_it_is_known(string reason, string expected) =>
        Assert.Equal(expected, TraceText.Reason(Step(SimulationResults.Matched, reason)));

    [Fact]
    public void The_sentence_of_the_server_comes_first()
    {
        const string Detail = "The client is android and the rule requires ios.";

        Assert.Equal(Detail, TraceText.Reason(Step(SimulationResults.NotMatched, "platform") with { Detail = Detail }));
    }

    private static SimulationStep Step(string result, string reason) =>
        new() { RuleNumber = 1, RuleId = "ios", Result = result, Reason = reason };
}
