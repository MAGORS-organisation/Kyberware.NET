using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Domains;
using Kyberware.Cli.Http;
using Kyberware.Cli.Links;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Http;
using Kyberware.Cli.Tests.Links;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Links;

namespace Kyberware.Cli.Tests.Domains;

public sealed class DomainOperationsTests
{
    private const string DomainsPath = "/api/v1/domains";

    private const string ThirdHost = "third.example.net";

    private const string ThirdDomainId = "0193a7c2-0000-7000-8000-00000000d003";

    private const string OtherDomainPath = DomainsPath + "/" + LinkFixtures.OtherDomainId;

    private const string ThirdDomainPath = DomainsPath + "/" + ThirdDomainId;

    [Fact]
    public async Task The_first_domain_of_a_workspace_becomes_the_default_without_being_asked()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains());
        AnswerCreated(cli, isDefault: true);
        (DomainResolver domains, KyberwareApiClient api) = await CreateAsync(cli);

        DomainAddition added = await DomainOperations.AddAsync(
            api, domains, "  go.example.com  ", makeDefault: false, consentMode: null, defaultOg: null, TestContext.Current.CancellationToken);

        CapturedRequest post = Assert.Single(cli.RequestsTo(HttpMethod.Post, DomainsPath));
        Assert.Equal("""{"host":"go.example.com","is_default":true}""", post.Body);
        Assert.True(Guid.TryParseExact(post.Headers["Idempotency-Key"], "D", out _));
        Assert.True(added.MadeDefault);
        Assert.Equal(LinkFixtures.LinkHost, added.Domain.Host);
        Assert.Empty(added.Clearing.Cleared);
        Assert.Empty(added.Clearing.Failed);
        Assert.DoesNotContain(cli.Requests, request => request.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task A_further_domain_is_not_the_default_unless_asked()
    {
        using CliHarness cli = new();
        cli.Answer(
            HttpMethod.Get,
            DomainsPath,
            HttpStatusCode.OK,
            LinkFixtures.Domains(LinkFixtures.DomainObject(LinkFixtures.OtherHost, LinkFixtures.OtherDomainId)));
        AnswerCreated(cli, isDefault: false);
        (DomainResolver domains, KyberwareApiClient api) = await CreateAsync(cli);

        DomainAddition added = await DomainOperations.AddAsync(
            api, domains, "go.example.com", makeDefault: false, consentMode: null, defaultOg: null, TestContext.Current.CancellationToken);

        Assert.Equal("""{"host":"go.example.com","is_default":false}""", cli.RequestsTo(HttpMethod.Post, DomainsPath)[0].Body);
        Assert.False(added.MadeDefault);
        Assert.DoesNotContain(cli.Requests, request => request.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task A_new_default_clears_every_other_default_with_a_key_each()
    {
        using CliHarness cli = new();
        cli.Answer(
            HttpMethod.Get,
            DomainsPath,
            HttpStatusCode.OK,
            LinkFixtures.Domains(
                LinkFixtures.DomainObject(LinkFixtures.OtherHost, LinkFixtures.OtherDomainId, isDefault: true),
                LinkFixtures.DomainObject(ThirdHost, ThirdDomainId, isDefault: true),
                LinkFixtures.DomainObject("plain.example.net", "0193a7c2-0000-7000-8000-00000000d004", isDefault: false)));
        AnswerCreated(cli, isDefault: true);
        cli.Answer(HttpMethod.Patch, OtherDomainPath, HttpStatusCode.OK, LinkFixtures.DomainObject(LinkFixtures.OtherHost, LinkFixtures.OtherDomainId, isDefault: false).ToJsonString());
        cli.Answer(HttpMethod.Patch, ThirdDomainPath, HttpStatusCode.OK, LinkFixtures.DomainObject(ThirdHost, ThirdDomainId, isDefault: false).ToJsonString());
        (DomainResolver domains, KyberwareApiClient api) = await CreateAsync(cli);

        DomainAddition added = await DomainOperations.AddAsync(
            api, domains, "go.example.com", makeDefault: true, consentMode: null, defaultOg: null, TestContext.Current.CancellationToken);

        CapturedRequest post = Assert.Single(cli.RequestsTo(HttpMethod.Post, DomainsPath));
        CapturedRequest other = Assert.Single(cli.RequestsTo(HttpMethod.Patch, OtherDomainPath));
        CapturedRequest third = Assert.Single(cli.RequestsTo(HttpMethod.Patch, ThirdDomainPath));
        Assert.Equal(3, cli.Requests.Count(request => request.Method != HttpMethod.Get));
        Assert.Equal("""{"is_default":false}""", other.Body);
        Assert.Equal("""{"is_default":false}""", third.Body);
        string[] keys = [post.Headers["Idempotency-Key"], other.Headers["Idempotency-Key"], third.Headers["Idempotency-Key"]];
        Assert.Equal(3, keys.Distinct(StringComparer.Ordinal).Count());
        Assert.True(cli.Requests.IndexOf(post) < cli.Requests.IndexOf(other));
        Assert.True(added.MadeDefault);
        Assert.Equal([LinkFixtures.OtherHost, ThirdHost], added.Clearing.Cleared);
        Assert.Empty(added.Clearing.Failed);
    }

    [Fact]
    public async Task A_refused_clear_is_collected_and_the_others_still_run()
    {
        using CliHarness cli = new();
        cli.Answer(
            HttpMethod.Get,
            DomainsPath,
            HttpStatusCode.OK,
            LinkFixtures.Domains(
                LinkFixtures.DomainObject(LinkFixtures.OtherHost, LinkFixtures.OtherDomainId, isDefault: true),
                LinkFixtures.DomainObject(ThirdHost, ThirdDomainId, isDefault: true)));
        AnswerCreated(cli, isDefault: true);
        cli.AnswerWith(HttpMethod.Patch, OtherDomainPath, _ => CliHarness.ProblemResponse(HttpStatusCode.NotFound, "not-found"));
        cli.Answer(HttpMethod.Patch, ThirdDomainPath, HttpStatusCode.OK, LinkFixtures.DomainObject(ThirdHost, ThirdDomainId, isDefault: false).ToJsonString());
        (DomainResolver domains, KyberwareApiClient api) = await CreateAsync(cli);

        DomainAddition added = await DomainOperations.AddAsync(
            api, domains, "go.example.com", makeDefault: true, consentMode: null, defaultOg: null, TestContext.Current.CancellationToken);

        (string host, string message) = Assert.Single(added.Clearing.Failed);
        Assert.Equal(LinkFixtures.OtherHost, host);
        Assert.StartsWith("The requested object was not found", message, StringComparison.Ordinal);
        Assert.Equal([ThirdHost], added.Clearing.Cleared);
    }

    [Fact]
    public async Task Without_the_domain_list_nothing_is_made_default_or_cleared()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, DomainsPath, _ => CliHarness.ProblemResponse(HttpStatusCode.Forbidden, "forbidden"));
        AnswerCreated(cli, isDefault: false);
        (DomainResolver domains, KyberwareApiClient api) = await CreateAsync(cli);

        DomainAddition added = await DomainOperations.AddAsync(
            api, domains, "go.example.com", makeDefault: false, consentMode: null, defaultOg: null, TestContext.Current.CancellationToken);

        Assert.Equal("""{"host":"go.example.com","is_default":false}""", cli.RequestsTo(HttpMethod.Post, DomainsPath)[0].Body);
        Assert.False(added.MadeDefault);
        Assert.Same(DefaultClearing.None, added.Clearing);
    }

    [Fact]
    public async Task Without_the_domain_list_a_requested_default_is_sent_but_nothing_is_cleared()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, DomainsPath, _ => CliHarness.ProblemResponse(HttpStatusCode.Forbidden, "forbidden"));
        AnswerCreated(cli, isDefault: true);
        (DomainResolver domains, KyberwareApiClient api) = await CreateAsync(cli);

        DomainAddition added = await DomainOperations.AddAsync(
            api, domains, "go.example.com", makeDefault: true, consentMode: null, defaultOg: null, TestContext.Current.CancellationToken);

        Assert.Equal("""{"host":"go.example.com","is_default":true}""", cli.RequestsTo(HttpMethod.Post, DomainsPath)[0].Body);
        Assert.True(added.MadeDefault);
        Assert.Empty(added.Clearing.Cleared);
        Assert.DoesNotContain(cli.Requests, request => request.Method == HttpMethod.Patch);
    }

    [Fact]
    public async Task The_consent_mode_and_the_default_Open_Graph_values_are_sent()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains(LinkFixtures.DomainObject(LinkFixtures.OtherHost, LinkFixtures.OtherDomainId)));
        AnswerCreated(cli, isDefault: false);
        (DomainResolver domains, KyberwareApiClient api) = await CreateAsync(cli);
        OgMeta og = new() { Title = "Example", SiteName = "Example Shop" };

        await DomainOperations.AddAsync(
            api, domains, "go.example.com", makeDefault: false, consentMode: "aggregate_only", defaultOg: og, TestContext.Current.CancellationToken);

        Assert.Equal(
            """{"host":"go.example.com","is_default":false,"consent_mode_override":"aggregate_only","default_og":{"title":"Example","site_name":"Example Shop"}}""",
            cli.RequestsTo(HttpMethod.Post, DomainsPath)[0].Body);
    }

    [Fact]
    public async Task A_key_that_may_not_add_domains_gets_the_change_domains_message()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains());
        cli.AnswerWith(HttpMethod.Post, DomainsPath, _ => CliHarness.ProblemResponse(HttpStatusCode.Forbidden, "forbidden"));
        (DomainResolver domains, KyberwareApiClient api) = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(() => DomainOperations.AddAsync(
            api, domains, "go.example.com", makeDefault: false, consentMode: null, defaultOg: null, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Equal(
            "This API key may not change or check domains: that needs an admin or owner key with the domains:read and domains:write scopes.",
            error.Message);
        Assert.Equal("`kyberware whoami` shows the key in use.", error.Hint);
        Assert.IsType<KyberwareApiException>(error.InnerException);
    }

    [Fact]
    public async Task Another_refusal_of_the_new_domain_is_left_to_the_translator()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Get, DomainsPath, HttpStatusCode.OK, LinkFixtures.Domains());
        cli.AnswerWith(HttpMethod.Post, DomainsPath, _ => CliHarness.ProblemResponse(HttpStatusCode.Conflict, "domain-taken"));
        (DomainResolver domains, KyberwareApiClient api) = await CreateAsync(cli);

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(() => DomainOperations.AddAsync(
            api, domains, "go.example.com", makeDefault: false, consentMode: null, defaultOg: null, TestContext.Current.CancellationToken));

        Assert.Equal(409, error.StatusCode);
    }

    [Fact]
    public async Task Clearing_alone_patches_every_other_default_and_keeps_the_one_named()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Patch, OtherDomainPath, HttpStatusCode.OK, LinkFixtures.DomainObject(LinkFixtures.OtherHost, LinkFixtures.OtherDomainId, isDefault: false).ToJsonString());
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        DomainResponse[] list =
        [
            DomainTestData.Read<DomainResponse>(LinkFixtures.DomainObject(isDefault: true)),
            DomainTestData.Read<DomainResponse>(LinkFixtures.DomainObject(LinkFixtures.OtherHost, LinkFixtures.OtherDomainId, isDefault: true)),
            DomainTestData.Read<DomainResponse>(LinkFixtures.DomainObject(ThirdHost, ThirdDomainId, isDefault: false)),
        ];

        DefaultClearing clearing = await DomainOperations.ClearOtherDefaultsAsync(
            api, list, Guid.Parse(LinkFixtures.DomainId), TestContext.Current.CancellationToken);

        CapturedRequest patch = Assert.Single(cli.Requests);
        Assert.Equal(HttpMethod.Patch, patch.Method);
        Assert.Equal(OtherDomainPath, patch.Uri.AbsolutePath);
        Assert.Equal([LinkFixtures.OtherHost], clearing.Cleared);
    }

    private static void AnswerCreated(CliHarness cli, bool isDefault)
    {
        JsonObject created = LinkFixtures.DomainObject(isDefault: isDefault);
        cli.Answer(HttpMethod.Post, DomainsPath, HttpStatusCode.Created, created.ToJsonString());
    }

    private static async Task<(DomainResolver Domains, KyberwareApiClient Api)> CreateAsync(CliHarness cli)
    {
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        return (new DomainResolver(api), api);
    }
}
