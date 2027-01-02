using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Cli.Credentials;
using Kyberware.Cli.Credentials.Oidc;

namespace Kyberware.Cli.Tests.Credentials.Oidc;

public sealed class OidcTokensTests
{
    private static readonly DateTimeOffset ReceivedAt = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static readonly ServerSignIn Server =
        new(new Uri(OidcFixtures.Authority), OidcFixtures.ClientId, OidcFixtures.Audience, ["openid"]);

    [Theory]
    [InlineData("Bearer")]
    [InlineData("bearer")]
    [InlineData(null)]
    public void Bearer_tokens_and_answers_without_a_type_are_accepted(string? type)
    {
        string access = OidcFixtures.AccessToken();

        OidcTokens tokens = Read(OidcFixtures.TokenAnswer(access, tokenType: type));

        Assert.Equal(access, tokens.AccessToken);
        Assert.Equal(OidcFixtures.RefreshToken, tokens.RefreshToken);
        Assert.Equal(ReceivedAt.AddSeconds(300), tokens.ExpiresAt);
    }

    [Fact]
    public void A_DPoP_token_is_refused()
    {
        CliException error = Assert.Throws<CliException>(() => Read(OidcFixtures.TokenAnswer(OidcFixtures.AccessToken(), tokenType: "DPoP")));

        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Equal("The identity provider issued a DPoP token, but the Kyberware server accepts only Bearer tokens.", error.Message);
        Assert.Equal("Ask the identity provider's administrator to issue Bearer access tokens for client kyberware-cli.", error.Hint);
    }

    [Fact]
    public void An_answer_without_an_access_token_is_refused()
    {
        CliException error = Assert.Throws<CliException>(() => Read("""{"token_type":"Bearer"}"""));

        Assert.Equal("The identity provider's answer carries no access token.", error.Message);
        Assert.Equal("Ask the identity provider's administrator to check client kyberware-cli.", error.Hint);
    }

    [Theory]
    [InlineData("opaque-reference-token-0123456789")]
    [InlineData("eyJhbGciOiJSU0EtT0FFUCJ9.a.b.c.d")]
    [InlineData("eyJhbGciOiJub25lIn0.eyJzdWIiOiJ4In0.sig with space")]
    [InlineData("eyJhbGciOiJub25lIn0.WzEsMl0.")]
    public void An_access_token_that_is_not_a_header_safe_signed_JWT_is_refused(string access)
    {
        CliException error = Assert.Throws<CliException>(() => Read(OidcFixtures.TokenAnswer(access)));

        Assert.Equal(
            "The identity provider issued an access token that is not a signed JWT, and the Kyberware server accepts only JWT access"
                + " tokens.",
            error.Message);
        Assert.Equal(
            "Ask the identity provider's administrator to issue JWT access tokens for the audience https://go.example.test (some providers do"
                + " that only when an API with that identifier is registered).",
            error.Hint);
    }

    [Fact]
    public void A_profile_without_an_audience_gets_the_hint_for_the_Kyberware_server()
    {
        CliException error = Assert.Throws<CliException>(
            () => OidcTokens.Read(Answer(OidcFixtures.TokenAnswer("opaque")), ReceivedAt, Server with { Audience = string.Empty }, null));

        Assert.Equal("Ask the identity provider's administrator to issue JWT access tokens for the Kyberware server.", error.Hint);
    }

    [Fact]
    public void Expires_in_as_a_string_is_read()
    {
        JsonObject answer = JsonNode.Parse(OidcFixtures.TokenAnswer(OidcFixtures.AccessToken(), expiresIn: null))!.AsObject();
        answer["expires_in"] = "120";

        Assert.Equal(ReceivedAt.AddSeconds(120), Read(answer.ToJsonString()).ExpiresAt);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    [InlineData(315_360_001L)]
    public void Without_a_believable_expires_in_the_exp_claim_counts(long? expiresIn)
    {
        DateTimeOffset exp = ReceivedAt.AddMinutes(30);

        OidcTokens tokens = Read(OidcFixtures.TokenAnswer(OidcFixtures.AccessToken(exp: OidcFixtures.Unix(exp)), expiresIn: expiresIn));

        Assert.Equal(exp, tokens.ExpiresAt);
    }

    [Fact]
    public void Without_expires_in_and_exp_the_expiry_is_not_known()
    {
        Assert.Null(Read(OidcFixtures.TokenAnswer(OidcFixtures.AccessToken(), expiresIn: null)).ExpiresAt);
    }

    [Fact]
    public void On_renewal_a_missing_refresh_token_keeps_the_previous_one()
    {
        OidcTokens tokens = OidcTokens.Read(
            Answer(OidcFixtures.TokenAnswer(OidcFixtures.AccessToken(), refresh: null)),
            ReceivedAt,
            Server,
            "previous-refresh");

        Assert.Equal("previous-refresh", tokens.RefreshToken);
    }

    [Theory]
    [InlineData("")]
    [InlineData("café-refresh")]
    [InlineData("line\nbreak")]
    public void A_refresh_token_that_is_not_printable_ascii_counts_as_none(string refresh)
    {
        Assert.Null(Read(OidcFixtures.TokenAnswer(OidcFixtures.AccessToken(), refresh: refresh)).RefreshToken);
    }

    [Fact]
    public void Tokens_exactly_at_the_limit_are_accepted_and_one_more_character_is_refused()
    {
        string access = OidcFixtures.AccessToken();
        string fits = new('r', OidcConstants.MaxTokenCharacters - access.Length);

        OidcTokens tokens = Read(OidcFixtures.TokenAnswer(access, refresh: fits));
        CliException error = Assert.Throws<CliException>(() => Read(OidcFixtures.TokenAnswer(access, refresh: fits + "r")));
        OidcTokens uncheckedTokens = OidcTokens.Read(
            Answer(OidcFixtures.TokenAnswer(access, refresh: fits + "r")), ReceivedAt, Server, null, checkSize: false);

        Assert.Equal(fits, tokens.RefreshToken);
        Assert.Equal(ExitCodes.InvalidData, error.ExitCode);
        Assert.Equal(
            "The tokens from the identity provider are too long to store: 15,201 characters, and the limit is 15,200.",
            error.Message);
        Assert.Equal("Ask the identity provider's administrator to issue smaller tokens, for example without group claims.", error.Hint);
        Assert.NotNull(uncheckedTokens.RefreshToken);
    }

    [Fact]
    public void The_chunk_length_follows_the_credential_limit_and_is_at_least_256()
    {
        Assert.Equal(Math.Min(1900, CredentialSecrets.MaxLength - 9), OidcConstants.ChunkLength);
        Assert.True(OidcConstants.ChunkLength >= 256);
        Assert.Equal(OidcConstants.MaxChunks * OidcConstants.ChunkLength, OidcConstants.MaxTokenCharacters);
    }

    [Fact]
    public void ToString_never_shows_a_token()
    {
        string access = OidcFixtures.AccessToken();
        OidcTokens tokens = Read(OidcFixtures.TokenAnswer(access, idToken: OidcFixtures.IdToken("n")));

        Assert.DoesNotContain(access, tokens.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(OidcFixtures.RefreshToken, tokens.ToString(), StringComparison.Ordinal);
        Assert.Contains("HasRefreshToken = true", tokens.ToString(), StringComparison.Ordinal);
    }

    private static OidcTokens Read(string json) => OidcTokens.Read(Answer(json), ReceivedAt, Server, null);

    private static OidcFormAnswer Answer(string json) => new((int)HttpStatusCode.OK, JsonElement.Parse(json));
}
