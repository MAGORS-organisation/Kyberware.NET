using System.Net;
using System.Text.Json;

using Kyberware.Cli.Commands;
using Kyberware.Cli.Credentials.Oidc;
using Kyberware.Cli.Tests.Credentials.Oidc;

namespace Kyberware.Cli.Tests.Commands;

/// <summary>The audience of a single sign-on: when <c>kyberware login</c> asks about it, and where its token goes.</summary>
public sealed class LoginAudienceTests
{
    private const string ApplicationId = "6f0a1f5e-3c5f-4a55-9c55-0a1b2c3d4e5f";

    private const string Question =
        "The server gets a token that each server with this audience accepts. Do you want to sign in to this server?";

    private static readonly string[] Sso = ["login", "--server", CliHarness.Server, "--sso"];

    [Theory]
    [InlineData(CliHarness.Server, CliHarness.Server)]
    [InlineData(CliHarness.Server, CliHarness.Server + "/")]
    [InlineData(CliHarness.Server + "/", CliHarness.Server)]
    [InlineData(CliHarness.Server, "https://GO.example.test:443")]
    [InlineData(CliHarness.Server + "/base", CliHarness.Server)]
    [InlineData("https://[2001:db8::1]:8443", "https://[2001:DB8:0:0::1]:8443/")]
    [InlineData("https://bücher.example", "https://xn--bcher-kva.example")]
    public async Task The_address_of_the_server_as_the_audience_asks_nothing(string server, string audience)
    {
        using CliHarness cli = SignInFor(audience);
        cli.Answer(HttpMethod.Get, "/base" + AuthCommands.TenantPath, HttpStatusCode.OK, CliHarness.TenantJson);
        cli.Answer(HttpMethod.Get, "/base" + OidcConstants.AuthConfigPath, HttpStatusCode.OK, OidcFixtures.AuthConfigJson(audience: audience));

        int exit = await cli.RunAsync("login", "--server", server, "--sso");

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
    }

    [Theory]
    [InlineData(ApplicationId)]
    [InlineData("https://other.example.test")]
    [InlineData("http://go.example.test")]
    [InlineData("https://go.example.test:8443")]
    [InlineData("https://go.example.test/api")]
    [InlineData("https://go.example.test?x=1")]
    [InlineData("https://go.example.test/#x")]
    [InlineData("https://user@go.example.test")]
    [InlineData("api://go.example.test")]
    public async Task Another_audience_is_shown_and_no_stops_before_the_identity_provider_is_asked(string audience)
    {
        using CliHarness cli = SignInFor(audience);
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync(Sso);

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal([Question], cli.Prompt.Questions);
        Assert.Equal(
            [
                "· The audience of this sign-in is not the address of the server:",
                "  Server             https://go.example.test",
                "  Identity provider  https://login.example.com/realms/kyberware",
                "  Client ID          kyberware-cli",
                "  Audience           " + audience,
            ],
            cli.StdoutLines);
        Assert.Equal("✗ You stopped the sign-in. The server got no token.", cli.StderrLines[0]);
        AssertNothingSent(cli);
    }

    [Fact]
    public async Task The_question_has_the_default_answer_no()
    {
        using CliHarness cli = SignInFor(ApplicationId);
        cli.Prompt.Confirmations.Enqueue(false);

        _ = await cli.RunAsync(Sso);

        Assert.Equal([false], cli.Prompt.ConfirmationDefaults);
    }

