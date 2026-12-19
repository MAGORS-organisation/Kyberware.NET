using System.CommandLine.Completions;
using System.Globalization;
using System.Net;

using Kyberware.Cli.Analytics;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Infrastructure;
using Kyberware.Cli.Tests.Links;

namespace Kyberware.Cli.Tests.Analytics;

public sealed class AnalyticsOptionsTests
{
    private const string TemplatesPath = "/api/v1/links/templates";

    [Fact]
    public void The_filters_are_read_and_checked_without_a_server_or_a_profile()
    {
        AnalyticsOptions options = new(window: true, filters: true);

        AnalyticsFilterInput input = options.ReadFilterInput(Parse(
            options,
            "--link",
            " autumn ",
            "--domain",
            "go.example.com",
            "--template",
            "Autumn sale",
            "--country",
            "sk",
            "--platform",
            "IOS",
            "--include-bots"));

        Assert.Equal(new AnalyticsFilterInput("autumn", "go.example.com", "Autumn sale", "SK", "ios", IncludeBots: true), input);
    }

    [Fact]
    public void No_filter_given_is_no_filter()
    {
        AnalyticsOptions options = new(window: true, filters: true);

        Assert.Equal(AnalyticsFilterInput.None, options.ReadFilterInput(Parse(options)));
    }

    [Theory]
    [InlineData("sk", "SK")]
    [InlineData(" Sk ", "SK")]
    [InlineData("XK", "XK")]
    [InlineData("zz", "ZZ")]
    [InlineData("svk", "SK")]
    [InlineData("CZE", "CZ")]
    public void A_country_is_two_letters_or_a_known_three_letter_code(string typed, string expected)
    {
        AnalyticsOptions options = new(window: true, filters: true);

        Assert.Equal(expected, options.ReadFilterInput(Parse(options, "--country", typed)).Country);
    }

    [Theory]
    [InlineData("xyz", "\"xyz\" is not a country code. Use an ISO code such as SK.")]
    [InlineData("S", "\"S\" is not a country code. Use an ISO code such as SK.")]
    [InlineData("Slovakia", "\"Slovakia\" is not a country code. Use an ISO code such as SK.")]
    [InlineData("12", "\"12\" is not a country code. Use an ISO code such as SK.")]
    [InlineData("", "\"\" is not a country code. Use an ISO code such as SK.")]
    public void Anything_else_is_not_a_country_code(string typed, string message)
    {
        AnalyticsOptions options = new(window: true, filters: true);

        CliException error = Assert.Throws<CliException>(() => options.ReadFilterInput(Parse(options, "--country", typed)));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal(message, error.Message);
    }

