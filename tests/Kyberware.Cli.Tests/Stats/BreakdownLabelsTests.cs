using System.Globalization;
using System.Net;

using Kyberware.Cli.Http;
using Kyberware.Cli.Stats;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Http;
using Kyberware.Cli.Tests.Links;
using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Tests.Stats;

public sealed class BreakdownLabelsTests
{
    private const string ThirdLinkId = "7319422148110589955";

    [Fact]
    public async Task A_link_is_named_by_its_short_link_and_a_deleted_one_keeps_its_id()
    {
        using CliHarness cli = new();
        cli.Answer(LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link());
        cli.Answer("/api/v1/links/" + LinkFixtures.OtherLinkId, HttpStatusCode.OK, LinkFixtures.Link("black-fri", LinkFixtures.OtherLinkId));
        KyberwareApiClient api = await ApiAsync(cli);

        BreakdownLabels labels = await BreakdownLabels.ReadAsync(
            api,
            StatsDimension.Link,
            [Row(LinkFixtures.LinkId), Row(LinkFixtures.OtherLinkId), Row(ThirdLinkId)],
            TestContext.Current.CancellationToken);

        Assert.Equal(LinkFixtures.ShortLink, labels.Of(LinkFixtures.LinkId));
        Assert.Equal("go.example.com/black-fri", labels.Of(LinkFixtures.OtherLinkId));
        Assert.Equal(ThirdLinkId, labels.Of(ThirdLinkId));
        Assert.Null(labels.Notice);
        Assert.Equal(3, cli.Requests.Count);
        Assert.All(cli.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
    }

    [Fact]
    public async Task A_refusal_stops_the_lookups_and_says_that_the_rows_show_ids()
    {
        using CliHarness cli = new();
        cli.Answer(LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link());
        cli.AnswerStatus("/api/v1/links/" + LinkFixtures.OtherLinkId, HttpStatusCode.Forbidden);
        KyberwareApiClient api = await ApiAsync(cli);

        BreakdownLabels labels = await BreakdownLabels.ReadAsync(
            api,
            StatsDimension.Link,
            [Row(LinkFixtures.LinkId), Row(LinkFixtures.OtherLinkId), Row(ThirdLinkId)],
            TestContext.Current.CancellationToken);

        Assert.Equal("The rows show link ids, because this key may not read links.", labels.Notice);
        Assert.Equal(LinkFixtures.ShortLink, labels.Of(LinkFixtures.LinkId));
        Assert.Equal(LinkFixtures.OtherLinkId, labels.Of(LinkFixtures.OtherLinkId));
        Assert.Equal(2, cli.Requests.Count);
    }

    [Fact]
    public async Task Any_other_failure_stops_the_lookups_and_says_that_some_names_could_not_be_read()
    {
        using CliHarness cli = new();
        cli.AnswerStatus(LinkFixtures.LinkPath, HttpStatusCode.InternalServerError);
        KyberwareApiClient api = await ApiAsync(cli);

        BreakdownLabels labels = await BreakdownLabels.ReadAsync(
            api,
            StatsDimension.Link,
            [Row(LinkFixtures.LinkId), Row(LinkFixtures.OtherLinkId)],
            TestContext.Current.CancellationToken);

        Assert.Equal("Some link names could not be read, so those rows show ids.", labels.Notice);
        Assert.Equal(LinkFixtures.LinkId, labels.Of(LinkFixtures.LinkId));
        Assert.Single(cli.Requests);
    }

    [Fact]
    public async Task A_server_that_cannot_be_reached_is_a_failure_too()
    {
        using CliHarness cli = new();
        cli.AnswerWith(
            HttpMethod.Get,
            LinkFixtures.LinkPath,
            _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "No connection."));
        KyberwareApiClient api = await ApiAsync(cli);

        BreakdownLabels labels = await BreakdownLabels.ReadAsync(api, StatsDimension.Link, [Row(LinkFixtures.LinkId)], TestContext.Current.CancellationToken);

        Assert.Equal("Some link names could not be read, so those rows show ids.", labels.Notice);
    }

