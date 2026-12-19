using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Links;

public sealed class DomainResolverTests
{
    private const string DomainsPath = "/api/v1/domains";

    private const string IdnHost = "xn--bcher-kva.example";

    private const string IdnDomainId = "0193a7c2-0000-7000-8000-00000000d003";

    [Theory]
    [InlineData("go.example.com")]
    [InlineData("GO.Example.COM")]
    [InlineData("go.example.com.")]
    [InlineData(" https://go.example.com/ ")]
    [InlineData("www.go.example.com")]
    [InlineData("https://WWW.go.example.com:443/autumn?x=1")]
    [InlineData(LinkFixtures.DomainId)]
    public async Task A_domain_is_found_by_host_in_any_spelling_or_by_id(string hostOrId)
    {
        using CliHarness cli = new();
        AnswerDomains(cli);
        DomainResolver resolver = await CreateAsync(cli);

        DomainResponse domain = await resolver.ResolveAsync(hostOrId, TestContext.Current.CancellationToken);

        Assert.Equal(LinkFixtures.LinkHost, domain.Host);
    }

    [Fact]
    public async Task An_internationalized_host_matches_its_punycode()
    {
        using CliHarness cli = new();
        AnswerDomains(cli);
        DomainResolver resolver = await CreateAsync(cli);

        DomainResponse domain = await resolver.ResolveAsync("BÜCHER.example.", TestContext.Current.CancellationToken);

        Assert.Equal(IdnHost, domain.Host);
    }

    [Fact]
    public async Task The_domain_list_is_read_once()
    {
        using CliHarness cli = new();
        AnswerDomains(cli);
        DomainResolver resolver = await CreateAsync(cli);

        await resolver.ResolveAsync("go.example.com", TestContext.Current.CancellationToken);
        await resolver.ResolveAsync(LinkFixtures.OtherHost, TestContext.Current.CancellationToken);
        await resolver.DefaultAsync(TestContext.Current.CancellationToken);

        Assert.Single(cli.RequestsTo(HttpMethod.Get, DomainsPath));
    }

    [Fact]
    public async Task An_unknown_host_or_id_is_not_found()
    {
        using CliHarness cli = new();
        AnswerDomains(cli);
        DomainResolver resolver = await CreateAsync(cli);

        CliException host = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveAsync("nope.example.net", TestContext.Current.CancellationToken));
        CliException id = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveAsync("0193a7c2-0000-7000-8000-0000000000ff", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.NotFound, host.ExitCode);
        Assert.Equal("nope.example.net is not a domain of this workspace.", host.Message);
        Assert.Equal("`kyberware domains list` shows the domains.", host.Hint);
        Assert.Equal("0193a7c2-0000-7000-8000-0000000000ff is not a domain of this workspace.", id.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task An_empty_reference_is_a_usage_error_without_a_request(string text)
    {
        using CliHarness cli = new();
        DomainResolver resolver = await CreateAsync(cli);

        CliException resolve = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveAsync(text, TestContext.Current.CancellationToken));
        CliException resolveId = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveIdAsync(text, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, resolve.ExitCode);
        Assert.Equal("Name the domain, for example go.example.com.", resolve.Message);
        Assert.Equal(ExitCodes.Usage, resolveId.ExitCode);
        Assert.Empty(cli.Requests);
    }

