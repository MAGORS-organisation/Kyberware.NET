using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Kyberware.Cli.Credentials.Oidc;

namespace Kyberware.Cli.Tests.Credentials.Oidc;

public sealed class JwtPayloadTests
{
    [Fact]
    public void A_payload_is_read_with_and_without_padding()
    {
        string payload = Base64Url.EncodeToString(Encoding.UTF8.GetBytes("""{"sub":"abc"}"""));

        Assert.True(JwtPayload.TryRead("eyJhbGciOiJub25lIn0." + payload + ".", out JsonElement unpadded));
        Assert.True(JwtPayload.TryRead("eyJhbGciOiJub25lIn0." + payload + "==.", out JsonElement padded));
        Assert.Equal("abc", unpadded.GetProperty("sub").GetString());
        Assert.Equal("abc", padded.GetProperty("sub").GetString());
    }

    [Theory]
    [InlineData("eyJhbGciOiJub25lIn0..sig")]
    [InlineData("eyJhbGciOiJub25lIn0.eyJzdWIiOiJ4In0")]
    [InlineData("eyJhbGciOiJub25lIn0.not+base64.sig")]
    [InlineData("eyJhbGciOiJub25lIn0.bm90IGpzb24.sig")]
    public void A_token_without_a_readable_payload_object_is_not_read(string token)
    {
        Assert.False(JwtPayload.TryRead(token, out _));
        Assert.False(JwtPayload.LooksLikeJwt(token));
    }

    [Fact]
    public void A_payload_over_64_KiB_is_not_read()
    {
        JsonObject claims = new() { ["pad"] = new string('x', JwtPayload.MaxPayloadBytes) };

        Assert.False(JwtPayload.TryRead(OidcFixtures.Jwt(claims), out _));
    }

    [Fact]
    public void A_token_with_an_empty_header_is_not_a_JWT()
    {
        Assert.False(JwtPayload.LooksLikeJwt("." + OidcFixtures.AccessToken().Split('.')[1] + "."));
        Assert.True(JwtPayload.LooksLikeJwt(OidcFixtures.AccessToken()));
    }

    [Fact]
    public void The_audience_is_a_string_or_an_array()
    {
        Assert.Equal(["api"], JwtPayload.Audiences(Payload(new JsonObject { ["aud"] = "api" })));
        Assert.Equal(["api", "cli"], JwtPayload.Audiences(Payload(new JsonObject { ["aud"] = new JsonArray("api", "cli") })));
        Assert.Empty(JwtPayload.Audiences(Payload(new JsonObject { ["sub"] = "x" })));
    }

    [Fact]
    public void The_account_is_the_first_of_email_preferred_username_name_upn_and_sub()
    {
        Assert.Equal(
            "alice@example.com",
            JwtPayload.Account(Payload(new JsonObject { ["sub"] = "s", ["name"] = "Alice", ["email"] = " alice@example.com " })));
        Assert.Equal("alice", JwtPayload.Account(Payload(new JsonObject { ["sub"] = "s", ["preferred_username"] = "alice", ["email"] = " " })));
        Assert.Equal("Alice A", JwtPayload.Account(Payload(new JsonObject { ["sub"] = "s", ["name"] = "Alice A" })));
        Assert.Equal("a@corp", JwtPayload.Account(Payload(new JsonObject { ["sub"] = "s", ["upn"] = "a@corp" })));
        Assert.Equal("s", JwtPayload.Account(Payload(new JsonObject { ["sub"] = "s" })));
        Assert.Null(JwtPayload.Account(Payload(new JsonObject { ["aud"] = "x" })));
    }

    [Fact]
    public void The_account_is_sanitized_and_shortened()
    {
        string account = JwtPayload.Account(Payload(new JsonObject { ["email"] = "a\u001bb" + new string('c', 300) }))!;

        Assert.StartsWith("a�b", account, StringComparison.Ordinal);
        Assert.Equal(200, account.Length);
    }

    [Fact]
    public void The_highest_known_role_wins_ignoring_case_in_lower_case()
    {
        Assert.Equal("admin", JwtPayload.Role(Payload(new JsonObject { ["kyberware_role"] = new JsonArray("viewer", " ADMIN ", "editor") })));
        Assert.Equal("owner", JwtPayload.Role(Payload(new JsonObject { ["kyberware_role"] = "Owner" })));
        Assert.Null(JwtPayload.Role(Payload(new JsonObject { ["kyberware_role"] = "superuser" })));
        Assert.Null(JwtPayload.Role(Payload(new JsonObject { ["role"] = "owner" })));
    }

    private static JsonElement Payload(JsonObject claims)
    {
        Assert.True(JwtPayload.TryRead(OidcFixtures.Jwt(claims), out JsonElement payload));
        return payload;
    }
}
