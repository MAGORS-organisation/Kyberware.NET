using System.Net;

using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Links;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Links;

public sealed class AppResolverTests
{
    private const string AppsPath = "/api/v1/apps";

    private const string OtherIosAppId = "0193a7c2-0000-7000-8000-00000000a003";

    private const string TwinAppId = "0193a7c2-0000-7000-8000-00000000a004";

    [Fact]
    public async Task A_bundle_id_finds_the_app_of_every_platform_ignoring_case()
    {
        using CliHarness cli = new();
        AnswerApps(cli);
        AppResolver resolver = await CreateAsync(cli);

        IReadOnlyList<AppResponse> apps = await resolver.ResolveAsync(" COM.Example.Shop ", TestContext.Current.CancellationToken);

        Assert.Equal(new[] { "ios", "android" }, apps.Select(app => app.Platform));
    }

    [Theory]
    [InlineData("ios:com.example.shop", "ios")]
    [InlineData("Android:com.example.shop", "android")]
    public async Task A_platform_prefix_limits_the_match(string reference, string platform)
    {
        using CliHarness cli = new();
        AnswerApps(cli);
        AppResolver resolver = await CreateAsync(cli);

        IReadOnlyList<AppResponse> apps = await resolver.ResolveAsync(reference, TestContext.Current.CancellationToken);

        Assert.Equal(platform, Assert.Single(apps).Platform);
    }

