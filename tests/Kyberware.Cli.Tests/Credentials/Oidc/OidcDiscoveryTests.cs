using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Credentials.Oidc;
using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Credentials.Oidc;

public sealed class OidcDiscoveryTests
{
    private const string AuthorityHint =
        "Ask the server operator to check the identity provider's address (Kyberware:Identity:Oidc:Authority).";

    [Fact]
    public async Task The_document_of_the_authority_is_read_from_its_well_known_address()
    {
        (OidcDiscovery discovery, List<CapturedRequest> requests) = await LoadAsync(OidcFixtures.Discovery(), SignInMethod.Browser);

        Assert.Equal("https://login.example.com/realms/kyberware/.well-known/openid-configuration", Assert.Single(requests).Uri.AbsoluteUri);
        Assert.Equal(OidcFixtures.Authority, discovery.Issuer);
        Assert.Equal(OidcFixtures.TokenEndpoint, discovery.TokenEndpoint.AbsoluteUri);
        Assert.NotNull(discovery.AuthorizationEndpoint);
        Assert.NotNull(discovery.DeviceAuthorizationEndpoint);
        Assert.Equal(OidcFixtures.RevocationEndpoint, discovery.RevocationEndpoint?.AbsoluteUri);
        Assert.False(discovery.IssParameterSupported);
    }

    [Theory]
    [InlineData(OidcFixtures.Authority + "/", OidcFixtures.Authority)]
    [InlineData(OidcFixtures.Authority, OidcFixtures.Authority + "/")]
    public async Task One_trailing_slash_of_issuer_or_authority_is_ignored(string authority, string issuer)
    {
        (OidcDiscovery discovery, List<CapturedRequest> requests) =
            await LoadAsync(OidcFixtures.Discovery(issuer: issuer), SignInMethod.Browser, authority);

        Assert.Equal(issuer, discovery.Issuer);
        Assert.Equal("/realms/kyberware/.well-known/openid-configuration", Assert.Single(requests).Uri.AbsolutePath);
    }

    [Fact]
    public async Task Another_issuer_is_refused()
    {
        CliException error = await FailAsync(OidcFixtures.Discovery(issuer: "https://evil.example.com/realms/kyberware"), SignInMethod.Browser);

        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Equal(
            "The identity provider at https://login.example.com/realms/kyberware names another issuer: https://evil.example.com/realms/kyberware.",
            error.Message);
        Assert.Equal("Ask the server operator to set Kyberware:Identity:Oidc:Authority to the identity provider's issuer.", error.Hint);
    }