    [Fact]
    public void A_key_typed_as_a_country_is_not_repeated()
    {
        AnalyticsOptions options = new(window: true, filters: true);

        CliException error = Assert.Throws<CliException>(() => options.ReadFilterInput(Parse(options, "--country", CliHarness.ApiKey)));

        Assert.DoesNotContain(CliHarness.SecretPart, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ios", "ios", false)]
    [InlineData("Android", "android", false)]
    [InlineData(" desktop ", "desktop", false)]
    [InlineData("OTHER", "other", false)]
    [InlineData("unknown", "unknown", false)]
    [InlineData("bot", "bot", true)]
    public void A_platform_is_one_of_the_server_platforms_and_bot_includes_bots(string typed, string expected, bool includeBots)
    {
        AnalyticsOptions options = new(window: true, filters: true);

        AnalyticsFilterInput input = options.ReadFilterInput(Parse(options, "--platform", typed));

        Assert.Equal(expected, input.Platform);
        Assert.Equal(includeBots, input.IncludeBots);
    }

    [Fact]
    public void Anything_else_is_not_a_platform()
    {
        AnalyticsOptions options = new(window: true, filters: true);

        CliException error = Assert.Throws<CliException>(() => options.ReadFilterInput(Parse(options, "--platform", "web")));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("\"web\" is not a platform. Use ios, android, desktop, other, bot or unknown.", error.Message);
    }

    [Fact]
    public void A_domain_needs_a_link()
    {
        AnalyticsOptions options = new(window: true, filters: true);

        CliException error = Assert.Throws<CliException>(() => options.ReadFilterInput(Parse(options, "--domain", "go.example.com")));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("--domain names the domain of --link, so give --link too.", error.Message);
    }

    [Fact]
    public void A_blank_link_or_template_is_refused_before_any_lookup()
    {
        AnalyticsOptions options = new(window: true, filters: true);

        CliException link = Assert.Throws<CliException>(() => options.ReadFilterInput(Parse(options, "--link", " ")));
        CliException template = Assert.Throws<CliException>(() => options.ReadFilterInput(Parse(options, "--template", "")));

        Assert.Equal(ExitCodes.Usage, link.ExitCode);
        Assert.Equal("Name the link.", link.Message);
        Assert.Equal(ExitCodes.Usage, template.ExitCode);
        Assert.Equal("Name the template.", template.Message);
    }

    [Fact]
    public void The_checks_run_in_the_order_of_the_help()
    {
        AnalyticsOptions options = new(window: true, filters: true);

        CliException error = Assert.Throws<CliException>(
            () => options.ReadFilterInput(Parse(options, "--platform", "web", "--country", "xyz", "--domain", "go.example.com")));

        Assert.Equal("--domain names the domain of --link, so give --link too.", error.Message);

        CliException country = Assert.Throws<CliException>(
            () => options.ReadFilterInput(Parse(options, "--platform", "web", "--country", "xyz")));

        Assert.StartsWith("\"xyz\" is not a country code.", country.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_options_are_added_in_the_order_of_the_help()
    {
        RootCommand all = new();
        new AnalyticsOptions(window: true, filters: true).AddTo(all);
        RootCommand filters = new();
        new AnalyticsOptions(window: false, filters: true).AddTo(filters);
        RootCommand window = new();
        new AnalyticsOptions(window: true, filters: false).AddTo(window);

        Assert.Equal(
            ["--from", "--to", "--last", "--link", "--domain", "--template", "--country", "--platform", "--include-bots"],
            OwnOptions(all));
        Assert.Equal(["--link", "--domain", "--template", "--country", "--platform", "--include-bots"], OwnOptions(filters));
        Assert.Equal(["--from", "--to", "--last"], OwnOptions(window));
    }

    [Fact]
    public void Without_click_filters_there_is_no_country_and_no_include_bots()
    {
        AnalyticsOptions options = new(window: true, filters: true, clickFilters: false);
        RootCommand root = new();
        options.AddTo(root);

        Assert.Equal(["--from", "--to", "--last", "--link", "--domain", "--template", "--platform"], OwnOptions(root));
        Assert.NotEmpty(root.Parse(["--country", "SK"]).Errors);

        AnalyticsFilterInput input = options.ReadFilterInput(root.Parse(["--platform", "bot"]));

        Assert.Null(input.Country);
        Assert.Equal("bot", input.Platform);
        Assert.True(input.IncludeBots);
    }

    [Fact]
    public void Help_shows_the_value_names_and_the_texts()
    {
        AnalyticsOptions options = new(window: true, filters: true);
        RootCommand root = new();
        options.AddTo(root);
        using StringWriter help = new(CultureInfo.InvariantCulture);

        _ = root.Parse(["--help"]).Invoke(new InvocationConfiguration { Output = help });

        string text = help.ToString();
        Assert.Contains("--from <time>", text, StringComparison.Ordinal);
        Assert.Contains("--to <time>", text, StringComparison.Ordinal);
        Assert.Contains("--last <duration>", text, StringComparison.Ordinal);
        Assert.Contains("--link <link>", text, StringComparison.Ordinal);
        Assert.Contains("--domain <host|id>", text, StringComparison.Ordinal);
        Assert.Contains("--template <template>", text, StringComparison.Ordinal);
        Assert.Contains("--country <code>", text, StringComparison.Ordinal);
        Assert.Contains("--platform <platform>", text, StringComparison.Ordinal);
        Assert.Contains("--include-bots", text, StringComparison.Ordinal);
        Assert.DoesNotContain("<ios|", text, StringComparison.Ordinal);

        Assert.Equal(
            "Start of the period: a date or an ISO 8601 time, for example 2026-11-01. Default: 30 days before the end.",
            options.From.Description);
        Assert.Equal("End of the period: a date includes that whole day. Default: now.", options.To.Description);
        Assert.Equal("Length of the period that ends at --to, for example 24h, 7d or 90d. Default: 30d.", options.Last.Description);
        Assert.Equal("Count only this link: its slug, short URL or id.", options.Link.Description);
        Assert.Equal(Kyberware.Cli.Commands.Links.LinkOptionFactory.LinkDomainDescription, options.Domain.Description);
        Assert.Equal("Count only the links created from this template (campaign).", options.Template.Description);
        Assert.Equal(
            "Count only the clicks from this country, for example SK. What else it narrows depends on the report.",
            options.Country.Description);
        Assert.Equal(
            "Count only this platform: ios, android, desktop, other, bot or unknown. What else it narrows depends on the report.",
            options.Platform.Description);
        Assert.Equal("Count the clicks of crawlers and bots too.", options.IncludeBots.Description);
    }

    [Fact]
    public void The_platform_completes_to_the_server_platforms()
    {
        AnalyticsOptions options = new(window: false, filters: true);
        RootCommand root = new();
        options.AddTo(root);
        CompletionContext context = root.Parse(["--platform", ""]).GetCompletionContext();

        string[] values = options.Platform.CompletionSources
            .SelectMany(source => source(context))
            .Select(item => item.Label)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["android", "bot", "desktop", "ios", "other", "unknown"], values);
    }

    [Fact]
    public void The_window_is_read_in_the_local_time_zone_of_the_clock()
    {
        using CliHarness cli = new()
        {
            Now = new DateTimeOffset(2026, 12, 5, 17, 42, 13, TimeSpan.Zero),
            LocalTimeZone = FixedTimeProvider.CentralTestZone(),
        };
        AnalyticsOptions options = new(window: true, filters: true);
        CliContext context = cli.CreateContext("status");

        TimeWindow window = options.ReadWindow(Parse(options, "--from", "2026-11-01", "--to", "2026-11-30"), context);
        TimeWindow last = options.ReadWindow(Parse(options, "--last", "7d"), context);

        Assert.Equal(new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.FromHours(1)), window.From);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.FromHours(1)), window.To);
        Assert.Equal(new TimeWindow(cli.Now - TimeSpan.FromDays(7), cli.Now), last);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public void Last_and_from_together_are_refused_before_the_profile()
    {
        using CliHarness cli = new();
        AnalyticsOptions options = new(window: true, filters: true);

        CliException error = Assert.Throws<CliException>(
            () => options.ReadWindow(Parse(options, "--from", "2026-11-01", "--last", "7d"), cli.CreateContext("status")));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Use either --last or --from, not both.", error.Message);
    }

    [Fact]
    public void Options_without_a_window_cannot_read_one()
    {
        using CliHarness cli = new();
        AnalyticsOptions options = new(window: false, filters: true);

        Assert.Throws<InvalidOperationException>(() => options.ReadWindow(Parse(options), cli.CreateContext("status")));
    }

    [Fact]
    public async Task The_link_and_the_template_are_looked_up_and_named_by_their_labels()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Get, LinkFixtures.LinkPath, HttpStatusCode.OK, LinkFixtures.Link());
        cli.Answer(
            HttpMethod.Get,
            TemplatesPath + "/" + LinkFixtures.TemplateId,
            HttpStatusCode.OK,
            LinkFixtures.TemplateObject("Autumn sale").ToJsonString());
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        AnalyticsOptions options = new(window: true, filters: true);
        AnalyticsFilterInput input = options.ReadFilterInput(
            Parse(options, "--link", LinkFixtures.LinkId, "--template", LinkFixtures.TemplateId, "--country", "sk", "--platform", "bot"));

