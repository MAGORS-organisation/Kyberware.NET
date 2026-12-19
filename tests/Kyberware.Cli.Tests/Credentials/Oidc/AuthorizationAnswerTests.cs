using Kyberware.Cli.Credentials.Oidc;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Tests.Commands;

namespace Kyberware.Cli.Tests.Credentials.Oidc;

public sealed class AuthorizationAnswerTests
{
    private static readonly Uri RedirectUri = new("http://127.0.0.1:53682/callback");

    [Fact]
    public void A_code_answer_is_read()
    {
        AuthorizationAnswer? answer = AuthorizationAnswer.Parse(
            new Uri("http://127.0.0.1:53682/callback?code=c%2B1&state=s1&iss=https%3A%2F%2Flogin.example.com"),
            RedirectUri);

        Assert.NotNull(answer);
        Assert.Equal("s1", answer.State);
        Assert.Equal("c+1", answer.Code);
        Assert.Null(answer.Error);
        Assert.Equal("https://login.example.com", answer.Issuer);
    }

    [Fact]
    public void An_error_answer_is_read_with_its_description()
    {
        AuthorizationAnswer? answer = AuthorizationAnswer.Parse(
            new Uri("http://127.0.0.1:53682/callback?error=access_denied&error_description=User+said+no&state=s1"),
            RedirectUri);

        Assert.NotNull(answer);
        Assert.Null(answer.Code);
        Assert.Equal("access_denied", answer.Error);
        Assert.Equal("User said no", answer.ErrorDescription);
    }

    [Theory]
    [InlineData("https://127.0.0.1:53682/callback?code=c&state=s")]
    [InlineData("http://localhost:53682/callback?code=c&state=s")]
    [InlineData("http://127.0.0.1:53683/callback?code=c&state=s")]
    [InlineData("http://127.0.0.1:53682/other?code=c&state=s")]
    [InlineData("http://127.0.0.1:53682/callback?code=c")]
    [InlineData("http://127.0.0.1:53682/callback")]
    public void Another_address_or_a_missing_state_is_no_answer(string address)
    {
        Assert.Null(AuthorizationAnswer.Parse(new Uri(address), RedirectUri));
    }

    [Fact]
    public void ToString_never_shows_the_code()
    {
        AuthorizationAnswer answer = new("s", "sEcReT-cOdE", null, null, "https://login.example.com");

        Assert.DoesNotContain("sEcReT-cOdE", answer.ToString(), StringComparison.Ordinal);
        Assert.Contains("HasCode = true", answer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_pasted_address_without_its_scheme_is_read_and_wrong_ones_are_warned_about_without_echo()
    {
        ScriptedPrompt prompt = new();
        prompt.Answers.Enqueue("not an address with code=sEcReT1");
        prompt.Answers.Enqueue("http://127.0.0.1:53682/callback?code=sEcReT2&state=another");
        prompt.Answers.Enqueue("  127.0.0.1:53682/callback?code=sEcReT3&state=mine  ");
        using CliHarness cli = new();
        CliContext context = cli.CreateContext("login");

        AuthorizationAnswer answer = await BrowserSignIn.PasteAsync(prompt, context.Output, RedirectUri, "mine", TestContext.Current.CancellationToken);

        Assert.Equal("sEcReT3", answer.Code);
        Assert.Equal(Enumerable.Repeat(BrowserSignIn.PasteQuestion, 3), prompt.Questions);
        Assert.Equal(
            [
                "! That is not the address the browser ended on: it starts with http://127.0.0.1:53682/callback.",
                "! That address belongs to another sign-in. Paste the address from the sign-in started here.",
            ],
            cli.StderrLines);
        Assert.DoesNotContain("sEcReT", cli.Stdout + cli.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Texts_of_the_identity_provider_are_shown_on_one_line_sanitized_and_shortened()
    {
        Assert.Equal("first � line", OidcText.Shown("first \u001b line\nsecond line"));
        string shown = OidcText.Shown(new string('x', 250));
        Assert.Equal(200, shown.Length);
        Assert.EndsWith("…", shown, StringComparison.Ordinal);
        Assert.Equal(new string('y', 200), OidcText.Shown(new string('y', 200)));
        Assert.Equal(TerminalText.Replacement + "x", OidcText.Shown("\u0007x"));
    }
}
