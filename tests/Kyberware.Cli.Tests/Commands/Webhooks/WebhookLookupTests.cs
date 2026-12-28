using System.Globalization;
using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Webhooks;
using Kyberware.Cli.Http;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Tests.Http;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Commands.Webhooks;

public sealed class WebhookLookupTests
{
    private const string PortUrl = "https://hooks.example.com:8443/kyberware";

    private const string RootUrl = "https://hooks.example.com/";

    private const string OtherPathUrl = "https://hooks.example.com/other";

    [Fact]
    public async Task A_whole_id_names_its_webhook_removed_ones_included()
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(cli, WebhookFixtures.WebhookObject(), WebhookFixtures.RemovedObject());

        Assert.Equal(WebhookFixtures.RemovedId, await ResolveAsync(lookup, WebhookFixtures.RemovedId));
        Assert.Equal(WebhookFixtures.ActiveId, await ResolveAsync(lookup, WebhookFixtures.ActiveId.ToUpperInvariant()));
    }

    [Fact]
    public async Task A_whole_id_that_is_not_listed_is_not_found()
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(cli, WebhookFixtures.WebhookObject());

        CliException ex = await FailAsync(lookup, WebhookFixtures.OtherId);

        Assert.Equal(ExitCodes.NotFound, ex.ExitCode);
        Assert.Equal("There is no webhook with the id " + WebhookFixtures.OtherId + " in this workspace.", ex.Message);
        Assert.Equal("`kyberware webhooks list --all` shows the webhooks.", ex.Hint);
    }

    [Fact]
    public async Task A_short_form_names_the_webhook_whose_id_ends_with_it()
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(cli, WebhookFixtures.WebhookObject(), WebhookFixtures.RemovedObject());

        Assert.Equal(WebhookFixtures.ActiveId, await ResolveAsync(lookup, WebhookFixtures.ActiveShort));
        Assert.Equal(WebhookFixtures.RemovedId, await ResolveAsync(lookup, "0D4F5E2A9B13"));
        Assert.Equal(WebhookFixtures.RemovedId, await ResolveAsync(lookup, "0d4f-5e2a9b13"));
    }

    [Fact]
    public async Task A_short_form_that_matches_nothing_is_not_found()
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(cli, WebhookFixtures.WebhookObject());

        CliException ex = await FailAsync(lookup, "deadbeef");

        Assert.Equal(ExitCodes.NotFound, ex.ExitCode);
        Assert.Equal("No webhook of this workspace has an id that ends with deadbeef.", ex.Message);
        Assert.Equal("`kyberware webhooks list --all --json` shows the whole ids.", ex.Hint);
    }

    [Fact]
    public async Task Two_ids_with_the_same_last_digits_are_listed_whole()
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(
            cli,
            WebhookFixtures.WebhookObject(),
            WebhookFixtures.WebhookObject(WebhookFixtures.SameTailId, "https://hooks.example.com/second"));

        CliException ex = await FailAsync(lookup, WebhookFixtures.ActiveShort);

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal(
            "Several webhooks have ids that end with 1c4b7a90: " + WebhookFixtures.ActiveId + ", " + WebhookFixtures.SameTailId + ".",
            ex.Message);
        Assert.Equal("Name the webhook by its whole id.", ex.Hint);
    }

    [Fact]
    public async Task Ids_made_in_the_same_minute_have_different_short_ids_and_their_first_digits_name_nothing()
    {
        Assert.Equal(WebhookFixtures.ActiveId[..8], WebhookFixtures.RemovedId[..8]);
        Assert.NotEqual(ShortId.Of(Guid.Parse(WebhookFixtures.ActiveId)), ShortId.Of(Guid.Parse(WebhookFixtures.RemovedId)));

        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(cli, WebhookFixtures.WebhookObject(), WebhookFixtures.RemovedObject());

        CliException ex = await FailAsync(lookup, "0193a7c2");

        Assert.Equal(ExitCodes.NotFound, ex.ExitCode);
        Assert.Equal("No webhook of this workspace has an id that ends with 0193a7c2.", ex.Message);
    }

    [Theory]
    [InlineData("https://hooks.example.com/kyberware")]
    [InlineData("HTTPS://HOOKS.EXAMPLE.COM/kyberware")]
    [InlineData("https://hooks.example.com:443/kyberware")]
    public async Task A_url_names_the_webhook_on_the_same_address(string text)
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(
            cli,
            WebhookFixtures.WebhookObject(WebhookFixtures.OtherId, OtherPathUrl),
            WebhookFixtures.WebhookObject());

        Assert.Equal(WebhookFixtures.ActiveId, await ResolveAsync(lookup, text));
    }

    [Fact]
    public async Task A_url_that_differs_in_the_case_of_its_path_names_nothing()
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(cli, WebhookFixtures.WebhookObject());

        CliException ex = await FailAsync(lookup, "https://hooks.example.com/Kyberware");

        Assert.Equal(ExitCodes.NotFound, ex.ExitCode);
        Assert.Equal("No webhook of this workspace has the address https://hooks.example.com/Kyberware.", ex.Message);
        Assert.Equal("`kyberware webhooks list --all` shows the webhooks and their addresses.", ex.Hint);
    }

    [Theory]
    [InlineData("hooks.example.com/kyberware")]
    [InlineData("HOOKS.example.com/kyberware")]
    [InlineData("hooks.example.com/KYBERWARE")]
    public async Task An_address_names_the_webhook_with_or_without_matching_case(string text)
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(cli, WebhookFixtures.WebhookObject(WebhookFixtures.OtherId, OtherPathUrl), WebhookFixtures.WebhookObject());

        Assert.Equal(WebhookFixtures.ActiveId, await ResolveAsync(lookup, text));
    }

    [Fact]
    public async Task An_address_with_a_port_names_the_webhook_on_that_port()
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(cli, WebhookFixtures.WebhookObject(), WebhookFixtures.WebhookObject(WebhookFixtures.OtherId, PortUrl));

        Assert.Equal(WebhookFixtures.OtherId, await ResolveAsync(lookup, "hooks.example.com:8443/kyberware"));
        Assert.Equal(WebhookFixtures.ActiveId, await ResolveAsync(lookup, "hooks.example.com/kyberware"));
    }

    [Theory]
    [InlineData("hooks.example.com")]
    [InlineData("HOOKS.EXAMPLE.COM")]
    public async Task The_host_names_the_only_webhook_on_it(string text)
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(cli, WebhookFixtures.WebhookObject());

        Assert.Equal(WebhookFixtures.ActiveId, await ResolveAsync(lookup, text));
    }

    /// <summary>For example a service in the same Docker network. <c>webhooks remove</c> asks the user to type this host.</summary>
    [Theory]
    [InlineData("n8n")]
    [InlineData("localhost")]
    [InlineData("my_service")]
    public async Task A_host_without_a_dot_names_its_webhook_too(string host)
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(
            cli,
            WebhookFixtures.WebhookObject(WebhookFixtures.OtherId, OtherPathUrl),
            WebhookFixtures.WebhookObject(WebhookFixtures.ActiveId, "http://" + host + ":5678/webhook/kyberware"));

        Assert.Equal(WebhookFixtures.ActiveId, await ResolveAsync(lookup, host));
    }

    [Fact]
    public async Task The_host_with_a_port_names_the_webhook_on_that_port()
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(
            cli,
            WebhookFixtures.WebhookObject(WebhookFixtures.OtherId, "https://other.example.com/kyberware"),
            WebhookFixtures.WebhookObject(WebhookFixtures.ActiveId, PortUrl));

        Assert.Equal(WebhookFixtures.ActiveId, await ResolveAsync(lookup, "hooks.example.com:8443"));
    }

    [Fact]
    public async Task Two_webhooks_on_one_host_are_named_by_their_labels()
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(
            cli,
            WebhookFixtures.WebhookObject(),
            WebhookFixtures.WebhookObject(WebhookFixtures.OtherId, OtherPathUrl));

        CliException ex = await FailAsync(lookup, "hooks.example.com");

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal(
            "Several webhooks use the host hooks.example.com: 1c4b7a90 (hooks.example.com/kyberware), 6f3b0c24 (hooks.example.com/other).",
            ex.Message);
        Assert.Equal("Name one of them by its id or its whole address; `kyberware webhooks list` shows which is which.", ex.Hint);
    }

    [Fact]
    public async Task The_host_names_the_active_webhook_before_a_removed_one_at_the_root()
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(
            cli,
            WebhookFixtures.RemovedObject(WebhookFixtures.RemovedId, RootUrl),
            WebhookFixtures.WebhookObject());

        Assert.Equal(WebhookFixtures.ActiveId, await ResolveAsync(lookup, "hooks.example.com"));
    }

    [Fact]
    public async Task Without_an_active_match_the_removed_webhook_is_named()
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(cli, WebhookFixtures.RemovedObject());

        Assert.Equal(WebhookFixtures.RemovedId, await ResolveAsync(lookup, "hooks.example.com"));
        Assert.Equal(WebhookFixtures.RemovedId, await ResolveAsync(lookup, WebhookFixtures.Url));
    }

    [Fact]
    public async Task A_text_with_a_slash_never_matches_by_host()
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(cli, WebhookFixtures.WebhookObject());

        CliException ex = await FailAsync(lookup, "hooks.example.com/other");

        Assert.Equal(ExitCodes.NotFound, ex.ExitCode);
        Assert.Equal("No webhook of this workspace has the address hooks.example.com/other.", ex.Message);
    }

    [Fact]
    public async Task An_active_webhook_beats_a_removed_one_on_the_same_url()
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(cli, WebhookFixtures.RemovedObject(), WebhookFixtures.WebhookObject());

        Assert.Equal(WebhookFixtures.ActiveId, await ResolveAsync(lookup, WebhookFixtures.Url));
        Assert.Equal(WebhookFixtures.ActiveId, await ResolveAsync(lookup, WebhookFixtures.Address));
    }

    [Fact]
    public async Task Two_active_webhooks_on_one_url_are_named_by_their_short_ids()
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(
            cli,
            WebhookFixtures.WebhookObject(),
            WebhookFixtures.WebhookObject(WebhookFixtures.OtherId));

        CliException byUrl = await FailAsync(lookup, WebhookFixtures.Url);
        CliException byAddress = await FailAsync(lookup, WebhookFixtures.Address);

        foreach (CliException ex in new[] { byUrl, byAddress })
        {
            Assert.Equal(ExitCodes.Usage, ex.ExitCode);
            Assert.Equal("Several webhooks have the address hooks.example.com/kyberware: 1c4b7a90, 6f3b0c24.", ex.Message);
            Assert.Equal("Name one of them by its id; `kyberware webhooks list` shows which is which.", ex.Hint);
        }
    }

    [Fact]
    public async Task The_list_is_read_once_per_lookup()
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(cli, WebhookFixtures.WebhookObject(), WebhookFixtures.RemovedObject());

        await ResolveAsync(lookup, WebhookFixtures.ActiveShort);
        await ResolveAsync(lookup, WebhookFixtures.Url);
        await lookup.ListAsync(TestContext.Current.CancellationToken);

        CapturedRequest list = Assert.Single(cli.Requests);
        Assert.Equal(WebhookFixtures.WebhooksPath, list.Uri.AbsolutePath);
        Assert.Equal("?include_deleted=true&limit=200", list.Uri.Query);
    }

    [Fact]
    public async Task A_refused_list_gets_the_factory_of_the_command()
    {
        using CliHarness cli = new();
        WebhookLookup lookup = await LookupAsync(cli);
        WebhookFixtures.Forbid(cli, HttpMethod.Get, WebhookFixtures.WebhooksPath);

        CliException ex = await FailAsync(lookup, WebhookFixtures.ActiveShort);

        Assert.Equal(ExitCodes.Unauthorized, ex.ExitCode);
        Assert.Equal(
            "This API key may not add, remove, test or replay webhooks: that needs an owner key with the keys:read and keys:write scopes.",
            ex.Message);
        Assert.IsType<KyberwareApiException>(ex.InnerException);
    }

    [Theory]
    [InlineData("https://hooks.example.com/kyberware", "https://hooks.example.com/kyberware", true)]
    [InlineData("https://hooks.example.com/kyberware", "HTTPS://Hooks.Example.COM:443/kyberware", true)]
    [InlineData("https://hooks.example.com/kyberware?a=1#x", "https://hooks.example.com/kyberware?a=1#x", true)]
    [InlineData("https://hooks.example.com/kyberware", "https://hooks.example.com/Kyberware", false)]
    [InlineData("https://hooks.example.com/kyberware", "http://hooks.example.com/kyberware", false)]
    [InlineData("https://hooks.example.com/kyberware", "https://hooks.example.com:8443/kyberware", false)]
    [InlineData("https://hooks.example.com/kyberware?a=1", "https://hooks.example.com/kyberware?a=2", false)]
    [InlineData("https://hooks.example.com/kyberware", "hooks.example.com/kyberware", false)]
    [InlineData("not a url", "not a url", false)]
    public void Same_address_compares_scheme_and_host_ignoring_case_and_the_rest_ordinal(string first, string second, bool same)
    {
        Assert.Equal(same, WebhookLookup.SameAddress(first, second));
        Assert.Equal(same, WebhookLookup.SameAddress(second, first));
    }

    [Theory]
    [InlineData("https://hooks.example.com/kyberware", "hooks.example.com", true)]
    [InlineData("https://hooks.example.com/kyberware", "Hooks.Example.Com", true)]
    [InlineData("https://hooks.example.com:8443/kyberware", "hooks.example.com:8443", true)]
    [InlineData("https://hooks.example.com:8443/kyberware", "hooks.example.com", true)]
    [InlineData("https://hooks.example.com/kyberware", "hooks.example.com:8443", false)]
    [InlineData("https://hooks.example.com/kyberware", "example.com", false)]
    public void Same_host_compares_the_host_or_the_host_with_its_port(string url, string text, bool same)
    {
        Assert.Equal(same, WebhookLookup.SameHost(url, text));
    }

    private static async Task<WebhookLookup> LookupAsync(CliHarness cli, params JsonObject[] webhooks)
    {
        await cli.SeedSignedInAsync();
        WebhookFixtures.AnswerWebhooks(cli, webhooks);
        CliContext context = cli.CreateContext("webhooks", "list");
        ResolvedProfile profile = await context.ResolveProfileAsync(requireCredential: true, TestContext.Current.CancellationToken);
        return new WebhookLookup(context.CreateApiClient(profile), AccessDenied.ChangeWebhooks);
    }

    private static async Task<string> ResolveAsync(WebhookLookup lookup, string text)
    {
        WebhookResponse webhook = await lookup.ResolveAsync(WebhookReference.Parse(text), TestContext.Current.CancellationToken);
        return webhook.Id.ToString("D", CultureInfo.InvariantCulture);
    }

    private static Task<CliException> FailAsync(WebhookLookup lookup, string text) =>
        Assert.ThrowsAsync<CliException>(() => lookup.ResolveAsync(WebhookReference.Parse(text), TestContext.Current.CancellationToken));
}