    [Fact]
    public async Task A_missing_issuer_is_named_none()
    {
        JsonObject document = OidcFixtures.Discovery();
        document.Remove("issuer");

        CliException error = await FailAsync(document, SignInMethod.Device);

        Assert.EndsWith("names another issuer: none.", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("token_endpoint", nameof(SignInMethod.Device), "token")]
    [InlineData("authorization_endpoint", nameof(SignInMethod.Browser), "authorization")]
    [InlineData("authorization_endpoint", nameof(SignInMethod.Paste), "authorization")]
    public async Task A_missing_endpoint_the_method_needs_is_refused(string member, string method, string kind)
    {
        JsonObject document = OidcFixtures.Discovery();
        document.Remove(member);

        CliException error = await FailAsync(document, Enum.Parse<SignInMethod>(method));

        Assert.Equal(
            "The identity provider at https://login.example.com/realms/kyberware does not name its " + kind + " endpoint.",
            error.Message);
        Assert.Equal(AuthorityHint, error.Hint);
    }

    [Fact]
    public async Task The_device_sign_in_needs_no_authorization_endpoint()
    {
        JsonObject document = OidcFixtures.Discovery();
        document.Remove("authorization_endpoint");

        (OidcDiscovery discovery, _) = await LoadAsync(document, SignInMethod.Device);

        Assert.Null(discovery.AuthorizationEndpoint);
    }

    [Fact]
    public async Task An_http_endpoint_of_an_https_authority_is_refused()
    {
        JsonObject document = OidcFixtures.Discovery();
        document["token_endpoint"] = "http://login.example.com/token";

        CliException error = await FailAsync(document, SignInMethod.Browser);

        Assert.Equal(
            "The identity provider at https://login.example.com/realms/kyberware names an endpoint that is not a valid https address:"
                + " http://login.example.com/token.",
            error.Message);
    }

    [Fact]
    public async Task An_http_endpoint_of_an_http_authority_is_accepted()
    {
        const string Authority = "http://localhost:8180/realms/kyberware";
        JsonObject document = OidcFixtures.Discovery(issuer: Authority);
        document["token_endpoint"] = "http://localhost:8180/realms/kyberware/token";
        document["authorization_endpoint"] = "http://localhost:8180/realms/kyberware/auth";

        (OidcDiscovery discovery, _) = await LoadAsync(document, SignInMethod.Browser, Authority);

        Assert.Equal("http", discovery.TokenEndpoint.Scheme);
    }

    [Theory]
    [InlineData("https://user:secret@login.example.com/token")]
    [InlineData("https://login.example.com/token#fragment")]
    [InlineData("/token")]
    [InlineData("ftp://login.example.com/token")]
    public async Task An_endpoint_with_user_information_a_fragment_or_no_absolute_address_is_refused(string endpoint)
    {
        JsonObject document = OidcFixtures.Discovery();
        document["token_endpoint"] = endpoint;

        CliException error = await FailAsync(document, SignInMethod.Browser);

        Assert.Contains("names an endpoint that is not a valid https address", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_browser_sign_in_needs_S256_when_the_methods_are_listed()
    {
        CliException error = await FailAsync(OidcFixtures.Discovery(challengeMethods: ["plain"]), SignInMethod.Browser);

        Assert.Equal("The identity provider does not support PKCE with S256, which the CLI needs to sign in safely.", error.Message);
        Assert.Equal("Ask the identity provider's administrator to allow PKCE (S256) for client kyberware-cli.", error.Hint);
    }

    [Fact]
    public async Task Without_listed_methods_and_for_the_device_sign_in_S256_is_not_checked()
    {
        JsonObject document = OidcFixtures.Discovery();
        document.Remove("code_challenge_methods_supported");

        (OidcDiscovery browser, _) = await LoadAsync(document, SignInMethod.Browser);
        (OidcDiscovery device, _) = await LoadAsync(OidcFixtures.Discovery(challengeMethods: ["plain"]), SignInMethod.Device);

        Assert.Null(browser.CodeChallengeMethods);
        Assert.NotNull(device.DeviceAuthorizationEndpoint);
    }

    [Fact]
    public async Task The_device_endpoint_is_needed_only_for_the_device_sign_in()
    {
        CliException error = await FailAsync(OidcFixtures.Discovery(device: false), SignInMethod.Device);
        (OidcDiscovery browser, _) = await LoadAsync(OidcFixtures.Discovery(device: false), SignInMethod.Browser);

        Assert.Equal("The identity provider does not offer sign-in with a code on another device.", error.Message);
        Assert.Equal(
            "Sign in in a browser with `kyberware login --sso`, or with `kyberware login --no-browser` on a computer without one.",
            error.Hint);
        Assert.Null(browser.DeviceAuthorizationEndpoint);
    }

    [Fact]
    public async Task Invalid_endpoints_the_method_does_not_use_are_ignored()
    {
        JsonObject document = OidcFixtures.Discovery();
        document["device_authorization_endpoint"] = "http://login.example.com/device";
        document["revocation_endpoint"] = "not an address";

        (OidcDiscovery discovery, _) = await LoadAsync(document, SignInMethod.Browser);

        Assert.Null(discovery.DeviceAuthorizationEndpoint);
        Assert.Null(discovery.RevocationEndpoint);
    }

    [Fact]
    public async Task An_invalid_device_endpoint_is_refused_for_the_device_sign_in()
    {
        JsonObject document = OidcFixtures.Discovery();
        document["device_authorization_endpoint"] = "http://login.example.com/device";

        CliException error = await FailAsync(document, SignInMethod.Device);

        Assert.Contains("names an endpoint that is not a valid https address: http://login.example.com/device.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_iss_parameter_support_is_read()
    {
        (OidcDiscovery discovery, _) = await LoadAsync(OidcFixtures.Discovery(issParameter: true), SignInMethod.Browser);

        Assert.True(discovery.IssParameterSupported);
    }

    /// <summary>Loads a discovery document answered by a fake identity provider.</summary>
    internal static async Task<(OidcDiscovery Discovery, List<CapturedRequest> Requests)> LoadAsync(
        JsonObject document,
        SignInMethod method,
        string authority = OidcFixtures.Authority)
    {
        using FakeHttpMessageHandler handler = new(_ => OidcFixtures.Json(HttpStatusCode.OK, document.ToJsonString()));
        using HttpClient http = new(handler);
        ServerSignIn server = new(new Uri(authority), OidcFixtures.ClientId, OidcFixtures.Audience, ["openid"]);
        OidcDiscovery discovery = await OidcDiscovery.LoadAsync(new OidcHttp(http, null), server, method, TestContext.Current.CancellationToken);
        return (discovery, handler.Requests);
    }

    private static async Task<CliException> FailAsync(JsonObject document, SignInMethod method) =>
        await Assert.ThrowsAsync<CliException>(() => LoadAsync(document, method));
}
