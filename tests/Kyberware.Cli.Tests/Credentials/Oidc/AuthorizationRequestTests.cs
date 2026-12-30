using Kyberware.Cli.Credentials.Oidc;

namespace Kyberware.Cli.Tests.Credentials.Oidc;

public sealed class AuthorizationRequestTests
{
    private static readonly Uri RedirectUri = new("http://127.0.0.1:53682/callback");

    private static readonly Pkce Proof = new("verifier-never-sent", "cHaLlEnGe");

    [Fact]
    public void The_parameters_come_in_order_escaped_with_the_nonce_and_the_audience()
    {
        Uri address = AuthorizationRequest.Build(
            Discovery("https://login.example.com/realms/kyberware/protocol/openid-connect/auth"),
            Server(),
            ["openid", "profile", "offline_access"],
            RedirectUri,
            "sTaTe",
            Proof,
            "nOnCe");

        Assert.Equal(
            "https://login.example.com/realms/kyberware/protocol/openid-connect/auth?response_type=code&client_id=kyberware-cli"
                + "&redirect_uri=http%3A%2F%2F127.0.0.1%3A53682%2Fcallback&scope=openid%20profile%20offline_access&state=sTaTe"
                + "&code_challenge=cHaLlEnGe&code_challenge_method=S256&nonce=nOnCe&audience=https%3A%2F%2Fgo.example.test",
            address.AbsoluteUri);
        Assert.DoesNotContain("verifier", address.AbsoluteUri, StringComparison.Ordinal);
        Assert.DoesNotContain("resource=", address.AbsoluteUri, StringComparison.Ordinal);
        Assert.DoesNotContain("prompt=", address.AbsoluteUri, StringComparison.Ordinal);
        Assert.DoesNotContain("login_hint=", address.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public void A_query_of_the_endpoint_is_kept()
    {
        Uri address = AuthorizationRequest.Build(
            Discovery("https://login.example.com/authorize?tenant=a%20b"),
            Server(),
            ["openid"],
            RedirectUri,
            "s",
            Proof,
            "n");

        Assert.StartsWith("https://login.example.com/authorize?tenant=a%20b&response_type=code&", address.AbsoluteUri, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_openid_there_is_no_nonce_but_still_an_audience()
    {
        Uri address = AuthorizationRequest.Build(
            Discovery("https://login.example.com/authorize"),
            Server(),
            ["api"],
            RedirectUri,
            "s",
            Proof,
            "n");

        List<string> names = OidcFixtures.Query(address).Select(parameter => parameter.Key).ToList();
        Assert.DoesNotContain("nonce", names);
        Assert.Equal("audience", names[^1]);
    }

    [Fact]
    public void Values_with_reserved_characters_are_escaped()
    {
        Uri address = AuthorizationRequest.Build(
            Discovery("https://login.example.com/authorize"),
            Server() with { ClientId = "cli&x=1", Audience = "api://kyberware" },
            ["openid"],
            RedirectUri,
            "s",
            Proof,
            null);

        Assert.Contains("client_id=cli%26x%3D1&", address.AbsoluteUri, StringComparison.Ordinal);
        Assert.EndsWith("&audience=api%3A%2F%2Fkyberware", address.AbsoluteUri, StringComparison.Ordinal);
    }

    private static OidcDiscovery Discovery(string authorization) =>
        new(OidcFixtures.Authority, new Uri(authorization), new Uri(OidcFixtures.TokenEndpoint), null, null, null, null, false);

    private static ServerSignIn Server() =>
        new(new Uri(OidcFixtures.Authority), OidcFixtures.ClientId, OidcFixtures.Audience, ["openid"]);
}
