using System.Net;
using System.Text.Json;

using Kyberware.Cli.Credentials.Oidc;

namespace Kyberware.Cli.Tests.Credentials.Oidc;

public sealed class TokenErrorsTests
{
    private static readonly ServerSignIn Server =
        new(new Uri(OidcFixtures.Authority), OidcFixtures.ClientId, OidcFixtures.Audience, ["openid"]);

    private static readonly string[] Scopes = ["openid", "profile", "offline_access"];

    [Theory]
    [InlineData(nameof(SignInMethod.Browser), "Run `kyberware login` again and finish soon: a sign-in code works only once and only briefly.")]
    [InlineData(nameof(SignInMethod.Device), "Run `kyberware login --device` again and finish soon: a sign-in code works only once and only briefly.")]
    public void Invalid_grant_names_the_sign_in_code(string method, string hint)
    {
        CliException error = TokenErrors.ForExchange(Error("invalid_grant"), Server, Enum.Parse<SignInMethod>(method), Scopes);

        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Equal("The identity provider refused the sign-in code (invalid_grant).", error.Message);
        Assert.Equal(hint, error.Hint);
    }

    [Fact]
    public void Invalid_client_and_a_bare_401_name_the_public_client()
    {
        CliException named = TokenErrors.ForExchange(Error("invalid_client"), Server, SignInMethod.Browser, Scopes);
        CliException bare = TokenErrors.ForExchange(new OidcFormAnswer(401, null), Server, SignInMethod.Browser, Scopes);

        foreach (CliException error in new[] { named, bare })
        {
            Assert.Equal("The identity provider refused client kyberware-cli (invalid_client).", error.Message);
            Assert.Equal(
                "Ask the identity provider's administrator to make client kyberware-cli a public client without a client secret.",
                error.Hint);
        }
    }

    [Theory]
    [InlineData(nameof(SignInMethod.Paste), "the authorization code flow with PKCE")]
    [InlineData(nameof(SignInMethod.Device), "the device authorization grant")]
    public void Unauthorized_client_names_the_grant(string method, string grant)
    {
        CliException error = TokenErrors.ForExchange(Error("unauthorized_client"), Server, Enum.Parse<SignInMethod>(method), Scopes);

        Assert.Equal("The identity provider does not let client kyberware-cli use this kind of sign-in (unauthorized_client).", error.Message);
        Assert.Equal("Ask the identity provider's administrator to allow " + grant + " for client kyberware-cli.", error.Hint);
    }

    [Fact]
    public void Invalid_scope_names_the_scopes()
    {
        CliException error = TokenErrors.ForExchange(Error("invalid_scope"), Server, SignInMethod.Browser, Scopes);

        Assert.Equal("The identity provider refused the scopes openid profile offline_access (invalid_scope).", error.Message);
        Assert.Equal(
            "Ask the server operator to check Kyberware:Identity:Oidc:Scopes, or the identity provider's administrator to allow these"
                + " scopes for client kyberware-cli.",
            error.Hint);
    }

    [Fact]
    public void Another_error_is_shown_with_its_description_sanitized_and_shortened()
    {
        CliException plain = TokenErrors.ForExchange(Error("temporarily_unavailable"), Server, SignInMethod.Browser, Scopes);
        CliException described = TokenErrors.ForExchange(
            Error("server_error", "Broken\u001b[31m backend\nsecond line " + new string('x', 300)),
            Server,
            SignInMethod.Browser,
            Scopes);

        Assert.Equal("The identity provider refused the sign-in: temporarily_unavailable.", plain.Message);
        Assert.Equal("Ask the identity provider's administrator to check client kyberware-cli.", plain.Hint);
        Assert.StartsWith("The identity provider refused the sign-in: server_error: Broken�[31m backend.", described.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("second line", described.Message, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', described.Message);
    }

    [Fact]
    public void A_long_description_is_cut_to_200_characters()
    {
        Assert.Equal("e: " + new string('d', 199) + "…", TokenErrors.Described("e", new string('d', 250)));
    }

    private static OidcFormAnswer Error(string error, string? description = null)
    {
        Dictionary<string, string> body = new(StringComparer.Ordinal) { ["error"] = error };
        if (description is not null)
        {
            body["error_description"] = description;
        }

        return new OidcFormAnswer((int)HttpStatusCode.BadRequest, JsonSerializer.SerializeToElement(body));
    }
}
