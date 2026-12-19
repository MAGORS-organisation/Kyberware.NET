using Kyberware.Cli.Credentials.Oidc;

namespace Kyberware.Cli.Tests.Credentials.Oidc;

public sealed class PkceTests
{
    [Fact]
    public void The_challenge_is_that_of_RFC_7636_appendix_B()
    {
        Assert.Equal(
            "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM",
            Pkce.ChallengeOf("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
    }

    [Fact]
    public void A_new_proof_key_has_a_43_character_verifier_and_its_challenge_in_base64url_without_padding()
    {
        Pkce first = Pkce.Create();
        Pkce second = Pkce.Create();

        Assert.Equal(43, first.Verifier.Length);
        Assert.Equal(43, first.Challenge.Length);
        Assert.Equal(Pkce.ChallengeOf(first.Verifier), first.Challenge);
        Assert.NotEqual(first.Verifier, second.Verifier);
        foreach (string value in new[] { first.Verifier, first.Challenge })
        {
            Assert.DoesNotContain('=', value);
            Assert.DoesNotContain('+', value);
            Assert.DoesNotContain('/', value);
        }

        Assert.Equal("S256", Pkce.Method);
        Assert.DoesNotContain(first.Verifier, first.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Random_tokens_and_hex_digits_have_their_lengths()
    {
        Assert.Equal(43, OidcRandom.Token().Length);
        Assert.Equal(22, OidcRandom.Token(16).Length);
        string hex = OidcRandom.Hex(16);
        Assert.Equal(16, hex.Length);
        Assert.All(hex, c => Assert.True(c is (>= '0' and <= '9') or (>= 'a' and <= 'f')));
    }
}