        AnalyticsFilter filter = await options.ResolveFilterAsync(input, api, TestContext.Current.CancellationToken);

        Assert.Equal(
            new AnalyticsFilter(
                LinkFixtures.LinkId,
                Guid.Parse(LinkFixtures.TemplateId),
                "SK",
                "bot",
                IncludeBots: true,
                LinkLabel: LinkFixtures.ShortLink,
                TemplateLabel: "Autumn sale"),
            filter);
    }

    [Fact]
    public async Task A_lookup_waits_out_a_rate_limit()
    {
        using CliHarness cli = new();
        cli.AnswerSequence(
            HttpMethod.Get,
            LinkFixtures.LinkPath,
            () => CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromSeconds(2)),
            () => CliHarness.JsonResponse(HttpStatusCode.OK, LinkFixtures.Link()));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        AnalyticsOptions options = new(window: true, filters: true);
        AnalyticsFilterInput input = options.ReadFilterInput(Parse(options, "--link", LinkFixtures.LinkId));

        AnalyticsFilter filter = await options.ResolveFilterAsync(input, api, TestContext.Current.CancellationToken);

        Assert.Equal(LinkFixtures.LinkId, filter.LinkId);
        Assert.Equal(2, cli.RequestsTo(HttpMethod.Get, LinkFixtures.LinkPath).Count);
        Assert.Equal([TimeSpan.FromSeconds(2)], cli.Delays);
    }

    [Fact]
    public async Task A_lookup_the_key_may_not_make_is_access_denied_for_links()
    {
        using CliHarness cli = new();
        cli.AnswerStatus(TemplatesPath + "/" + LinkFixtures.TemplateId, HttpStatusCode.Forbidden);
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        AnalyticsOptions options = new(window: true, filters: true);
        AnalyticsFilterInput input = options.ReadFilterInput(Parse(options, "--template", LinkFixtures.TemplateId));

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => options.ResolveFilterAsync(input, api, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Equal("This API key may not read links: that needs a key with the links:read scope.", error.Message);
        Assert.IsType<KyberwareApiException>(error.InnerException);
    }

    [Fact]
    public async Task No_filter_needs_no_request()
    {
        using CliHarness cli = new();
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        AnalyticsOptions options = new(window: true, filters: true);

        AnalyticsFilter filter = await options.ResolveFilterAsync(AnalyticsFilterInput.None, api, TestContext.Current.CancellationToken);

        Assert.Equal(AnalyticsFilter.None, filter);
        Assert.Empty(cli.Requests);
    }

    private static ParseResult Parse(AnalyticsOptions options, params string[] args)
    {
        RootCommand root = new();
        options.AddTo(root);
        ParseResult parse = root.Parse(args);
        Assert.Empty(parse.Errors);
        return parse;
    }

    private static string[] OwnOptions(Command command) =>
        command.Options.Select(option => option.Name).Where(name => name is not ("--help" or "--version")).ToArray();
}