    [Fact]
    public async Task An_id_reads_that_app()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Get, AppsPath + "/" + LinkFixtures.AppId, HttpStatusCode.OK, LinkFixtures.AppObject().ToJsonString());
        AppResolver resolver = await CreateAsync(cli);

        IReadOnlyList<AppResponse> apps = await resolver.ResolveAsync(LinkFixtures.AppId, TestContext.Current.CancellationToken);

        Assert.Equal(Guid.Parse(LinkFixtures.AppId), Assert.Single(apps).Id);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, AppsPath));
    }

    [Fact]
    public async Task An_unknown_id_is_not_found()
    {
        using CliHarness cli = new();
        AppResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveAsync(LinkFixtures.AppId, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("There is no app with the id " + LinkFixtures.AppId + ".", error.Message);
    }

    [Fact]
    public async Task An_unknown_bundle_id_is_not_found()
    {
        using CliHarness cli = new();
        AnswerApps(cli);
        AppResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveAsync("ios:com.example.other", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("There is no app with the bundle id com.example.other in this workspace.", error.Message);
        Assert.Equal("`kyberware apps list` shows the registered apps.", error.Hint);
    }

    [Fact]
    public async Task The_list_needs_the_apps_scope()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, AppsPath, _ => CliHarness.ProblemResponse(HttpStatusCode.Forbidden, "forbidden"));
        AppResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveAsync("com.example.shop", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
        Assert.Equal("This API key lacks the apps:read scope, which --app needs to find the app.", error.Message);
        Assert.Equal("Use a key with apps:read.", error.Hint);
    }

    [Fact]
    public async Task The_list_is_read_once()
    {
        using CliHarness cli = new();
        AnswerApps(cli);
        AppResolver resolver = await CreateAsync(cli);

        await resolver.ResolveAsync("ios:com.example.shop", TestContext.Current.CancellationToken);
        await resolver.ResolveAsync("android:com.example.shop", TestContext.Current.CancellationToken);
        await resolver.ListAsync(TestContext.Current.CancellationToken);

        Assert.Single(cli.RequestsTo(HttpMethod.Get, AppsPath));
    }

    [Theory]
    [InlineData("ios:com.example.shop", LinkFixtures.AppId)]
    [InlineData("IOS: com.example.shop", LinkFixtures.AppId)]
    [InlineData("android:com.example.shop", LinkFixtures.AndroidAppId)]
    [InlineData(" Android:com.example.shop ", LinkFixtures.AndroidAppId)]
    [InlineData("com.example.other-thing", OtherIosAppId)]
    [InlineData("COM.EXAMPLE.OTHER-THING", OtherIosAppId)]
    public async Task One_app_is_found_by_a_platform_prefix_or_a_bundle_id_only_one_app_has(string reference, string id)
    {
        using CliHarness cli = new();
        AnswerApps(cli);
        AppResolver resolver = await CreateAsync(cli);

        AppResponse app = await resolver.ResolveOneAsync(reference, TestContext.Current.CancellationToken);

        Assert.Equal(Guid.Parse(id), app.Id);
    }

    [Fact]
    public async Task One_app_is_read_by_its_id_without_the_list()
    {
        using CliHarness cli = new();
        cli.Answer(HttpMethod.Get, AppsPath + "/" + LinkFixtures.AppId, HttpStatusCode.OK, LinkFixtures.AppObject().ToJsonString());
        AppResolver resolver = await CreateAsync(cli);

        AppResponse app = await resolver.ResolveOneAsync(" " + LinkFixtures.AppId + " ", TestContext.Current.CancellationToken);

        Assert.Equal(Guid.Parse(LinkFixtures.AppId), app.Id);
        Assert.Single(cli.Requests);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, AppsPath));
    }

    [Fact]
    public async Task One_app_with_an_unknown_id_is_not_found()
    {
        using CliHarness cli = new();
        AppResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveOneAsync(LinkFixtures.AppId, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("There is no app with the id " + LinkFixtures.AppId + ".", error.Message);
        Assert.Equal("`kyberware apps list` shows the registered apps.", error.Hint);
        Assert.IsType<KyberwareApiException>(error.InnerException);
    }

    [Fact]
    public async Task The_exact_bundle_id_wins_over_a_twin_that_differs_only_in_case()
    {
        using CliHarness cli = new();
        AnswerCaseTwins(cli);
        AppResolver resolver = await CreateAsync(cli);

        AppResponse lower = await resolver.ResolveOneAsync("com.example.shop", TestContext.Current.CancellationToken);
        AppResponse upper = await resolver.ResolveOneAsync("ios:com.Example.Shop", TestContext.Current.CancellationToken);

        Assert.Equal(Guid.Parse(LinkFixtures.AppId), lower.Id);
        Assert.Equal(Guid.Parse(TwinAppId), upper.Id);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, AppsPath));
    }

    [Fact]
    public async Task Twins_of_one_platform_that_differ_only_in_case_need_the_id()
    {
        using CliHarness cli = new();
        AnswerCaseTwins(cli);
        AppResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveOneAsync("COM.EXAMPLE.SHOP", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Several iOS apps have the bundle id COM.EXAMPLE.SHOP: com.example.shop, com.Example.Shop.", error.Message);
        Assert.Equal("Name the app by its id; `kyberware apps list --json` shows the ids.", error.Hint);
    }

    [Fact]
    public async Task A_bundle_id_of_an_iOS_and_an_Android_app_needs_the_platform()
    {
        using CliHarness cli = new();
        AnswerApps(cli);
        AppResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveOneAsync("com.example.shop", TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("The bundle id com.example.shop is registered for iOS and Android.", error.Message);
        Assert.Equal("Name one: ios:com.example.shop or android:com.example.shop.", error.Hint);
    }

    [Theory]
    [InlineData("com.example.none", "com.example.none")]
    [InlineData("android:com.example.other-thing", "com.example.other-thing")]
    public async Task One_app_with_an_unknown_bundle_id_is_not_found(string reference, string shown)
    {
        using CliHarness cli = new();
        AnswerApps(cli);
        AppResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveOneAsync(reference, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.NotFound, error.ExitCode);
        Assert.Equal("There is no app with the bundle id " + shown + " in this workspace.", error.Message);
        Assert.Equal("`kyberware apps list` shows the registered apps.", error.Hint);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("ios:")]
    [InlineData("android: ")]
    public async Task One_app_needs_a_name(string reference)
    {
        using CliHarness cli = new();
        AppResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveOneAsync(reference, TestContext.Current.CancellationToken));

        Assert.Equal(ExitCodes.Usage, error.ExitCode);
        Assert.Equal("Name the app, for example com.example.shop or ios:com.example.shop.", error.Message);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task A_key_typed_as_the_app_is_not_repeated()
    {
        using CliHarness cli = new();
        AnswerApps(cli);
        AppResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveOneAsync(CliHarness.OtherApiKey, TestContext.Current.CancellationToken));

        Assert.Equal("There is no app with the bundle id [redacted] in this workspace.", error.Message);
        Assert.DoesNotContain(CliHarness.OtherSecretPart, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_app_without_the_scope_uses_the_refusal_of_the_command()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, AppsPath, _ => CliHarness.ProblemResponse(HttpStatusCode.Forbidden, "forbidden"));
        cli.AnswerWith(HttpMethod.Get, AppsPath + "/" + LinkFixtures.AppId, _ => CliHarness.ProblemResponse(HttpStatusCode.Forbidden, "forbidden"));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        AppResolver resolver = new(api, AccessDenied.ReadApps);

        CliException byBundle = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveOneAsync("com.example.shop", TestContext.Current.CancellationToken));
        CliException byId = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveOneAsync(LinkFixtures.AppId, TestContext.Current.CancellationToken));

        foreach (CliException error in new[] { byBundle, byId })
        {
            Assert.Equal(ExitCodes.Unauthorized, error.ExitCode);
            Assert.Equal("This API key may not read apps: that needs a key with the apps:read scope.", error.Message);
            Assert.Equal("`kyberware whoami` shows the key in use.", error.Hint);
            Assert.IsType<KyberwareApiException>(error.InnerException);
        }
    }

    [Fact]
    public async Task One_app_without_the_scope_keeps_the_link_message_by_default()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, AppsPath, _ => CliHarness.ProblemResponse(HttpStatusCode.Forbidden, "forbidden"));
        AppResolver resolver = await CreateAsync(cli);

        CliException error = await Assert.ThrowsAsync<CliException>(
            () => resolver.ResolveOneAsync("com.example.shop", TestContext.Current.CancellationToken));

        Assert.Equal("This API key lacks the apps:read scope, which --app needs to find the app.", error.Message);
        Assert.IsType<KyberwareApiException>(error.InnerException);
    }

    [Fact]
    public async Task The_list_for_choices_answers_null_on_a_refusal_and_asks_once()
    {
        using CliHarness cli = new();
        cli.AnswerWith(HttpMethod.Get, AppsPath, _ => CliHarness.ProblemResponse(HttpStatusCode.Forbidden, "forbidden"));
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        AppResolver resolver = new(api, AccessDenied.ChangeApps);

        IReadOnlyList<AppResponse>? first = await resolver.TryListAsync(TestContext.Current.CancellationToken);
        IReadOnlyList<AppResponse>? second = await resolver.TryListAsync(TestContext.Current.CancellationToken);
        CliException error = await Assert.ThrowsAsync<CliException>(() => resolver.ListAsync(TestContext.Current.CancellationToken));

        Assert.Null(first);
        Assert.Null(second);
        Assert.Equal(
            "This API key may not change apps or their SDK keys: that needs an admin or owner key with the apps:read and apps:write scopes.",
            error.Message);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, AppsPath));
    }

    [Fact]
    public async Task The_list_for_choices_is_the_cached_list()
    {
        using CliHarness cli = new();
        AnswerApps(cli);
        AppResolver resolver = await CreateAsync(cli);

        IReadOnlyList<AppResponse>? apps = await resolver.TryListAsync(TestContext.Current.CancellationToken);
        await resolver.ResolveOneAsync("ios:com.example.shop", TestContext.Current.CancellationToken);
        await resolver.ResolveAsync("com.example.shop", TestContext.Current.CancellationToken);

        Assert.NotNull(apps);
        Assert.Equal(3, apps.Count);
        Assert.Single(cli.RequestsTo(HttpMethod.Get, AppsPath));
    }

    private static void AnswerCaseTwins(CliHarness cli) =>
        cli.Answer(
            HttpMethod.Get,
            AppsPath,
            HttpStatusCode.OK,
            LinkFixtures.Apps(
                LinkFixtures.AppObject(),
                LinkFixtures.AppObject("ios", "com.Example.Shop", TwinAppId)));

    private static void AnswerApps(CliHarness cli) =>
        cli.Answer(
            HttpMethod.Get,
            AppsPath,
            HttpStatusCode.OK,
            LinkFixtures.Apps(
                LinkFixtures.AppObject(),
                LinkFixtures.AppObject("android", "com.example.shop", LinkFixtures.AndroidAppId, storeId: null),
                LinkFixtures.AppObject("ios", "com.example.other-thing", OtherIosAppId)));

    private static async Task<AppResolver> CreateAsync(CliHarness cli)
    {
        (_, KyberwareApiClient api) = await LinkTestSupport.SignedInAsync(cli);
        return new AppResolver(api);
    }
}