    [Theory]
    [InlineData("not a host")]
    [InlineData("go_example.com")]
    public async Task Text_that_is_not_a_host_is_not_a_domain(string text)
    {
        using CliHarness cli = new();
        AnswerDomains(cli);
        DomainResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveAsync(text, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal(text + " is not a domain of this workspace.", error.Message);
        Assert.Equal("`kyberware domains list` shows the domains.", error.Hint);
    }

    [Fact]
    public async Task A_key_typed_as_the_domain_is_not_repeated()
    {
        using CliHarness cli = new();
        AnswerDomains(cli);
        DomainResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveAsync(CliHarness.OtherApiKey, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("[redacted] is not a domain of this workspace.", error.Message);
        Assert.DoesNotContain(CliHarness.OtherSecretPart, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_id_is_used_without_a_request()
    {
        using CliHarness cli = new();
        DomainResolver resolver = await CreateAsync(cli);

        Guid id = await resolver.ResolveIdAsync(" " + LinkFixtures.DomainId + " ", TestContext.Current.CancellationToken);

        Assert.Equal(Guid.Parse(LinkFixtures.DomainId), id);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_host_is_turned_into_its_id_through_the_list()
    {
        using CliHarness cli = new();
        AnswerDomains(cli);
        DomainResolver resolver = await CreateAsync(cli);

        Guid id = await resolver.ResolveIdAsync(LinkFixtures.OtherHost, TestContext.Current.CancellationToken);

        Assert.Equal(Guid.Parse(LinkFixtures.OtherDomainId), id);
    }

    [Fact]
    public async Task The_list_needs_the_domains_scope()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, DomainsPath, _ => CliHarness.ProblemResponse(HttpStatusCode.Forbidden, "forbidden"));
        DomainResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => resolver.ListAsync(TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Equal("This API key lacks the domains:read scope, which the CLI needs to look up the link domain.", error.Message);
        Assert.IsType<KyberwareApiException>(error.InnerException);
    }

    [Fact]
    public async Task A_command_can_name_its_own_refusal()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, DomainsPath, _ => CliHarness.ProblemResponse(HttpStatusCode.Forbidden, "forbidden"));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        DomainResolver resolver = new(api, AccessDenied.ReadDomains);

        CliException list = await Assert.ThrowsAsync<CliException>(() => resolver.ListAsync(TestContext.Current.CancellationToken));
        CliException resolve = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveAsync(LinkFixtures.LinkHost, TestContext.Current.CancellationToken));

        foreach (CliException error in new[] { list, resolve })
        {
            Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
            Assert.Equal("This API key may not read domains: that needs a key with the domains:read scope.", error.Message);
            Assert.Equal("`kyberware whoami` shows the key in use.", error.Hint);
            Assert.IsType<KyberwareApiException>(error.InnerException);
        }

        Assert.Single(cli.RequestsTo(HttpMethod.Get, DomainsPath));
    }

    [Fact]
    public async Task The_list_for_choices_answers_null_on_a_refusal_and_asks_once()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, DomainsPath, _ => CliHarness.ProblemResponse(HttpStatusCode.Forbidden, "forbidden"));
        DomainResolver resolver = await CreateAsync(cli);

        IReadOnlyList<DomainResponse>? first = await resolver.TryListAsync(TestContext.Current.CancellationToken);
        IReadOnlyList<DomainResponse>? second = await resolver.TryListAsync(TestContext.Current.CancellationToken);
        CliException error = await Assert.ThrowsAsync<CliException>(() => resolver.ListAsync(TestContext.Current.CancellationToken));

