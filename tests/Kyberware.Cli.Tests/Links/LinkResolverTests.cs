using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Http;
using Kyberware.Cli.Links;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Links;

public sealed class LinkResolverTests
{
    private const string LinksPath = "/api/v1/links";

    [Fact]
    public async Task An_id_is_read_directly()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Get, LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link());
        LinkResolver resolver = await CreateAsync(cli);

        ResolvedLink resolved = await ResolveAsync(resolver, " " + LinkFixtures.LinkId + " ", null);

        Assert.Equal(LinkFixtures.LinkId, resolved.Link.Id);
        Assert.Equal(LinkReferenceKind.Id, resolved.Kind);
        Assert.Equal(LinkFixtures.LinkId, resolved.Reference);
        Assert.False(resolved.DomainGiven);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, LinksPath));
        cli.AssertBearerOnEveryRequest();
    }

    [Fact]
    public async Task Digits_that_are_no_id_are_searched_as_a_slug()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject("2026")));
        LinkResolver resolver = await CreateAsync(cli);

        ResolvedLink resolved = await ResolveAsync(resolver, "2026", null);

        Assert.Equal("2026", resolved.Link.Slug);
        Assert.Equal(LinkReferenceKind.Slug, resolved.Kind);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, LinksPath + "/2026"));
    }

    [Fact]
    public async Task A_slug_is_found_by_exact_match_among_search_noise_with_archived_and_quarantined_links()
    {
        using CliHarness cli = new();
        cli.Answer(
            HttpMethod.Get,
            LinksPath,
            HttpStatusCode.OK,
            LinkFixtures.Page(
                LinkFixtures.LinkObject("autumn-2026", "1001"),
                LinkFixtures.LinkObject("autumnal", "1002"),
                LinkFixtures.LinkObject("autumn")));
        LinkResolver resolver = await CreateAsync(cli);

        ResolvedLink resolved = await ResolveAsync(resolver, "Autumn", null);

        Assert.Equal(LinkFixtures.LinkId, resolved.Link.Id);
        Assert.Equal(LinkReferenceKind.Slug, resolved.Kind);
        Assert.Equal("Autumn", resolved.Reference);
        Assert.Equal("search=autumn&include_quarantined=true&limit=200", LinkTestSupport.Query(Assert.Single(cli.RequestsTo(HttpMethod.Get, LinksPath))));
    }

    [Fact]
    public async Task Wildcard_hits_of_an_underscore_do_not_count()
    {
        using CliHarness cli = new();
        cli.Answer(
            HttpMethod.Get,
            LinksPath,
            HttpStatusCode.OK,
            LinkFixtures.Page(LinkFixtures.LinkObject("spring-sale", "1001"), LinkFixtures.LinkObject("springxsale", "1002")));
        LinkResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => ResolveAsync(resolver, "spring_sale", null));

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("There is no link with the slug spring_sale.", error.Message);
        Assert.Equal("`kyberware links list --search spring_sale` lists links whose slug or title contains it.", error.Hint);
    }

    [Fact]
    public async Task Every_page_is_read_and_a_slug_on_several_domains_is_ambiguous()
    {
        using CliHarness cli = new();
        cli.AnswerSequence(
            HttpMethod.Get,
            LinksPath,
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page([LinkFixtures.LinkObject()], "cursor-2")),
            () => CliHarness.JsonResponse(
                HttpStatusCode.OK,
                LinkFixtures.Page(LinkFixtures.LinkObject(id: LinkFixtures.OtherLinkId, host: LinkFixtures.OtherHost, domainId: LinkFixtures.OtherDomainId))));
        LinkResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => ResolveAsync(resolver, "autumn", null));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("The slug autumn exists on several domains: go.example.com, links.example.org.", error.Message);
        Assert.Equal(
            "Name the domain, for example `kyberware links get go.example.com/autumn`, or add --domain go.example.com.",
            error.Hint);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Get, LinksPath).Count);
    }

    [Fact]
    public async Task A_match_on_a_later_page_is_found()
    {
        using CliHarness cli = new();
        cli.AnswerSequence(
            HttpMethod.Get,
            LinksPath,
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page([LinkFixtures.LinkObject("autumnal", "1002")], "cursor-2")),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject())));
        LinkResolver resolver = await CreateAsync(cli);

        ResolvedLink resolved = await ResolveAsync(resolver, "autumn", null);

        Assert.Equal(LinkFixtures.LinkId, resolved.Link.Id);
        Assert.EndsWith("&cursor=cursor-2", LinkTestSupport.Query(cli.RequestsTo(HttpMethod.Get, LinksPath)[1]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_domain_option_narrows_the_search_and_stops_at_the_first_match()
    {
        using CliHarness cli = new();
        AnswerDomains(cli);
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page([LinkFixtures.LinkObject()], "cursor-2"));
        LinkResolver resolver = await CreateAsync(cli);

        ResolvedLink resolved = await ResolveAsync(resolver, "autumn", "GO.example.com");

        Assert.Equal(LinkReferenceKind.Slug, resolved.Kind);
        Assert.True(resolved.DomainGiven);
        Assert.Equal(
            "search=autumn&domain_id=" + LinkFixtures.DomainId + "&include_quarantined=true&limit=200",
            LinkTestSupport.Query(Assert.Single(cli.RequestsTo(HttpMethod.Get, LinksPath))));
    }

    [Fact]
    public async Task A_domain_id_is_used_without_reading_the_domains()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject()));
        LinkResolver resolver = await CreateAsync(cli);

        await ResolveAsync(resolver, "autumn", LinkFixtures.DomainId);

        Assert.Empty(cli.RequestsTo(HttpMethod.Get, "/api/v1/domains"));
        Assert.Contains("domain_id=" + LinkFixtures.DomainId, LinkTestSupport.Query(Assert.Single(cli.RequestsTo(HttpMethod.Get, LinksPath))), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_slug_missing_on_the_named_domain_names_the_domain()
    {
        using CliHarness cli = new();
        AnswerDomains(cli);
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page());
        LinkResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => ResolveAsync(resolver, "autumn", "go.example.com"));

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("There is no link with the slug autumn on go.example.com.", error.Message);
    }

    [Fact]
    public async Task Digits_that_match_nothing_name_both_readings()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page());
        LinkResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => ResolveAsync(resolver, "12345", null));

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("There is no link with the id or slug 12345.", error.Message);
    }

    [Theory]
    [InlineData("https://go.example.com/autumn?utm_source=x#top")]
    [InlineData("http://GO.example.com/autumn/")]
    [InlineData("go.example.com/autumn")]
    [InlineData("go.example.com:443/autumn")]
    public async Task A_short_url_is_found_on_its_domain(string reference)
    {
        using CliHarness cli = new();
        AnswerDomains(cli);
        cli.Answer(HttpMethod.Get, LinksPath, HttpStatusCode.OK, LinkFixtures.Page(LinkFixtures.LinkObject()));
        LinkResolver resolver = await CreateAsync(cli);

        ResolvedLink resolved = await ResolveAsync(resolver, reference, null);

        Assert.Equal(LinkFixtures.LinkId, resolved.Link.Id);
        Assert.Equal(LinkReferenceKind.ShortUrl, resolved.Kind);
        Assert.Equal(
            "search=autumn&domain_id=" + LinkFixtures.DomainId + "&include_quarantined=true&limit=200",
            LinkTestSupport.Query(Assert.Single(cli.RequestsTo(HttpMethod.Get, LinksPath))));
    }

    [Fact]
    public async Task A_short_url_on_an_unknown_host_is_not_found()
    {
        using CliHarness cli = new();
        AnswerDomains(cli);
        LinkResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => ResolveAsync(resolver, "other.example.net/autumn", null));

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("other.example.net is not a domain of this workspace.", error.Message);
        Assert.Equal("`kyberware domains list` shows the domains.", error.Hint);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, LinksPath));
    }

    [Fact]
    public async Task A_short_url_needs_the_domains_scope()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, "/api/v1/domains", _ => CliHarness.ProblemResponse(HttpStatusCode.Forbidden, "forbidden"));
        LinkResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => ResolveAsync(resolver, "go.example.com/autumn", null));

        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Equal("This API key lacks the domains:read scope, which the CLI needs to look up the link domain.", error.Message);
        Assert.Equal(
            "Name the domain by its id with --domain <id> (create, import), name the link by its slug or id, or use a key with domains:read.",
            error.Hint);
    }

    [Fact]
    public async Task A_short_url_and_another_domain_option_contradict_each_other()
    {
        using CliHarness cli = new();
        AnswerDomains(cli);
        LinkResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => ResolveAsync(resolver, "go.example.com/autumn", "links.example.org"));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("The short URL names go.example.com, but --domain names links.example.org.", error.Message);
        Assert.DoesNotContain(cli.Requests, request => request.Uri.AbsolutePath == LinksPath);
    }

    [Theory]
    [InlineData("not a slug!")]
    [InlineData("ab$c")]
    [InlineData("go.example.com/")]
    public async Task Text_that_is_no_reference_is_a_usage_error(string reference)
    {
        using CliHarness cli = new();
        AnswerDomains(cli);
        LinkResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => ResolveAsync(resolver, reference, null));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("\"" + reference + "\" is not a link id, slug or short URL.", error.Message);
    }

    [Fact]
    public async Task An_empty_reference_asks_for_the_link()
    {
        using CliHarness cli = new();
        LinkResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => ResolveAsync(resolver, "  ", null));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Name the link.", error.Message);
    }

    [Fact]
    public async Task The_search_gives_up_after_the_page_cap()
    {
        using CliHarness cli = new();
        int page = 0;
        cli.AnswerWith(HttpMethod.Get, LinksPath, _ =>
        {
            page++;
            JsonObject noise = LinkFixtures.LinkObject("autumnal", (5000 + page).ToString(System.Globalization.CultureInfo.InvariantCulture));
            return CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page([noise], "cursor-" + page.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        });
        LinkResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => ResolveAsync(resolver, "autumn", null));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Too many links match \"autumn\" to find it among them.", error.Message);
        Assert.Equal("Use the short URL or the id.", error.Hint);
        Assert.Equal(LinkResolver.MaxPages, cli.RequestsTo(HttpMethod.Get, LinksPath).Count);
    }

    [Theory]
    [InlineData("go.example.com/autumn", null)]
    [InlineData("autumn", LinkFixtures.LinkHost)]
    [InlineData("autumn", LinkFixtures.DomainId)]
    public async Task With_a_known_domain_the_search_reads_past_the_page_cap_to_the_match(string reference, string? domain)
    {
        const int matchPage = LinkResolver.MaxPages + 2;
        using CliHarness cli = new();
        AnswerDomains(cli);
        int page = 0;
        cli.AnswerWith(HttpMethod.Get, LinksPath, _ =>
        {
            page++;
            string cursor = "cursor-" + page.ToString(System.Globalization.CultureInfo.InvariantCulture);
            JsonObject item = page == matchPage
                ? LinkFixtures.LinkObject()
                : LinkFixtures.LinkObject("autumnal", (5000 + page).ToString(System.Globalization.CultureInfo.InvariantCulture));
            return CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Page([item], cursor));
        });
        LinkResolver resolver = await CreateAsync(cli);

        ResolvedLink resolved = await ResolveAsync(resolver, reference, domain);

        Assert.Equal(LinkFixtures.LinkId, resolved.Link.Id);
        Assert.Equal(matchPage, cli.RequestsTo(HttpMethod.Get, LinksPath).Count);
        Assert.All(
            cli.RequestsTo(HttpMethod.Get, LinksPath),
            request => Assert.Contains("domain_id=" + LinkFixtures.DomainId, LinkTestSupport.Query(request), StringComparison.Ordinal));
    }

    private static void AnswerDomains(CliHarness cli) =>
        cli.Answer(
            HttpMethod.Get,
            "/api/v1/domains",
            HttpStatusCode.OK,
            LinkFixtures.Domains(
                LinkFixtures.DomainObject(),
                LinkFixtures.DomainObject(LinkFixtures.OtherHost, LinkFixtures.OtherDomainId, isDefault: false)));

    [Fact]
    public async Task With_retry_on_rate_limit_a_429_on_the_id_is_waited_out()
    {
        using CliHarness cli = new();
        AnswerRateLimitedLink(cli);
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        LinkResolver resolver = new(api, new DomainResolver(api, retryOnRateLimit: true), retryOnRateLimit: true);

        ResolvedLink resolved = await ResolveAsync(resolver, LinkFixtures.LinkId, null);

        Assert.Equal(LinkFixtures.LinkId, resolved.Link.Id);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Get, LinkFixtures.LinkPath).Count);
        Assert.Equal([TimeSpan.FromSeconds(2)], cli.Delays);
    }

    [Fact]
    public async Task Without_retry_on_rate_limit_a_429_on_the_id_stands()
    {
        using CliHarness cli = new();
        AnswerRateLimitedLink(cli);
        LinkResolver resolver = await CreateAsync(cli);

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(
            () => ResolveAsync(resolver, LinkFixtures.LinkId, null));

        Assert.Equal(429, error.StatusCode);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, LinkFixtures.LinkPath));
        Assert.Empty(cli.Delays);
    }

    private static void AnswerRateLimitedLink(CliHarness cli) =>
        cli.AnswerSequence(
            HttpMethod.Get,
            LinkFixtures.LinkPath,
            () => CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromSeconds(2)),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Link()));

    private static async Task<LinkResolver> CreateAsync(CliHarness cli)
    {
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        return new LinkResolver(api, new DomainResolver(api));
    }

    private static Task<ResolvedLink> ResolveAsync(LinkResolver resolver, string reference, string? domain) =>
        resolver.ResolveAsync(reference, domain, TestContext.Current.CancellationToken);
}