    [Fact]
    public async Task At_most_25_links_are_looked_up_and_keys_that_are_not_ids_are_skipped()
    {
        using CliHarness cli = new();
        KyberwareApiClient api = await ApiAsync(cli);
        BreakdownRow[] rows =
        [
            Row("unknown"),
            Row("12a"),
            .. Enumerable.Range(0, 30).Select(i => Row((1000 + i).ToString(CultureInfo.InvariantCulture))),
        ];

        BreakdownLabels labels = await BreakdownLabels.ReadAsync(api, StatsDimension.Link, rows, TestContext.Current.CancellationToken);

        Assert.Equal(BreakdownLabels.MaxLinkLookups, cli.Requests.Count);
        Assert.Equal("/api/v1/links/1000", cli.Requests[0].Uri.AbsolutePath);
        Assert.Equal("/api/v1/links/1024", cli.Requests[^1].Uri.AbsolutePath);
        Assert.Null(labels.Notice);
        Assert.Equal("1029", labels.Of("1029"));
        Assert.Equal("unknown", labels.Of("unknown"));
    }

    [Fact]
    public async Task Templates_are_named_from_one_read_of_the_template_list()
    {
        using CliHarness cli = new();
        cli.Answer(
            StatsFixtures.TemplatesPath,
            HttpStatusCode.OK,
            LinkFixtures.Templates(LinkFixtures.TemplateObject(), LinkFixtures.TemplateObject("Black Friday", "0193a7c2-0000-7000-8000-00000000c002")));
        KyberwareApiClient api = await ApiAsync(cli);
        const string Unlisted = "0193a7c2-0000-7000-8000-00000000c999";

        BreakdownLabels labels = await BreakdownLabels.ReadAsync(
            api,
            StatsDimension.Template,
            [Row(LinkFixtures.TemplateId), Row("unknown"), Row(Unlisted)],
            TestContext.Current.CancellationToken);

        Assert.Equal("Autumn", labels.Of(LinkFixtures.TemplateId));
        Assert.Equal("Autumn", labels.Of(LinkFixtures.TemplateId.ToUpperInvariant()));
        Assert.Equal("no template", labels.Of("unknown"));
        Assert.Equal(Unlisted, labels.Of(Unlisted));
        Assert.Null(labels.Notice);
        CapturedRequest request = Assert.Single(cli.Requests);
        Assert.Equal(StatsFixtures.TemplatesPath, request.Uri.AbsolutePath);
    }

    [Fact]
    public async Task A_refused_template_list_says_that_the_rows_show_ids()
    {
        using CliHarness cli = new();
        cli.AnswerStatus(StatsFixtures.TemplatesPath, HttpStatusCode.Forbidden);
        KyberwareApiClient api = await ApiAsync(cli);

        BreakdownLabels labels = await BreakdownLabels.ReadAsync(api, StatsDimension.Template, [Row(LinkFixtures.TemplateId)], TestContext.Current.CancellationToken);

        Assert.Equal("The rows show template ids, because this key may not read templates.", labels.Notice);
        Assert.Equal(LinkFixtures.TemplateId, labels.Of(LinkFixtures.TemplateId));
        Assert.Equal("no template", labels.Of("unknown"));
    }

    [Fact]
    public async Task A_failed_template_list_says_that_some_names_could_not_be_read()
    {
        using CliHarness cli = new();
        cli.AnswerStatus(StatsFixtures.TemplatesPath, HttpStatusCode.ServiceUnavailable);
        KyberwareApiClient api = await ApiAsync(cli);

        BreakdownLabels labels = await BreakdownLabels.ReadAsync(api, StatsDimension.Template, [Row(LinkFixtures.TemplateId)], TestContext.Current.CancellationToken);

        Assert.Equal("Some template names could not be read, so those rows show ids.", labels.Notice);
    }

    [Fact]
    public async Task Other_dimensions_need_no_request()
    {
        using CliHarness cli = new();
        KyberwareApiClient api = await ApiAsync(cli);

        BreakdownLabels labels = await BreakdownLabels.ReadAsync(
            api,
            StatsDimension.Channel,
            [Row("in_app_ig"), Row("in_app_new")],
            TestContext.Current.CancellationToken);

        Assert.Equal("Instagram in-app", labels.Of("in_app_ig"));
        Assert.Equal("in_app_new", labels.Of("in_app_new"));
        Assert.Empty(cli.Requests);
        Assert.Equal("no A/B test", BreakdownLabels.Static(StatsDimension.AbBucket).Of("unknown"));
    }

    private static BreakdownRow Row(string key) => new(key, 10, 1) { Values = [] };

    private static async Task<KyberwareApiClient> ApiAsync(CliHarness cli) => (await LinkTestSupport.SignedInAsync(cli, "stats", "breakdown", "link")).Api;
}