        Assert.Null(first);
        Assert.Null(second);
        Assert.Equal("This API key lacks the domains:read scope, which the CLI needs to look up the link domain.", error.Message);
        Assert.IsType<KyberwareApiException>(error.InnerException);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, DomainsPath));
    }

    [Fact]
    public async Task The_list_for_choices_is_the_cached_list()
    {
        using CliHarness cli = new();
        AnswerDomains(cli);
        DomainResolver resolver = await CreateAsync(cli);

        IReadOnlyList<DomainResponse>? domains = await resolver.TryListAsync(TestContext.Current.CancellationToken);
        await resolver.ResolveAsync(LinkFixtures.LinkHost, TestContext.Current.CancellationToken);

        Assert.NotNull(domains);
        Assert.Equal([LinkFixtures.LinkHost, LinkFixtures.OtherHost, IdnHost], domains.Select(domain => domain.Host));
        Assert.Single(cli.RequestsTo(HttpMethod.Get, DomainsPath));
    }

    [Fact]
    public async Task One_domain_is_read_as_it_is_now_past_the_cached_list()
    {
        using CliHarness cli = new();
        AnswerDomains(cli);
        JsonObject current = LinkFixtures.DomainObject(LinkFixtures.OtherHost, LinkFixtures.OtherDomainId, isDefault: false);
        cli.Answer(HttpMethod.Get, DomainsPath + "/" + LinkFixtures.OtherDomainId, HttpStatusCode.OK, current.ToJsonString());
        DomainResolver resolver = await CreateAsync(cli);
        DomainResponse cached = await resolver.ResolveAsync(LinkFixtures.OtherHost, TestContext.Current.CancellationToken);

        DomainResponse first = await resolver.GetAsync(Guid.Parse(LinkFixtures.OtherDomainId), TestContext.Current.CancellationToken);
        DomainResponse second = await resolver.GetAsync(Guid.Parse(LinkFixtures.OtherDomainId), TestContext.Current.CancellationToken);

        Assert.False(cached.IsActive);
        Assert.True(first.IsActive);
        Assert.True(second.IsActive);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Get, DomainsPath + "/" + LinkFixtures.OtherDomainId).Count);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, DomainsPath));
    }

    [Fact]
    public async Task One_domain_that_is_gone_is_not_found()
    {
        using CliHarness cli = new();
        DomainResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => resolver.GetAsync(Guid.Parse(LinkFixtures.DomainId), TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("There is no domain with the id " + LinkFixtures.DomainId + ".", error.Message);
        Assert.Equal("`kyberware domains list` shows the domains.", error.Hint);
        Assert.IsType<KyberwareApiException>(error.InnerException);
    }

    [Fact]
    public async Task Reading_one_domain_without_the_scope_uses_the_refusal_of_the_command()
    {
        using CliHarness cli = new();
        cli.AnswerWith(
            HttpMethod.Get,
            DomainsPath + "/" + LinkFixtures.DomainId,
            _ => CliHarness.ProblemResponse(HttpStatusCode.Forbidden, "forbidden"));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        DomainResolver resolver = new(api, AccessDenied.ChangeDomains);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => resolver.GetAsync(Guid.Parse(LinkFixtures.DomainId), TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Equal(
            "This API key may not change or check domains: that needs an admin or owner key with the domains:read and domains:write scopes.",
            error.Message);
        Assert.IsType<KyberwareApiException>(error.InnerException);
    }

    [Fact]
    public async Task A_lookup_for_a_warning_answers_null_when_the_key_may_not_list_domains()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, DomainsPath, _ => CliHarness.ProblemResponse(HttpStatusCode.Forbidden, "forbidden"));
        DomainResolver resolver = await CreateAsync(cli);

        DomainResponse? first = await resolver.TryGetAsync(Guid.Parse(LinkFixtures.DomainId), TestContext.Current.CancellationToken);
        DomainResponse? second = await resolver.TryGetAsync(Guid.Parse(LinkFixtures.DomainId), TestContext.Current.CancellationToken);

        Assert.Null(first);
        Assert.Null(second);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, DomainsPath));
    }

    [Fact]
    public async Task A_lookup_for_a_warning_finds_a_known_domain_and_null_for_an_unknown_one()
    {
        using CliHarness cli = new();
        AnswerDomains(cli);
        DomainResolver resolver = await CreateAsync(cli);

        DomainResponse? known = await resolver.TryGetAsync(Guid.Parse(LinkFixtures.OtherDomainId), TestContext.Current.CancellationToken);
        DomainResponse? unknown = await resolver.TryGetAsync(Guid.NewGuid(), TestContext.Current.CancellationToken);

        Assert.Equal(LinkFixtures.OtherHost, known?.Host);
        Assert.Null(unknown);
    }

    [Fact]
    public async Task The_default_domain_is_the_one_marked_default()
    {
        using CliHarness cli = new();
        cli.Answer(
            HttpMethod.Get,
            DomainsPath,
            HttpStatusCode.OK,
            LinkFixtures.Domains(
                LinkFixtures.DomainObject(LinkFixtures.OtherHost, LinkFixtures.OtherDomainId, isDefault: false),
                LinkFixtures.DomainObject()));
        DomainResolver resolver = await CreateAsync(cli);

        DomainResponse domain = await resolver.DefaultAsync(TestContext.Current.CancellationToken);

        Assert.Equal(LinkFixtures.LinkHost, domain.Host);
    }

    [Fact]
    public async Task The_only_domain_is_the_default_even_when_not_marked()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains(LinkFixtures.DomainObject(isDefault: false)));
        DomainResolver resolver = await CreateAsync(cli);

        DomainResponse domain = await resolver.DefaultAsync(TestContext.Current.CancellationToken);

        Assert.Equal(LinkFixtures.LinkHost, domain.Host);
    }

    [Fact]
    public async Task Without_domains_no_link_can_be_created()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains());
        DomainResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => resolver.DefaultAsync(TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("This workspace has no domain yet, so a link cannot be created.", error.Message);
        Assert.Equal("Add one with `kyberware domains add <host>`.", error.Hint);
    }

    [Fact]
    public async Task Several_domains_without_a_default_need_a_choice()
    {
        using CliHarness cli = new();
        cli.Answer(
            HttpMethod.Get,
            DomainsPath,
            HttpStatusCode.OK,
            LinkFixtures.Domains(
                LinkFixtures.DomainObject(isDefault: false),
                LinkFixtures.DomainObject(LinkFixtures.OtherHost, LinkFixtures.OtherDomainId, isDefault: false)));
        DomainResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => resolver.DefaultAsync(TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("This workspace has several domains and none is the default: go.example.com, links.example.org.", error.Message);
        Assert.Equal("Choose one with --domain <host>.", error.Hint);
    }

    private static void AnswerDomains(CliHarness cli) =>
        cli.Answer(
            HttpMethod.Get,
            DomainsPath,
            HttpStatusCode.OK,
            LinkFixtures.Domains(
                LinkFixtures.DomainObject(),
                LinkFixtures.DomainObject(LinkFixtures.OtherHost, LinkFixtures.OtherDomainId, isDefault: false, isActive: false),
                LinkFixtures.DomainObject(IdnHost, IdnDomainId, isDefault: false)));

    [Fact]
    public async Task With_retry_on_rate_limit_a_429_on_the_list_and_on_one_domain_is_waited_out()
    {
        using CliHarness cli = new();
        string domainPath = DomainsPath + "/" + LinkFixtures.DomainId;
        AnswerRateLimited(cli, DomainsPath, LinkFixtures.Domains(LinkFixtures.DomainObject()));
        AnswerRateLimited(cli, domainPath, LinkFixtures.DomainObject().ToJsonString());
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        DomainResolver resolver = new(api, retryOnRateLimit: true);

        DomainResponse listed = await resolver.ResolveAsync(LinkFixtures.LinkHost, TestContext.Current.CancellationToken);
        DomainResponse read = await resolver.GetAsync(Guid.Parse(LinkFixtures.DomainId), TestContext.Current.CancellationToken);

        Assert.Equal(LinkFixtures.LinkHost, listed.Host);
        Assert.Equal(LinkFixtures.LinkHost, read.Host);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Get, DomainsPath).Count);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Get, domainPath).Count);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2)], cli.Delays);
    }

    [Fact]
    public async Task Without_retry_on_rate_limit_a_429_stands()
    {
        using CliHarness cli = new();
        AnswerRateLimited(cli, DomainsPath, LinkFixtures.Domains(LinkFixtures.DomainObject()));
        DomainResolver resolver = await CreateAsync(cli);

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(
            () => resolver.ResolveAsync(LinkFixtures.LinkHost, TestContext.Current.CancellationToken));

        Assert.Equal(429, error.StatusCode);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, DomainsPath));
        Assert.Empty(cli.Delays);
    }

    private static void AnswerRateLimited(CliHarness cli, string path, string json) =>
        cli.AnswerSequence(
            HttpMethod.Get,
            path,
            () => CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromSeconds(2)),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, json));

    private static async Task<DomainResolver> CreateAsync(CliHarness cli)
    {
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        return new DomainResolver(api);
    }
}
