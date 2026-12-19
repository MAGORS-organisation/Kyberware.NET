using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Cli.Abuse;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Commands.Abuse;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Serialization;

namespace Kyberware.Cli.Tests.Abuse;

public sealed class AbuseDisplayTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n\t\r\n ")]
    public void An_absent_or_blank_text_has_no_excerpt(string? text) => Assert.Null(AbuseDisplay.Excerpt(text));

    [Fact]
    public void The_excerpt_is_the_first_non_blank_line_with_its_white_space_collapsed()
    {
        Assert.Equal("Fake bank login.", AbuseDisplay.Excerpt("  Fake \t bank\u00A0\u00A0login.  "));
        Assert.Equal("Second line…", AbuseDisplay.Excerpt("\n   \nSecond line\nthird line"));
        Assert.Equal("Only line", AbuseDisplay.Excerpt("\r\nOnly line\r\n  \r\n"));
        Assert.Equal(AbuseFixtures.ExcerptA, AbuseDisplay.Excerpt(AbuseFixtures.DetailsA));
    }

    [Fact]
    public void Forty_text_elements_are_kept_and_a_longer_line_is_cut()
    {
        string forty = new('a', 40);

        Assert.Equal(forty, AbuseDisplay.Excerpt(forty));
        Assert.Equal(forty + "…", AbuseDisplay.Excerpt(forty + "b"));
        Assert.Equal(forty + "…", AbuseDisplay.Excerpt(forty + "\nmore"));
        Assert.Equal(new string('a', 39) + "…", AbuseDisplay.Excerpt(new string('a', 39) + " b"));
    }

    [Fact]
    public void A_surrogate_pair_or_a_combining_mark_is_never_split()
    {
        string emoji = "\U0001F525";
        string line = new string('a', 39) + emoji + "tail";
        string combined = new string('a', 39) + "e\u0301" + "tail";

        Assert.Equal(new string('a', 39) + emoji + "…", AbuseDisplay.Excerpt(line));
        Assert.Equal(new string('a', 39) + "e\u0301…", AbuseDisplay.Excerpt(combined));
    }

    [Fact]
    public void Hidden_and_control_characters_are_marked()
    {
        Assert.Equal("evil\uFFFDtxt.exe", AbuseDisplay.Excerpt("evil\u202Etxt.exe"));
        Assert.Equal("\uFFFD[2J cleared \uFFFD", AbuseDisplay.Excerpt("\u001B[2J cleared \u0007"));
    }

    [Fact]
    public void Report_counts_are_singular_for_one()
    {
        Assert.Equal("1 report", AbuseDisplay.ReportCount(1));
        Assert.Equal("0 reports", AbuseDisplay.ReportCount(0));
        Assert.Equal("1,204 reports", AbuseDisplay.ReportCount(1204));
    }

    [Fact]
    public void A_looked_up_link_shows_its_short_link_and_whether_it_is_quarantined()
    {
        AbuseReportDetailResponse report = AbuseFixtures.Read(AbuseFixtures.A());
        LinkResponse plain = Link(quarantined: false);
        LinkResponse quarantined = Link(quarantined: true);

        Assert.Equal("go.example.com/autumn", AbuseDisplay.Link(report, Links(plain)));
        Assert.Equal("go.example.com/autumn (quarantined)", AbuseDisplay.Link(report, Links(quarantined)));
        Assert.Equal(AbuseFixtures.LinkId, AbuseDisplay.Link(report, new Dictionary<string, LinkResponse>(StringComparer.Ordinal)));
    }

    [Fact]
    public void A_workspace_is_named_by_its_slug_or_its_short_id()
    {
        Dictionary<Guid, string> slugs = new() { [Guid.Parse(AbuseFixtures.AcmeId)] = "acme" };

        Assert.Equal("acme", AbuseDisplay.Workspace(Guid.Parse(AbuseFixtures.AcmeId), slugs));
        Assert.Equal("7e8f9012", AbuseDisplay.Workspace(Guid.Parse(AbuseFixtures.DefaultWorkspaceId), slugs));
        Assert.Equal(AbuseFixtures.AcmeShort, AbuseDisplay.Workspace(Guid.Parse(AbuseFixtures.AcmeId), null));
    }

    [Fact]
    public void Truncation_warnings_follow_the_full_statuses_in_order()
    {
        ReportRead full = new([], ["new", "confirmed"], 200);
        ReportRead limited = new([], ["triaged"], 20);

        Assert.Equal(
            [
                "Only the oldest 200 new reports are shown: the server lists reports oldest first and cannot page further, so newer ones may be missing.",
                "Only the oldest 200 confirmed reports are shown: the server lists reports oldest first and cannot page further, so newer ones may be missing.",
            ],
            AbuseDisplay.TruncationWarnings(full).ToArray());
        Assert.Equal(
            ["Only the oldest 20 triaged reports are shown, so newer ones may be missing. Add a larger --limit, at most 200, to see more."],
            AbuseDisplay.TruncationWarnings(limited).ToArray());
        Assert.Empty(AbuseDisplay.TruncationWarnings(new ReportRead([], [], 200)));
    }

    [Fact]
    public void Csv_text_keeps_absent_and_empty_values()
    {
        Assert.Null(AbuseDisplay.CsvText(null));
        Assert.Equal(string.Empty, AbuseDisplay.CsvText(string.Empty));
    }

    [Fact]
    public void Csv_text_turns_line_breaks_into_line_feeds_and_tabs_into_spaces()
    {
        Assert.Equal("one\ntwo\nthree\nfour", AbuseDisplay.CsvText("one\r\ntwo\rthree\nfour"));
        Assert.Equal("a b", AbuseDisplay.CsvText("a\tb"));
    }

    [Fact]
    public void Csv_text_marks_control_characters_and_line_separators_but_keeps_format_characters()
    {
        Assert.Equal("\uFFFD[2J \uFFFD \uFFFD \uFFFD", AbuseDisplay.CsvText("\u001B[2J \u0007 \u0085 \u2028"));
        Assert.Equal("evil\u202Etxt", AbuseDisplay.CsvText("evil\u202Etxt"));
    }

    [Theory]
    [InlineData(AbuseFixtures.Hyperlink, AbuseFixtures.Hyperlink)]
    [InlineData("  +SUM(A1)", "  +SUM(A1)")]
    [InlineData("-2", "-2")]
    [InlineData("@cmd", "@cmd")]
    [InlineData("\t=cmd", " =cmd")]
    [InlineData("\tleading tab", " leading tab")]
    [InlineData("\r\n=cmd", "\n=cmd")]
    [InlineData("1+1=2", "1+1=2")]
    [InlineData("Plain text", "Plain text")]
    public void Csv_text_cleans_the_text_and_leaves_formulas_to_the_csv_writer(string text, string expected) =>
        Assert.Equal(expected, AbuseDisplay.CsvText(text));

    [Fact]
    public async Task The_abuse_csv_neutralizes_the_cleaned_texts_in_the_writer()
    {
        using CliHarness cli = new();
        await cli.SeedSignedInAsync();
        AbuseFixtures.AnswerReports(
            cli,
            AbuseFixtures.ReportsPath,
            AbuseFixtures.Report(AbuseFixtures.ReportA, details: "\t=cmd", resolutionNote: "\r\n=cmd"));

        int exit = await cli.RunAsync("abuse", "reports", "--output", "csv");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.EndsWith(",' =cmd,\"\n'=cmd\"\r\n", cli.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void The_example_ids_have_distinct_short_ids_although_two_share_their_head()
    {
        Assert.Equal(AbuseFixtures.ShortA, ShortId.Of(Guid.Parse(AbuseFixtures.ReportA)));
        Assert.Equal(AbuseFixtures.ShortB, ShortId.Of(Guid.Parse(AbuseFixtures.ReportB)));
        Assert.Equal(AbuseFixtures.ShortC, ShortId.Of(Guid.Parse(AbuseFixtures.ReportC)));
        Assert.StartsWith("01a22be6", AbuseFixtures.ReportA, StringComparison.Ordinal);
        Assert.StartsWith("01a22be6", AbuseFixtures.ReportB, StringComparison.Ordinal);
    }

    [Fact]
    public void Statuses_are_joined_with_and_before_the_last()
    {
        Assert.Equal("new", AbuseDisplay.JoinWithAnd(["new"]));
        Assert.Equal("new and resolved", AbuseDisplay.JoinWithAnd(["new", "resolved"]));
        Assert.Equal("new, triaged and resolved", AbuseDisplay.JoinWithAnd(["new", "triaged", "resolved"]));
    }

    private static LinkResponse Link(bool quarantined)
    {
        JsonObject link = LinkFixtures.LinkObject();
        if (quarantined)
        {
            link["quarantined_at"] = "2026-11-30T12:00:00+00:00";
        }

        return JsonSerializer.Deserialize<LinkResponse>(link.ToJsonString(), KyberwareJson.Default)!;
    }

    private static Dictionary<string, LinkResponse> Links(LinkResponse link) =>
        new(StringComparer.Ordinal) { [link.Id] = link };
}
