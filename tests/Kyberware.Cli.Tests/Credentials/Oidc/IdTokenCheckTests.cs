using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Cli.Credentials.Oidc;

namespace Kyberware.Cli.Tests.Credentials.Oidc;

public sealed class IdTokenCheckTests
{
    [Fact]
    public void An_ID_token_of_this_sign_in_passes()
    {
        JsonElement payload = IdTokenCheck.Verify(OidcFixtures.IdToken("nOnCe"), OidcFixtures.Authority, OidcFixtures.ClientId, "nOnCe");

        Assert.Equal(OidcFixtures.Account, payload.GetProperty("email").GetString());
    }

    [Fact]
    public void The_audience_may_be_an_array_and_the_nonce_is_skipped_without_one()
    {
        string token = OidcFixtures.Jwt(new JsonObject
        {
            ["iss"] = OidcFixtures.Authority,
            ["aud"] = new JsonArray("other", OidcFixtures.ClientId),
        });

        _ = IdTokenCheck.Verify(token, OidcFixtures.Authority, OidcFixtures.ClientId, nonce: null);
    }

    [Theory]
    [InlineData("https://evil.example.com", OidcFixtures.ClientId, "nOnCe")]
    [InlineData(OidcFixtures.Authority + "/", OidcFixtures.ClientId, "nOnCe")]
    [InlineData(OidcFixtures.Authority, "another-client", "nOnCe")]
    [InlineData(OidcFixtures.Authority, OidcFixtures.ClientId, "another-nonce")]
    [InlineData(OidcFixtures.Authority, OidcFixtures.ClientId, null)]
    public void Another_issuer_audience_or_nonce_is_refused(string issuer, string audience, string? nonce)
    {
        string token = OidcFixtures.IdToken(nonce, issuer, audience);

        CliException error = Assert.Throws<CliException>(
            () => IdTokenCheck.Verify(token, OidcFixtures.Authority, OidcFixtures.ClientId, "nOnCe"));

        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Equal("The identity provider's ID token does not belong to this sign-in.", error.Message);
        Assert.Equal("Run `kyberware login` again; if this repeats, tell the server operator.", error.Hint);
    }

    [Fact]
    public void An_unreadable_ID_token_is_refused()
    {
        Assert.Throws<CliException>(() => IdTokenCheck.Verify("not-a-jwt", OidcFixtures.Authority, OidcFixtures.ClientId, null));
    }
}
