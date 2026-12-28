using Kyberware.Cli.Commands.Webhooks;

namespace Kyberware.Cli.Tests.Commands.Webhooks;

public sealed class WebhookReferenceTests
{
    [Theory]
    [InlineData(WebhookFixtures.ActiveId, "Id")]
    [InlineData(" " + WebhookFixtures.ActiveId + " ", "Id")]
    [InlineData("https://hooks.example.com/kyberware", "Url")]
    [InlineData("HTTPS://hooks.example.com", "Url")]
    [InlineData("hooks.example.com/kyberware", "Address")]
    [InlineData("hooks.example.com", "Address")]
    [InlineData("hooks:8443", "Address")]
    [InlineData("localhost/x", "Address")]
    [InlineData("localhost", "Address")]
    [InlineData("n8n", "Address")]
    [InlineData("my_service", "Address")]
    [InlineData("1c4b7a90", "Short")]
    [InlineData("1C4B7A90", "Short")]
    [InlineData("6e8d-1c4b7a90", "Short")]
    public void Each_kind_is_recognized_in_the_order_of_the_spec(string text, string kindName)
    {
        WebhookReferenceKind kind = Enum.Parse<WebhookReferenceKind>(kindName);

        WebhookReference reference = WebhookReference.Parse(text);

        Assert.Equal(kind, reference.Kind);
        Assert.Equal(text.Trim(), reference.Text);
        Assert.Equal(kind == WebhookReferenceKind.Id, reference.Id is not null);
    }

    [Fact]
    public void A_whole_id_carries_the_id()
    {
        Assert.Equal(Guid.Parse(WebhookFixtures.ActiveId), WebhookReference.Parse(WebhookFixtures.ActiveId).Id);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void An_empty_reference_asks_for_an_id_or_a_url(string? text)
    {
        CliException ex = Assert.Throws<CliException>(() => WebhookReference.Parse(text));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal("Name the webhook by its id or its URL, for example https://hooks.example.com/kyberware.", ex.Message);
        Assert.Null(ex.Hint);
    }

    [Theory]
    [InlineData("1c4b")]
    [InlineData("1c4b7a9")]
    [InlineData("1c-4b")]
    public void Too_few_hex_digits_ask_for_the_last_8(string text)
    {
        CliException ex = Assert.Throws<CliException>(() => WebhookReference.Parse(text));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal("Name the webhook by its id or at least the last 8 characters of it.", ex.Message);
    }

    [Fact]
    public void Anything_else_is_neither_an_id_nor_a_url()
    {
        CliException ex = Assert.Throws<CliException>(() => WebhookReference.Parse("my webhook"));

        Assert.Equal(ExitCodes.Usage, ex.ExitCode);
        Assert.Equal("\"my webhook\" is not a webhook id or URL.", ex.Message);
        Assert.Equal("`kyberware webhooks list` shows the ids and URLs.", ex.Hint);
    }

    [Fact]
    public void A_pasted_key_is_redacted_in_the_echo()
    {
        CliException ex = Assert.Throws<CliException>(() => WebhookReference.Parse(CliHarness.ApiKey));

        Assert.Equal("\"[redacted]\" is not a webhook id or URL.", ex.Message);
        Assert.DoesNotContain(CliHarness.SecretPart, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Invisible_characters_are_made_visible_in_the_echo()
    {
        CliException ex = Assert.Throws<CliException>(() => WebhookReference.Parse("hook \u202Eone"));

        Assert.Equal("\"hook \uFFFDone\" is not a webhook id or URL.", ex.Message);
    }

    [Theory]
    [InlineData("", "✗ Name the webhook by its id or its URL, for example https://hooks.example.com/kyberware.")]
    [InlineData("1c4b", "✗ Name the webhook by its id or at least the last 8 characters of it.")]
    [InlineData("my webhook", "✗ \"my webhook\" is not a webhook id or URL.")]
    public async Task A_usage_error_needs_neither_a_profile_nor_a_request(string text, string error)
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("webhooks", "test", text);

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal(error, cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
        Assert.False(cli.ConfigExists);
    }

    [Fact]
    public async Task The_webhook_option_is_read_before_the_profile_too()
    {
        using CliHarness cli = new();

        int exit = await cli.RunAsync("webhooks", "deliveries", "list", "--webhook", "1c4b");

        Assert.Equal(ExitCodes.Usage, exit);
        Assert.Equal("✗ Name the webhook by its id or at least the last 8 characters of it.", cli.StderrLines[0]);
        Assert.Empty(cli.Requests);
    }
}
