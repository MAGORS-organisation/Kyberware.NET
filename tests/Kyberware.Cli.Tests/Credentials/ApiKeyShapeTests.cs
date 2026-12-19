using Kyberware.Cli.Credentials;

namespace Kyberware.Cli.Tests.Credentials;

public sealed class ApiKeyShapeTests
{
    private const string Secret = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefg";

    [Theory]
    [InlineData("kyberware_AbCd1234_" + Secret, "AbCd1234")]
    [InlineData("acme_Zz009988_" + Secret, "Zz009988")]
    public void Reads_the_prefix_whatever_the_name_field(string key, string prefix)
    {
        Assert.True(ApiKeyShape.TryGetPrefix(key, out string? actual));
        Assert.Equal(prefix, actual);
        Assert.Equal(prefix, ApiKeyShape.RequirePrefix(key));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("kyberware_AbCd1234")]
    [InlineData("kyberware_AbCd1234_" + Secret + "_extra")]
    [InlineData("kyberware_AbCd123_" + Secret)]
    [InlineData("kyberware_AbCd12345_" + Secret)]
    [InlineData("kyberware_AbCd1234_" + Secret + "h")]
    [InlineData("kyberware_AbCd-234_" + Secret)]
    [InlineData("_AbCd1234_" + Secret)]
    [InlineData("kyber ware_AbCd1234_" + Secret)]
    public void Refuses_anything_else(string? key)
    {
        Assert.False(ApiKeyShape.TryGetPrefix(key, out _));
        CliException ex = Assert.Throws<CliException>(() => ApiKeyShape.RequirePrefix(key));
        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.DoesNotContain(Secret, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("kyberware_AbCd1234_" + Secret, true)]
    [InlineData("--server=kyberware_AbCd1234_" + Secret, true)]
    [InlineData("kyberware_AbCd1234_short", false)]
    [InlineData("profile", false)]
    [InlineData("my_profile_name", false)]
    public void Recognises_tokens_to_hide(string token, bool expected)
    {
        Assert.Equal(expected, ApiKeyShape.LooksLikeKey(token));
    }

    [Fact]
    public void A_key_is_redacted_wherever_it_stands()
    {
        Assert.Equal(
            "unknown option '--key=[redacted]'",
            ApiKeyShape.RedactKeys("unknown option '--key=kyberware_AbCd1234_" + Secret + "'"));
    }

    [Theory]
    [InlineData(Jwt, "[redacted]")]
    [InlineData("--token=" + Jwt, "--token=[redacted]")]
    [InlineData("'" + Jwt + "' is not a link", "'[redacted]' is not a link")]
    [InlineData("eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiJqYW5hIn0.", "[redacted]")]
    [InlineData("eyJhbGci_-iJSUzI1NiJ9.eyJzdWIi_-Ij_YW5h_IiwiYWNyIjoiMSJ9.c2ln", "[redacted]")]
    public void A_sign_in_token_is_redacted(string text, string expected)
    {
        Assert.Equal(expected, ApiKeyShape.RedactKeys(text));
    }

    [Theory]
    [InlineData("eyJ")]
    [InlineData("eyJ.eyJ.eyJ")]
    [InlineData("eyJhbGciOi.short.sig")]
    [InlineData("eyJhbG.eyJzdWIiOiJqYW5hIn0.c2ln")]
    [InlineData("eyJhbGciOiJSUzI1NiJ9")]
    [InlineData("eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiJqYW5hIn0")]
    [InlineData("autumn-sale.example.com")]
    public void Texts_that_are_not_tokens_stay(string text)
    {
        Assert.Equal(text, ApiKeyShape.RedactKeys(text));
    }

    /// <summary>A JWT-shaped sign-in token: header, payload and signature in base64url.</summary>
    private const string Jwt =
        "eyJhbGciOiJSUzI1NiIsImtpZCI6InRlc3QifQ.eyJzdWIiOiJqYW5hIiwiaXNzIjoiaHR0cHM6Ly9pZC5leGFtcGxlLmNvbSJ9.c2lnbmF0dXJlLW9ubHktZm9yLXRlc3Rz";
}
