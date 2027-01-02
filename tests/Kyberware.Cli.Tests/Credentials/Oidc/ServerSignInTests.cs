using Kyberware.Cli.Credentials.Oidc;
using Kyberware.Cli.Tests.Commands;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Credentials.Oidc;

public sealed class ServerSignInTests
{
    private const string Address = "https://kyberware.example.com";

    [Fact]
    public void Published_settings_are_read_trimmed()
    {
        using CliHarness cli = new();

        ServerSignIn server = ServerSignIn.From(
            Config(authority: " " + OidcFixtures.Authority + " ", clientId: " kyberware-cli ", audience: " https://go.example.test "),
            Address,
            cli.CreateContext("login").Output);

        Assert.Equal(OidcFixtures.Authority, server.Authority.OriginalString);
        Assert.Equal(OidcFixtures.ClientId, server.ClientId);
        Assert.Equal(OidcFixtures.Audience, server.Audience);
        Assert.Equal(["openid", "profile", "email"], server.Scopes);
        Assert.Empty(cli.Stderr);
    }

    [Fact]
    public void Single_sign_on_that_is_off_is_not_offered()
    {
        CliException error = Fail(new AuthConfigResponse { OidcEnabled = false });

        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Equal("The server at https://kyberware.example.com does not offer single sign-on.", error.Message);
        Assert.Equal("Sign in with an API key instead: run `kyberware login` and paste the key.", error.Hint);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("login.example.com")]
    [InlineData("ftp://login.example.com")]
    [InlineData("https://user:pass@login.example.com/realms/kyberware")]
    [InlineData("https://login.example.com/realms/kyberware?x=1")]
    [InlineData("https://login.example.com/realms/kyberware#top")]
    public void An_authority_that_is_not_an_absolute_http_address_is_refused(string? authority)
    {
        CliException error = Fail(Config(authority: authority));

        Assert.Equal("The server's single sign-on settings name no valid identity provider address.", error.Message);
        Assert.Equal("Ask the server operator to check Kyberware:Identity:Oidc:Authority (KYBERWARE_OIDC_AUTHORITY).", error.Hint);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void A_missing_client_id_is_refused(string? clientId)
    {
        CliException error = Fail(Config(clientId: clientId));

        Assert.Equal("The server offers single sign-on but names no client id for the CLI.", error.Message);
        Assert.Equal(
            "Ask the server operator to set Kyberware:Identity:Oidc:ClientId (KYBERWARE_OIDC_CLIENT_ID) to the identity provider's"
                + " public client for the Kyberware CLI.",
            error.Hint);
    }

    [Theory]
    [InlineData("open id")]
    [InlineData("api\"read")]
    [InlineData("api\\read")]
    [InlineData("café")]
    public void A_scope_outside_NQCHAR_is_refused(string scope)
    {
        CliException error = Fail(Config(scopes: ["openid", scope]));

        Assert.StartsWith("The server's single sign-on scopes include one that is not valid: ", error.Message, StringComparison.Ordinal);
        Assert.Equal("Ask the server operator to check Kyberware:Identity:Oidc:Scopes.", error.Hint);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void A_missing_audience_is_refused_because_the_server_refuses_every_token(string? audience)
    {
        CliException error = Fail(Config(audience: audience));

        Assert.Equal("The server names no token audience, so it refuses every single sign-on token.", error.Message);
        Assert.Equal(
            "Ask the server operator to set Kyberware:Identity:Oidc:Audience (KYBERWARE_OIDC_AUDIENCE). Until then, sign in with an API"
                + " key: run `kyberware login` and paste the key.",
            error.Hint);
    }

    [Fact]
    public void An_http_authority_is_warned_about()
    {
        using CliHarness cli = new();

        ServerSignIn server = ServerSignIn.From(
            Config(authority: "http://localhost:8180/realms/kyberware"),
            Address,
            cli.CreateContext("login").Output);

        Assert.Equal("http", server.Authority.Scheme);
        Assert.Equal(
            [
                "! The identity provider's address uses http, so sign-in tokens cross the network unencrypted. Use https outside a local"
                    + " test setup.",
            ],
            cli.StderrLines);
    }

    [Fact]
    public void Scopes_are_trimmed_without_empty_ones_and_duplicates_and_openid_stands_in_for_none()
    {
        Assert.Equal(["openid", "api"], ServerSignIn.ScopesOf([" openid ", "", " ", "api", "openid"]));
        Assert.Equal(["openid"], ServerSignIn.ScopesOf([]));
        Assert.Equal(["openid"], ServerSignIn.ScopesOf(null));
        Assert.True(ServerSignIn.IsScopeToken("api:read/write!#[]~"));
        Assert.False(ServerSignIn.IsScopeToken(string.Empty));
    }

    [Fact]
    public void Offline_access_is_asked_for_only_when_the_identity_provider_lists_it()
    {
        ServerSignIn server = new(new Uri(OidcFixtures.Authority), OidcFixtures.ClientId, OidcFixtures.Audience, ["openid", "profile"]);

        Assert.Equal(["openid", "profile", "offline_access"], SignInScopes.For(server, Discovery(["openid", "offline_access"])));
        Assert.Equal(["openid", "profile"], SignInScopes.For(server, Discovery(["openid"])));
        Assert.Equal(["openid", "profile"], SignInScopes.For(server, Discovery(null)));
        Assert.Equal(
            ["offline_access", "openid"],
            SignInScopes.For(server with { Scopes = ["offline_access", "openid"] }, Discovery(["offline_access"])));
    }

    [Fact]
    public void Single_sign_on_is_offered_only_with_an_authority_a_client_id_and_an_audience()
    {
        Assert.True(OidcLogin.IsOffered(Config()));
        Assert.False(OidcLogin.IsOffered(Config(audience: " ")));
        Assert.False(OidcLogin.IsOffered(Config(clientId: null)));
        Assert.False(OidcLogin.IsOffered(Config(authority: "")));
        Assert.False(OidcLogin.IsOffered(new AuthConfigResponse { OidcEnabled = false }));
    }

    private static AuthConfigResponse Config(
        string? authority = OidcFixtures.Authority,
        string? clientId = OidcFixtures.ClientId,
        string? audience = OidcFixtures.Audience,
        string[]? scopes = null) =>
        new()
        {
            OidcEnabled = true,
            Authority = authority,
            ClientId = clientId,
            Audience = audience,
            Scopes = scopes ?? ["openid", "profile", "email"],
        };

    private static OidcDiscovery Discovery(IReadOnlyList<string>? scopesSupported) =>
        new(OidcFixtures.Authority, null, new Uri(OidcFixtures.TokenEndpoint), null, null, scopesSupported, null, false);

    private static CliException Fail(AuthConfigResponse config)
    {
        using CliHarness cli = new();
        return Assert.Throws<CliException>(() => ServerSignIn.From(config, Address, cli.CreateContext("login").Output));
    }
}
