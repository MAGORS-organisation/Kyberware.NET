using Kyberware.Cli.Commands.Links.Tools;

namespace Kyberware.Cli.Tests.Commands.Links.Tools;

public sealed class TraceParserTests
{
    [Fact]
    public void Every_sentence_of_the_server_becomes_its_row()
    {
        IReadOnlyList<TraceRow> rows = TraceParser.Parse(
        [
            "Rule 1 \"ios\" did not match: the client is android and the rule requires ios.",
            "Rule 2 \"android-sk\" matched: every condition held.",
            "Rule 3 \"default\" was not evaluated because rule 2 had already matched.",
        ]);

        Assert.Equal(
            new[]
            {
                new TraceRow(1, "ios", TraceRow.NoMatch, "the client is android and the rule requires ios"),
                new TraceRow(2, "android-sk", TraceRow.Matched, "every condition held"),
                new TraceRow(3, "default", TraceRow.Skipped, "rule 2 had already matched"),
            },
            rows);
    }

    [Fact]
    public void The_default_rule_matches_with_its_own_reason()
    {
        TraceRow row = Assert.Single(TraceParser.Parse(["Rule 4 \"default\" is the default rule, so it matches every client."]));

        Assert.Equal(new TraceRow(4, "default", TraceRow.Matched, "the default rule"), row);
    }

    [Fact]
    public void An_ab_sentence_is_added_to_the_reason_of_the_row_before_it()
    {
        IReadOnlyList<TraceRow> rows = TraceParser.Parse(
        [
            "Rule 1 \"split\" matched: every condition held.",
            "A/B variant \"B\" was selected for bucket 82.",
        ]);

        TraceRow row = Assert.Single(rows);
        Assert.Equal("every condition held; A/B variant B (bucket 82)", row.Reason);
    }

    [Fact]
    public void Other_sentences_are_notes_and_an_ab_sentence_without_a_row_is_one_too()
    {
        IReadOnlyList<TraceRow> rows = TraceParser.Parse(
        [
            "A/B variant \"B\" was selected for bucket 82.",
            "This link has no routing rules, so nothing can match and the link answers 404.",
            "Rule x \"broken\" matched: oddly.",
        ]);

        Assert.All(rows, row => Assert.Equal(TraceRow.Note, row.Result));
        Assert.All(rows, row => Assert.Null(row.RuleNumber));
        Assert.Equal("This link has no routing rules, so nothing can match and the link answers 404.", rows[1].Reason);
        Assert.Equal("Rule x \"broken\" matched: oddly.", rows[2].Reason);
    }

    [Fact]
    public void A_rule_id_with_quotes_and_a_reason_with_periods_are_kept()
    {
        TraceRow row = Assert.Single(TraceParser.Parse(
            ["Rule 2 \"a \"b\"\" did not match: the client language is sk and the rule requires en, de.at."]));

        Assert.Equal("a \"b\"", row.RuleId);
        Assert.Equal("the client language is sk and the rule requires en, de.at", row.Reason);
    }

    [Theory]
    [InlineData(TraceRow.Matched, "✓ matched")]
    [InlineData(TraceRow.NoMatch, "✗ no match")]
    [InlineData(TraceRow.Skipped, "· skipped")]
    [InlineData(TraceRow.Note, "·")]
    public void The_result_column_pairs_a_symbol_with_a_word(string result, string expected)
    {
        Assert.Equal(expected, new TraceRow(1, "a", result, "why").DescribeResult());
    }
}