    [Theory]
    [InlineData("--sso")]
    [InlineData("--no-browser")]
    [InlineData("--device")]
    public async Task Each_kind_of_sign_in_asks(string option)
    {
        using CliHarness cli = SignInFor(ApplicationId);
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, option);

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal([Question], cli.Prompt.Questions);
        AssertNothingSent(cli);
    }

    [Fact]
    public async Task A_sign_in_without_an_option_asks_too()
    {
        using CliHarness cli = SignInFor(ApplicationId);
        cli.Prompt.Confirmations.Enqueue(true);
        cli.Prompt.Confirmations.Enqueue(false);

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server);

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal([AuthCommands.SsoQuestion, Question], cli.Prompt.Questions);
        AssertNothingSent(cli);
    }

    [Fact]
    public async Task In_json_the_question_goes_to_standard_error()
    {
        using CliHarness cli = SignInFor(ApplicationId);
        cli.Prompt.Confirmations.Enqueue(true);

        int exit = await cli.RunAsync([.. Sso, "--json"]);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal([ScriptedPrompt.StandardError], cli.Prompt.QuestionStreams);
        Assert.Contains("  Audience           " + ApplicationId, cli.StderrLines);
        using JsonDocument document = JsonDocument.Parse(cli.Stdout);
        Assert.Equal("oidc", document.RootElement.GetProperty("sign_in").GetString());
    }

    [Fact]
    public async Task Yes_signs_in_and_the_next_sign_in_with_the_same_values_does_not_ask()
    {
        using CliHarness cli = SignInFor(ApplicationId);
        cli.Answer(HttpMethod.Post, OidcFixtures.RevocationPath, HttpStatusCode.OK, string.Empty);
        cli.Prompt.Confirmations.Enqueue(true);

        Assert.Equal(ExitCodes.Success, await cli.RunAsync(Sso));
        Assert.Equal(ExitCodes.Success, await cli.RunAsync("logout"));
        Assert.Equal(ExitCodes.Success, await cli.RunAsync(Sso));
        Assert.Equal(ExitCodes.Success, await cli.RunAsync(Sso));

        Assert.Equal([Question], cli.Prompt.Questions);
    }

    [Theory]
    [InlineData("https://login.example.com/realms/other", OidcFixtures.ClientId, ApplicationId)]
    [InlineData(OidcFixtures.Authority, "other-client", ApplicationId)]
    [InlineData(OidcFixtures.Authority, OidcFixtures.ClientId, "other-audience")]
    public async Task A_changed_value_asks_again(string authority, string clientId, string audience)
    {
        using CliHarness cli = SignInFor(ApplicationId);
        cli.Prompt.Confirmations.Enqueue(true);
        cli.Prompt.Confirmations.Enqueue(false);
        Assert.Equal(ExitCodes.Success, await cli.RunAsync(Sso));

        cli.Answer(OidcConstants.AuthConfigPath, HttpStatusCode.OK, OidcFixtures.AuthConfigJson(true, authority, clientId, audience));
        int exit = await cli.RunAsync(Sso);

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal([Question, Question], cli.Prompt.Questions);
    }

    [Fact]
    public async Task Another_server_for_the_same_profile_asks_again()
    {
        using CliHarness cli = SignInFor(ApplicationId);
        cli.Prompt.Confirmations.Enqueue(true);
        cli.Prompt.Confirmations.Enqueue(false);
        Assert.Equal(ExitCodes.Success, await cli.RunAsync(Sso));

        int exit = await cli.RunAsync("login", "--server", "https://other.example.test", "--sso");

        Assert.Equal(ExitCodes.Cancelled, exit);
        Assert.Equal([Question, Question], cli.Prompt.Questions);
    }

    [Fact]
    public async Task A_profile_that_never_answered_the_question_is_asked_at_its_next_sign_in()
    {
        using CliHarness cli = SignInFor(ApplicationId);
        _ = await OidcFixtures.SeedSessionAsync(
            cli,
            "default",
            OidcFixtures.AccessToken(audience: ApplicationId),
            OidcFixtures.RefreshToken,
            cli.Now.AddHours(1),
            OidcFixtures.Settings() with { Audience = ApplicationId });
        cli.Prompt.Confirmations.Enqueue(false);

        Assert.Equal(ExitCodes.Success, await cli.RunAsync("whoami"));
        Assert.Empty(cli.Prompt.Questions);
        Assert.Equal(ExitCodes.Cancelled, await cli.RunAsync("login", "--sso"));
        Assert.Equal([Question], cli.Prompt.Questions);
    }

    [Theory]
    [InlineData("--sso")]
    [InlineData(null)]
    public async Task The_option_audience_answers_the_question_and_includes_single_sign_on(string? option)
    {
        using CliHarness cli = SignInFor(ApplicationId);
        string[] sso = option is null ? [] : [option];

        int exit = await cli.RunAsync(["login", "--server", CliHarness.Server, .. sso, "--audience", ApplicationId]);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Empty(cli.Prompt.Questions);
        Assert.Single(cli.Browser.Opened);
    }

    [Theory]
    [InlineData(ApplicationId, "api://kyberware")]
    [InlineData(CliHarness.Server, ApplicationId)]
    public async Task Another_audience_than_the_option_names_stops_the_sign_in(string published, string option)
    {
        using CliHarness cli = SignInFor(published);

        int exit = await cli.RunAsync([.. Sso, "--audience", option]);

        Assert.Equal(ExitCodes.InvalidData, exit);
        Assert.Equal(
            "✗ The server names the audience " + published + ", but --audience has the value " + option + ".",
            cli.StderrLines[0]);
        Assert.Empty(cli.Prompt.Questions);
        AssertNothingSent(cli);
    }

    [Theory]
    [InlineData("Use either --with-token or --audience, not both.", "--with-token", "--audience", "x")]
    [InlineData("--audience must not be empty.", "--sso", "--audience", " ")]
    public async Task Options_that_do_not_fit_are_usage_errors_before_anything_is_read(string message, params string[] options)
    {
        using CliHarness cli = new() { Interactive = true };

        int exit = await cli.RunAsync(["login", "--server", CliHarness.Server, .. options]);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(["✗ " + message], cli.StderrLines);
        Assert.Empty(cli.Requests);
    }

    [Fact]
    public async Task Without_a_terminal_to_answer_in_the_sign_in_stops_and_names_the_command()
    {
        using CliHarness cli = SignInFor(ApplicationId, inputRedirected: true);

        int exit = await cli.RunAsync("login", "--server", CliHarness.Server, "--device", "--yes");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(
            [
                "✗ This sign-in needs your answer about the audience, and there is no terminal to ask in.",
                "  Ask the server operator for the audience. If it is the audience above, run"
                    + " `kyberware login --server https://go.example.test --device --audience <audience>`.",
            ],
            cli.StderrLines);
        Assert.Empty(cli.Prompt.Questions);
        AssertNothingSent(cli);
    }

    [Theory]
    [InlineData(CliHarness.Server, "other-api", "other-api")]
    [InlineData(CliHarness.Server, null, "no audience")]
    [InlineData(ApplicationId, CliHarness.Server, CliHarness.Server)]
    public async Task A_token_for_another_audience_never_reaches_the_server(string audience, string? issued, string shown)
    {
        using CliHarness cli = SignInFor(audience, issued);

        int exit = await cli.RunAsync([.. Sso, "--audience", audience]);

        Assert.Equal(ExitCodes.Unauthorized, exit);
        Assert.Equal(
            "✗ The identity provider issued a token for " + shown + ", but the server expects " + audience
                + ". The CLI client did not use this token.",
            cli.StderrLines[0]);
        Assert.Empty(cli.RequestsTo(HttpMethod.Get, AuthCommands.TenantPath));
        Assert.Equal(0, cli.Store.Count);
        Assert.False(cli.ConfigExists);
    }

    [Fact]
    public async Task A_slash_at_the_end_makes_no_difference_for_the_token()
    {
        using CliHarness cli = SignInFor(CliHarness.Server + "/", CliHarness.Server);

        Assert.Equal(ExitCodes.Success, await cli.RunAsync(Sso));
    }

    private static CliHarness SignInFor(string audience, bool inputRedirected = false) => SignInFor(audience, audience, inputRedirected);

    private static CliHarness SignInFor(string audience, string? issued, bool inputRedirected = false)
    {
        CliHarness cli = new() { Interactive = true, InputRedirected = inputRedirected };
        _ = LoginCommandTests.SetUpSingleSignOn(
            cli,
            token: browser => OidcFixtures.Json(
                HttpStatusCode.OK,
                OidcFixtures.TokenAnswer(OidcFixtures.AccessToken(audience: issued), idToken: OidcFixtures.IdToken(browser.Nonce))));
        cli.Answer(OidcConstants.AuthConfigPath, HttpStatusCode.OK, OidcFixtures.AuthConfigJson(audience: audience));
        return cli;
    }

    private static void AssertNothingSent(CliHarness cli)
    {
        Assert.DoesNotContain(cli.Requests, request => request.Uri.AbsolutePath != OidcConstants.AuthConfigPath);
        Assert.Empty(cli.Browser.Opened);
        Assert.Equal(0, cli.Store.Count);
        Assert.False(cli.ConfigExists);
    }
}
