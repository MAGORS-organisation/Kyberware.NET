using Kyberware.Cli.Commands.Webhooks;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Commands.Webhooks;

public sealed class WebhookTextTests
{
    [Fact]
    public void A_label_is_the_short_id_and_the_address()
    {
        Assert.Equal("1c4b7a90 (hooks.example.com/kyberware)", WebhookText.Label(Webhook()));
        Assert.Equal(
            "1c4b7a90 (hooks.example.com:8443/kyberware)",
            WebhookText.Label(Webhook(url: "https://hooks.example.com:8443/kyberware?token=secret#x")));
    }

    [Fact]
    public void A_sentence_never_shows_the_query_of_the_url()
    {
        string label = WebhookText.Label(Webhook(url: "https://hooks.example.com/kyberware?token=abc123"));

        Assert.DoesNotContain("abc123", label, StringComparison.Ordinal);
        Assert.DoesNotContain("https://", label, StringComparison.Ordinal);
    }

    [Fact]
    public void An_inactive_webhook_is_removed()
    {
        Assert.Equal("active", WebhookText.State(Webhook()));
        Assert.Equal("removed", WebhookText.State(Webhook(isActive: false)));
        Assert.Equal("active", WebhookText.ActiveWord);
        Assert.Equal("removed", WebhookText.RemovedWord);
    }

    [Fact]
    public void Events_in_a_sentence_are_joined_with_and_before_the_last()
    {
        Assert.Equal(string.Empty, WebhookText.EventSentence([]));
        Assert.Equal("attribution.created", WebhookText.EventSentence(["attribution.created"]));
        Assert.Equal("attribution.created and link.quarantined", WebhookText.EventSentence(["attribution.created", "link.quarantined"]));
        Assert.Equal(
            "attribution.created, link.quarantined and link.released",
            WebhookText.EventSentence(["attribution.created", "link.quarantined", "link.released"]));
    }

    [Fact]
    public void Events_from_the_server_are_made_visible()
    {
        Assert.Equal("link\uFFFDcreated and x\uFFFD", WebhookText.EventSentence(["link\u001bcreated", "x\u202E"]));
    }

    [Fact]
    public void Words_can_be_joined_with_or()
    {
        Assert.Equal("link.created or link.updated", WebhookText.JoinWords(["link.created", "link.updated"], " or "));
    }

    [Fact]
    public void An_echo_redacts_keys_and_reveals_hidden_characters()
    {
        Assert.Equal("[redacted]", WebhookText.Echo(CliHarness.ApiKey));
        Assert.Equal("a\uFFFDb\uFFFD", WebhookText.Echo("a\u202Eb\u0007"));
        Assert.Equal("hooks.example.com", WebhookText.Echo("hooks.example.com"));
    }

    [Fact]
    public void The_table_columns_show_the_short_id_and_the_full_url()
    {
        WebhookResponse webhook = Webhook();
        IReadOnlyList<Column<WebhookResponse>> columns = WebhookColumns.Table(TimeZoneInfo.Utc);

        Assert.Equal(["ID", "URL", "Events", "Status", "Created"], columns.Select(column => column.Header).ToArray());
        Assert.Equal(
            ["1c4b7a90", WebhookFixtures.Url, "attribution.created, link.quarantined", "active", "2026-12-01 10:00"],
            columns.Select(column => column.Value(webhook)).ToArray());
    }

    [Fact]
    public void The_csv_columns_carry_the_whole_id_and_join_the_events_with_semicolons()
    {
        WebhookResponse webhook = Webhook(isActive: false);
        IReadOnlyList<Column<WebhookResponse>> columns = WebhookColumns.Csv();

        Assert.Equal(["id", "url", "events", "active", "created_at"], columns.Select(column => column.Header).ToArray());
        Assert.Equal(
            [WebhookFixtures.ActiveId, WebhookFixtures.Url, "attribution.created;link.quarantined", "false", "2026-12-01T10:00:00.0000000+00:00"],
            columns.Select(column => column.Value(webhook)).ToArray());
    }

    [Fact]
    public void The_signing_lines_name_the_jwks_of_the_server_and_the_current_key()
    {
        Guid id = Guid.Parse("0193A7C2-9F53-7D84-BF61-3A7C2D5E8F17");
        const string Check = "To check v2 without the secret, verify it over t, a dot, the webhook id 0193a7c2-9f53-7d84-bf61-3a7c2d5e8f17,"
            + " a dot and the raw body, with the key kid from https://kyberware.example.com/.well-known/jwks.json."
            + " Store the id now, and never take it from a request.";
        IReadOnlyList<string> lines = WebhookSigningHelp.Lines(id, new Uri("https://kyberware.example.com/"), "whsk-1");

        Assert.Equal(
            [
                "Each delivery is a POST with the headers Kyberware-Event (the event) and Kyberware-Signature: t=<unix time>,"
                    + " v1=<HMAC-SHA256>, v2=<Ed25519>, kid=<key id>. Ignore a part that you do not know: a later release can add one.",
                "To check v1, decode the signing secret from base64 and compute HMAC-SHA256 over t, a dot and the raw body;"
                    + " compare in constant time and refuse a t more than 5 minutes old.",
                Check + " The current key is whsk-1.",
            ],
            lines);
        Assert.Equal(
            Check,
            WebhookSigningHelp.Lines(id, new Uri("https://kyberware.example.com"), null)[2]);
    }

    private static WebhookResponse Webhook(string id = WebhookFixtures.ActiveId, string url = WebhookFixtures.Url, bool isActive = true) =>
        WorkspaceFixtures.Read<WebhookResponse>(WebhookFixtures.WebhookObject(id, url, isActive));
}
