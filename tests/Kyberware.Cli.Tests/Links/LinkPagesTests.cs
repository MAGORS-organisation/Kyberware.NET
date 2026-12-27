using System.Net;

using Kyberware.Cli.Http;
using Kyberware.Cli.Links;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Http;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Links;

public sealed class LinkPagesTests
{
    private static readonly Guid DomainId = Guid.Parse(LinkFixtures.DomainId);
    private static readonly Guid TemplateId = Guid.Parse(LinkFixtures.TemplateId);

    [Fact]
    public async Task Every_filter_is_sent_in_order_and_resent_with_the_cursor()
    {
        using CliHarness cli = new();
        cli.AnswerSequence(
            HttpMethod.Get,
            "/api/v1/links",
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page([LinkFixtures.LinkObject()], "cursor-2")),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject("winter", LinkFixtures.OtherLinkId))));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        LinkQuery query = new()
        {
            Search = "autumn sale",
            Tags = ["q4", "sale"],
            DomainId = DomainId,
            CampaignId = TemplateId,
            IsActive = true,
            IncludeQuarantined = true,
        };

        List<PagedResponse<LinkResponse>> pages = await ReadAllAsync(api, query, () => 50);

        Assert.Equal(2, pages.Count);
        Assert.Equal("cursor-2", pages[0].NextCursor);
        Assert.Equal("winter", Assert.Single(pages[1].Items).Slug);
        List<CapturedRequest> requests = cli.RequestsTo(HttpMethod.Get, "/api/v1/links");
        string filters = "search=autumn%20sale&tags=q4%2Csale&domain_id=" + LinkFixtures.DomainId + "&campaign_id=" + LinkFixtures.TemplateId
            + "&is_active=true&include_quarantined=true&limit=50";
        Assert.Equal(filters, LinkTestSupport.Query(requests[0]));
        Assert.Equal(filters + "&cursor=cursor-2", LinkTestSupport.Query(requests[1]));
        cli.AssertBearerOnEveryRequest();
    }

    [Fact]
    public async Task Absent_filters_are_left_out()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Get, "/api/v1/links", HttpStatusCode.OK, LinkFixtures.Page());
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        await ReadAllAsync(api, new LinkQuery { IsActive = false }, () => 200);

        Assert.Equal("is_active=false&limit=200", LinkTestSupport.Query(Assert.Single(cli.RequestsTo(HttpMethod.Get, "/api/v1/links"))));
    }

    [Fact]
    public async Task Reading_stops_at_an_empty_page_even_with_a_cursor()
    {
        using CliHarness cli = new();
        cli.AnswerSequence(
            HttpMethod.Get,
            "/api/v1/links",
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page([LinkFixtures.LinkObject()], "cursor-2")),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page([], "cursor-3")),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject())));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        List<PagedResponse<LinkResponse>> pages = await ReadAllAsync(api, new LinkQuery(), () => 1);

        Assert.Equal(2, pages.Count);
        Assert.Empty(pages[1].Items);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Get, "/api/v1/links").Count);
    }

    [Fact]
    public async Task The_links_still_wanted_are_asked_before_every_page_and_clamped_to_a_page()
    {
        using CliHarness cli = new();
        cli.AnswerSequence(
            HttpMethod.Get,
            "/api/v1/links",
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page([LinkFixtures.LinkObject()], "cursor-2")),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page([LinkFixtures.LinkObject()], "cursor-3")),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject())));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        Queue<int> wanted = new([500, 7, 0]);

        await ReadAllAsync(api, new LinkQuery(), wanted.Dequeue);

        string[] limits = cli.RequestsTo(HttpMethod.Get, "/api/v1/links")
            .Select(request => LinkTestSupport.Query(request).Split('&')[0])
            .ToArray();
        Assert.Equal(new[] { "limit=200", "limit=7", "limit=1" }, limits);
    }

    [Fact]
    public async Task A_caller_stops_reading_by_leaving_the_loop()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Get, "/api/v1/links", HttpStatusCode.OK, LinkFixtures.Page([LinkFixtures.LinkObject()], "cursor-2"));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        await foreach (PagedResponse<LinkResponse> page in LinkPages.ReadAsync(api, new LinkQuery(), () => 1, TestContext.Current.CancellationToken))
        {
            Assert.Single(page.Items);
            break;
        }

        Assert.Single(cli.RequestsTo(HttpMethod.Get, "/api/v1/links"));
    }

    [Fact]
    public async Task A_rate_limit_is_waited_out_and_the_same_page_requested_again()
    {
        using CliHarness cli = new();
        cli.AnswerSequence(
            HttpMethod.Get,
            "/api/v1/links",
            () => CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromSeconds(2)),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject())));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);

        List<PagedResponse<LinkResponse>> pages = await ReadAllAsync(api, new LinkQuery { Search = "autumn" }, () => 50);

        Assert.Single(pages);
        List<CapturedRequest> requests = cli.RequestsTo(HttpMethod.Get, "/api/v1/links");
        Assert.Equal(2, requests.Count);
        Assert.Equal(requests[0].Uri, requests[1].Uri);
        Assert.Equal(new[] { TimeSpan.FromSeconds(2) }, cli.Delays);
    }

    private static async Task<List<PagedResponse<LinkResponse>>> ReadAllAsync(KyberwareApiClient api, LinkQuery query, Func<int> wanted)
    {
        List<PagedResponse<LinkResponse>> pages = [];
        await foreach (PagedResponse<LinkResponse> page in LinkPages.ReadAsync(api, query, wanted, TestContext.Current.CancellationToken))
        {
            pages.Add(page);
        }

        return pages;
    }
}
