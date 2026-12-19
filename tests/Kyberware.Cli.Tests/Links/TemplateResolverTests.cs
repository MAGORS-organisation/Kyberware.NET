using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Http;
using Kyberware.Cli.Links;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Links;

public sealed class TemplateResolverTests
{
    private const string TemplatesPath = "/api/v1/links/templates";

    [Fact]
    public async Task A_name_matches_trimmed_and_ignoring_case()
    {
        using CliHarness cli = new();
        cli.Answer(
            HttpMethod.Get,
            TemplatesPath,
            HttpStatusCode.OK,
            LinkFixtures.Templates(
                LinkFixtures.TemplateObject("Winter", "0193a7c2-0000-7000-8000-00000000c002"),
                LinkFixtures.TemplateObject(" Autumn ")));
        TemplateResolver resolver = await CreateAsync(cli);

        LinkTemplateResponse template = await resolver.ResolveAsync("  autumn", TestContext.Current.CancellationToken);

        Assert.Equal(Guid.Parse(LinkFixtures.TemplateId), template.Id);
    }

    [Fact]
    public async Task An_id_reads_that_template()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Get, TemplatesPath + "/" + LinkFixtures.TemplateId, HttpStatusCode.OK, LinkFixtures.TemplateObject().ToJsonString());
        TemplateResolver resolver = await CreateAsync(cli);

        LinkTemplateResponse template = await resolver.ResolveAsync(LinkFixtures.TemplateId, TestContext.Current.CancellationToken);

        Assert.Equal("Autumn", template.Name);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, TemplatesPath));
    }

    [Fact]
    public async Task An_unknown_id_is_not_found()
    {
        using CliHarness cli = new();
        TemplateResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveAsync(LinkFixtures.TemplateId, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("There is no template with the id " + LinkFixtures.TemplateId + ".", error.Message);
    }

    [Fact]
    public async Task An_unknown_name_is_not_found()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Get, TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(LinkFixtures.TemplateObject()));
        TemplateResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveAsync("Spring", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("There is no template named \"Spring\".", error.Message);
        Assert.Equal("`kyberware links templates list` shows the templates.", error.Hint);
    }

    [Fact]
    public async Task With_200_templates_listed_an_older_one_needs_its_id()
    {
        using CliHarness cli = new();
        JsonObject[] templates = Enumerable.Range(1, TemplateResolver.ListLimit)
            .Select(index => LinkFixtures.TemplateObject(
                "Template " + index.ToString(CultureInfo.InvariantCulture),
                "0193a7c2-0000-7000-8000-" + index.ToString("D12", CultureInfo.InvariantCulture)))
            .ToArray();
        cli.Answer(HttpMethod.Get, TemplatesPath, HttpStatusCode.OK, LinkFixtures.Templates(templates));
        TemplateResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveAsync("Autumn", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal(
            "The server lists only the 200 newest templates, so an older one needs its id; `kyberware links templates list` shows the templates.",
            error.Hint);
    }

    [Fact]
    public async Task A_name_several_templates_share_is_ambiguous()
    {
        using CliHarness cli = new();
        cli.Answer(
            HttpMethod.Get,
            TemplatesPath,
            HttpStatusCode.OK,
            LinkFixtures.Templates(
                LinkFixtures.TemplateObject(),
                LinkFixtures.TemplateObject("autumn", "0193a7c2-0000-7000-8000-00000000c002")));
        TemplateResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveAsync("Autumn", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(
            "Several templates are named \"Autumn\": " + LinkFixtures.TemplateId + ", 0193a7c2-0000-7000-8000-00000000c002.",
            error.Message);
        Assert.Equal("Use the id.", error.Hint);
    }

    [Fact]
    public async Task With_retry_on_rate_limit_a_429_on_the_list_and_on_an_id_is_waited_out()
    {
        using CliHarness cli = new();
        AnswerRateLimited(cli, TemplatesPath, LinkFixtures.Templates(LinkFixtures.TemplateObject()));
        AnswerRateLimited(cli, TemplatesPath + "/" + LinkFixtures.TemplateId, LinkFixtures.TemplateObject().ToJsonString());
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        TemplateResolver resolver = new(api, retryOnRateLimit: true);

        LinkTemplateResponse byName = await resolver.ResolveAsync("Autumn", TestContext.Current.CancellationToken);
        LinkTemplateResponse byId = await resolver.ResolveAsync(LinkFixtures.TemplateId, TestContext.Current.CancellationToken);

        Assert.Equal(Guid.Parse(LinkFixtures.TemplateId), byName.Id);
        Assert.Equal(Guid.Parse(LinkFixtures.TemplateId), byId.Id);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Get, TemplatesPath).Count);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Get, TemplatesPath + "/" + LinkFixtures.TemplateId).Count);
        Assert.Equal([TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2)], cli.Delays);
    }

    [Fact]
    public async Task Without_retry_on_rate_limit_a_429_stands()
    {
        using CliHarness cli = new();
        AnswerRateLimited(cli, TemplatesPath, LinkFixtures.Templates(LinkFixtures.TemplateObject()));
        TemplateResolver resolver = await CreateAsync(cli);

        KyberwareApiException error = await Assert.ThrowsAsync<KyberwareApiException>(
            () => resolver.ResolveAsync("Autumn", TestContext.Current.CancellationToken));

        Assert.Equal(429, error.StatusCode);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, TemplatesPath));
        Assert.Empty(cli.Delays);
    }

    private static void AnswerRateLimited(CliHarness cli, string path, string json) =>
        cli.AnswerSequence(
            HttpMethod.Get,
            path,
            () => CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromSeconds(2)),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, json));

    private static async Task<TemplateResolver> CreateAsync(CliHarness cli)
    {
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        return new TemplateResolver(api);
    }
}
