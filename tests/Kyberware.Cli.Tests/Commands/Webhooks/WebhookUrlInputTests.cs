using Kyberware.Cli.Commands.Webhooks;

namespace Kyberware.Cli.Tests.Commands.Webhooks;

public sealed class WebhookUrlInputTests
{
    [Theory]
    [InlineData("https://hooks.example.com/kyberware")]
    [InlineData("  https://hooks.example.com/kyberware  ")]
    [InlineData("http://10.0.0.5:8080/hook")]
    [InlineData("HTTPS://hooks.example.com/kyberware?token=x")]
    public void A_web_address_is_accepted_trimmed(string text)
    {
        Uri url = WebhookUrlInput.Parse(text);

        Assert.Equal(text.Trim(), url.OriginalString);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void An_empty_address_asks_for_one(string? text)
    {
        CliException ex = Assert.Throws<CliException>(() => WebhookUrlInput.Parse(text));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal("Name the address that receives the events, for example https://hooks.example.com/kyberware.", ex.Message);
    }

    [Fact]
    public void An_address_of_2048_characters_is_accepted_and_one_more_is_refused()
    {
        string prefix = "https://hooks.example.com/";
        string longest = prefix + new string('a', 2048 - prefix.Length);

        Assert.Equal(longest, WebhookUrlInput.Parse(longest).OriginalString);
        CliException ex = Assert.Throws<CliException>(() => WebhookUrlInput.Parse(longest + "a"));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal("The address is longer than the 2048 characters the server accepts.", ex.Message);
        Assert.Equal("Use a shorter address.", ex.Hint);
    }

    [Theory]
    [InlineData("https://hooks.example.com/my hook", "\"https://hooks.example.com/my hook\" is not a web address: it holds a space or a control character.")]
    [InlineData("https://hooks.example.com/\u001bhook", "\"https://hooks.example.com/\uFFFDhook\" is not a web address: it holds a space or a control character.")]
    public void White_space_or_a_control_character_inside_is_refused(string text, string message)
    {
        CliException ex = Assert.Throws<CliException>(() => WebhookUrlInput.Parse(text));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal(message, ex.Message);
        Assert.Equal("Use an address such as https://hooks.example.com/kyberware.", ex.Hint);
    }

    [Theory]
    [InlineData("ftp://hooks.example.com/kyberware")]
    [InlineData("hooks.example.com/kyberware")]
    [InlineData("/kyberware")]
    [InlineData("mailto:hooks@example.com")]
    public void Anything_but_an_absolute_http_address_is_refused(string text)
    {
        CliException ex = Assert.Throws<CliException>(() => WebhookUrlInput.Parse(text));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal("\"" + text + "\" is not a web address.", ex.Message);
        Assert.Equal("Use an HTTPS address such as https://hooks.example.com/kyberware.", ex.Hint);
    }

    [Theory]
    [InlineData("https://user:secret@hooks.example.com/kyberware")]
    [InlineData("https://user@hooks.example.com/kyberware")]
    public void User_information_is_refused(string text)
    {
        CliException ex = Assert.Throws<CliException>(() => WebhookUrlInput.Parse(text));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal("The address holds a user name or password, which every key that may read webhooks would see.", ex.Message);
        Assert.Equal("Leave them out, and let the endpoint check the Kyberware-Signature header instead.", ex.Hint);
        Assert.DoesNotContain("secret", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_pasted_key_is_redacted_in_the_echo()
    {
        CliException ex = Assert.Throws<CliException>(() => WebhookUrlInput.Parse("https://hooks.example.com/" + CliHarness.ApiKey + " x"));

        Assert.Equal(
            "\"https://hooks.example.com/[redacted] x\" is not a web address: it holds a space or a control character.",
            ex.Message);
    }
}
