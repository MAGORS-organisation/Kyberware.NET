using Kyberware.Cli.Abuse;
using Kyberware.Cli.Tests.Commands.Abuse;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Abuse;

public sealed class QuarantineQuestionTests
{
    private const long LinkId = 7319422148110589953L;

    private const string Gone = "It answers 410 Gone to every visitor until it is released.";

    [Fact]
    public void Matches_name_the_workspace_the_count_and_the_reasons_in_the_order_of_their_oldest_report()
    {
        AbuseReportDetailResponse[] matches =
        [
            AbuseFixtures.Read(AbuseFixtures.A()),
            AbuseFixtures.Read(AbuseFixtures.Report(AbuseFixtures.TriagedId, "triaged", reason: "malware", createdAt: "2026-11-30T10:00:50+00:00")),
            AbuseFixtures.Read(AbuseFixtures.B()),
        ];

        Assert.Equal(
            "Quarantine link 7319422148110589953 of workspace acme (3 open reports: phishing, malware)? " + Gone,
            QuarantineQuestion.Text(LinkId, matches, partial: false, readFailed: false, "acme", release: false));
        Assert.Equal(
            "Release link 7319422148110589953 of workspace acme (3 open reports: phishing, malware) from quarantine? It answers visitors again.",
            QuarantineQuestion.Text(LinkId, matches, partial: false, readFailed: false, "acme", release: true));
    }

    [Fact]
    public void One_match_is_one_open_report_and_a_full_status_makes_it_at_least()
    {
        AbuseReportDetailResponse[] one = [AbuseFixtures.Read(AbuseFixtures.B())];

        Assert.Equal(
            "Quarantine link 7319422148110589953 of workspace 567890ab (1 open report: phishing)? " + Gone,
            QuarantineQuestion.Text(LinkId, one, partial: false, readFailed: false, AbuseFixtures.AcmeShort, release: false));
        Assert.Equal(
            "Quarantine link 7319422148110589953 of workspace acme (at least 1 open report: phishing)? " + Gone,
            QuarantineQuestion.Text(LinkId, one, partial: true, readFailed: false, "acme", release: false));
    }

    [Fact]
    public void Without_a_match_the_whole_queue_says_that_no_open_report_names_the_link()
    {
        Assert.Equal(
            "Quarantine link 7319422148110589953? " + Gone + " No open abuse report names this link.",
            QuarantineQuestion.Text(LinkId, [], partial: false, readFailed: false, null, release: false));
        Assert.Equal(
            "Release link 7319422148110589953 from quarantine? It answers visitors again. No open abuse report names this link.",
            QuarantineQuestion.Text(LinkId, [], partial: false, readFailed: false, null, release: true));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_full_status_or_a_failed_read_leaves_the_plain_question(bool partial, bool readFailed)
    {
        Assert.Equal(
            "Quarantine link 7319422148110589953? " + Gone,
            QuarantineQuestion.Text(LinkId, [], partial, readFailed, null, release: false));
        Assert.Equal(
            "Release link 7319422148110589953 from quarantine? It answers visitors again.",
            QuarantineQuestion.Text(LinkId, [], partial, readFailed, null, release: true));
    }

    [Fact]
    public void Hidden_characters_in_a_reason_are_marked()
    {
        AbuseReportDetailResponse[] matches = [AbuseFixtures.Read(AbuseFixtures.Report(reason: "spam\u202E"))];

        Assert.Equal(
            "Quarantine link 7319422148110589953 of workspace acme (1 open report: spam\uFFFD)? " + Gone,
            QuarantineQuestion.Text(LinkId, matches, partial: false, readFailed: false, "acme", release: false));
    }
}
