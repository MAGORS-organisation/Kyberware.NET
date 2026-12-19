using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Abuse;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Commands.Abuse;
using Kyberware.Cli.Tests.Links;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Abuse;

public sealed class ReportLinksTests
{
    [Fact]
    public async Task Each_distinct_link_is_read_once_in_display_order()
    {
        using CliHarness cli = new();
        AbuseFixtures.AnswerLink(cli, quarantined: true);
        AbuseFixtures.AnswerLink(cli, AbuseFixtures.OtherLinkId, "winter");
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli, "status");
        AbuseReportDetailResponse[] reports = [Read(AbuseFixtures.C()), Read(AbuseFixtures.A()), Read(AbuseFixtures.B())];

        ReportLinkRead read = await ReportLinks.ReadAsync(context, api, reports, TestContext.Current.CancellationToken);

        Assert.Equal(
            ["/api/v1/links/" + AbuseFixtures.OtherLinkId, "/api/v1/links/" + AbuseFixtures.LinkId],
            cli.Requests.Select(request => request.Uri.AbsolutePath).ToArray());
        Assert.Equal(2, read.Links.Count);
        Assert.NotNull(read.Links[AbuseFixtures.LinkId].QuarantinedAt);
        Assert.False(read.Capped);
        Assert.False(read.Failed);
        Assert.Empty(ReportLinks.Notices(read));
    }

    [Fact]
    public async Task At_most_20_links_are_looked_up()
    {
        using CliHarness cli = new();
        string[] ids = Enumerable.Range(1, 21).Select(index => (7319422148110589953L + index).ToString(CultureInfo.InvariantCulture)).ToArray();
        foreach (string id in ids)
        {
            AbuseFixtures.AnswerLink(cli, id, "slug" + id[^2..]);
        }

        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli, "status");
        AbuseReportDetailResponse[] reports =
        [
            .. ids.Select((id, index) => Read(AbuseFixtures.Report(
                string.Create(CultureInfo.InvariantCulture, $"01a22be6-0000-7000-8000-{index:x12}"),
                linkId: id))),
        ];

        ReportLinkRead read = await ReportLinks.ReadAsync(context, api, reports, TestContext.Current.CancellationToken);

        Assert.Equal(ReportLinks.MaxLookups, cli.Requests.Count);
        Assert.DoesNotContain(cli.Requests, request => request.Uri.AbsolutePath.EndsWith(ids[20], StringComparison.Ordinal));
        Assert.True(read.Capped);
        Assert.False(read.Failed);
        Assert.Equal(["Only the first 20 links were looked up, so the other rows show link ids."], ReportLinks.Notices(read).ToArray());
    }

    [Fact]
    public async Task A_failed_lookup_leaves_the_link_out_and_says_so_with_verbose()
    {
        using CliHarness cli = new();
        AbuseFixtures.AnswerLink(cli);
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli, "status", "--verbose");
        AbuseReportDetailResponse[] reports = [Read(AbuseFixtures.A()), Read(AbuseFixtures.C())];

        ReportLinkRead read = await ReportLinks.ReadAsync(context, api, reports, TestContext.Current.CancellationToken);

        Assert.Equal([AbuseFixtures.LinkId], read.Links.Keys.ToArray());
        Assert.True(read.Failed);
        Assert.Contains("Could not read link " + AbuseFixtures.OtherLinkId + " (HTTP 404).", cli.StderrLines);
        Assert.Equal(["Some links could not be read, so those rows show link ids."], ReportLinks.Notices(read).ToArray());
    }

    [Fact]
    public void Both_notices_come_in_order()
    {
        ReportLinkRead read = new(new Dictionary<string, LinkResponse>(StringComparer.Ordinal), Capped: true, Failed: true);

        Assert.Equal(
            ["Only the first 20 links were looked up, so the other rows show link ids.", "Some links could not be read, so those rows show link ids."],
            ReportLinks.Notices(read).ToArray());
    }

    [Fact]
    public async Task A_401_on_a_lookup_ends_the_listing()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, "/api/v1/links/" + AbuseFixtures.LinkId, _ => AbuseFixtures.Status(HttpStatusCode.Unauthorized));
        (CliContext context, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli, "status");

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(
            () => ReportLinks.ReadAsync(context, api, [Read(AbuseFixtures.A())], TestContext.Current.CancellationToken));

        Assert.Equal(401, error.StatusCode);
    }

    private static AbuseReportDetailResponse Read(JsonObject report) => AbuseFixtures.Read(report);
}
