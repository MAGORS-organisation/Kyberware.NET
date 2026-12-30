using System.Text.Json.Nodes;

using Kyberware.Cli.Commands.Webhooks.Deliveries;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Tests.Commands.Webhooks.Deliveries;

public sealed class DeliveryTextTests
{
    private const string NoPublicAddress = "The host does not resolve, or not all of its addresses are public.";

    private const string InternalHost = "The destination host is an internal name and is never a permitted target.";

    [Fact]
    public void A_status_code_is_the_reason()
    {
        Assert.Equal("HTTP 503", DeliveryText.Reason(503, "The endpoint answered 503 Service Unavailable.", shorten: true));
        Assert.Null(DeliveryText.Reason(null, null, shorten: true));
        Assert.Null(DeliveryText.Reason(null, "  ", shorten: true));
    }

    [Theory]
    [InlineData("The subscription is no longer active.", "webhook removed")]
    [InlineData("The subscription this delivery belongs to no longer exists.", "webhook no longer exists")]
    [InlineData("The subscription secret could not be decrypted; the delivery was not sent.", "the server cannot read the webhook's secret")]
    [InlineData("The destination URL is not a permitted target.", "the server's rules no longer allow this address")]
    [InlineData(InternalHost, "the host is an internal name, which the server refuses")]
    [InlineData(InternalHost + " (hooks.example.com:443)", "the host is an internal name, which the server refuses")]
    [InlineData(NoPublicAddress, "the host does not resolve, or it has no public address")]
    [InlineData(NoPublicAddress + " (hooks.example.com:443)", "the host does not resolve, or it has no public address")]
    [InlineData(NoPublicAddress + " ([2001:db8::1]:8443)", "the host does not resolve, or it has no public address")]
    [InlineData("The destination resolves only to addresses that are not permitted targets. (hooks.example.com:443)", "the host has no public address, so the server refuses it")]
    public void Known_server_texts_are_told_in_cli_words_that_are_never_cut(string error, string words)
    {
        Assert.Equal(words, DeliveryText.Reason(null, error, shorten: true));
        Assert.Equal(words, DeliveryText.Reason(null, error, shorten: false));
    }

    [Theory]
    [InlineData("The subscription is no longer active. (hooks.example.com:443)")]
    [InlineData(NoPublicAddress + " (hooks.example.com)")]
    [InlineData(NoPublicAddress + " (hooks.example.com:443) and more")]
    public void Only_the_guard_texts_take_the_host_and_port_suffix(string error)
    {
        Assert.Equal(error, DeliveryText.Reason(null, error, shorten: false));
    }

    [Fact]
    public void A_long_error_is_cut_at_60_characters_in_a_table_only()
    {
        string error = "The endpoint did not answer within 10 seconds, so the attempt was abandoned by the worker.";

        string cut = DeliveryText.Reason(null, error, shorten: true)!;

        Assert.Equal(60, cut.Length);
        Assert.Equal(error[..59] + "…", cut);
        Assert.Equal(error, DeliveryText.Reason(null, error, shorten: false));
        Assert.Equal("The endpoint did not answer.", DeliveryText.Reason(null, "The endpoint did not answer.", shorten: true));
    }

    [Fact]
    public void An_error_is_made_visible()
    {
        Assert.Equal("bad\uFFFDanswer\uFFFD", DeliveryText.Reason(null, "bad\u001banswer\u202E", shorten: true));
    }

    [Theory]
    [InlineData(NoPublicAddress, true)]
    [InlineData(NoPublicAddress + " (hooks.example.com:443)", true)]
    [InlineData(InternalHost, true)]
    [InlineData(InternalHost + " (hooks.internal:443)", true)]
    [InlineData("The destination URL is not a permitted target.", false)]
    [InlineData("The endpoint did not answer within 10 seconds.", false)]
    [InlineData(null, false)]
    public void A_refused_host_is_one_of_the_two_guard_texts(string? error, bool refused)
    {
        Assert.Equal(refused, DeliveryText.IsRefusedHost(error));
    }

    [Fact]
    public void Each_state_has_its_result()
    {
        Assert.Equal("HTTP 200", Result(WebhookFixtures.Delivered()));
        Assert.Equal("HTTP 503 · try 3 at 2026-12-05 21:15", Result(WebhookFixtures.Retrying()));
        Assert.Equal("HTTP 503 · try 3 soon", Result(WebhookFixtures.Retrying(nextAttemptAt: null)));
        Assert.Equal("-", Result(WebhookFixtures.Waiting(WebhookFixtures.RetryingId)));
        Assert.Equal("HTTP 410 · 1 attempt", Result(WebhookFixtures.GivenUp()));
        Assert.Equal("HTTP 410 · 6 attempts", Result(WebhookFixtures.GivenUp(attempt: 6)));
    }

    [Fact]
    public void Results_without_a_status_use_the_error()
    {
        JsonObject givenUp = WebhookFixtures.DeliveryObject(WebhookFixtures.GivenUpId, status: "dead", attempt: 1, lastError: "The subscription is no longer active.");
        JsonObject retrying = WebhookFixtures.DeliveryObject(
            WebhookFixtures.RetryingId,
            status: "pending",
            attempt: 4,
            lastError: NoPublicAddress + " (hooks.example.com:443)",
            nextAttemptAt: "2026-12-05T22:00:00+00:00");
        JsonObject deliveredWithoutCode = WebhookFixtures.DeliveryObject(WebhookFixtures.DeliveredId, status: "delivered");
        JsonObject failed = WebhookFixtures.DeliveryObject(WebhookFixtures.DeliveredId, status: "failed", lastError: "Refused.");
        JsonObject unknown = WebhookFixtures.DeliveryObject(WebhookFixtures.DeliveredId, status: "paused");

        Assert.Equal("webhook removed · 1 attempt", Result(givenUp));
        Assert.Equal("the host does not resolve, or it has no public address · try 5 at 2026-12-05 22:00", Result(retrying));
        Assert.Equal("-", Result(deliveredWithoutCode));
        Assert.Equal("Refused.", Result(failed));
        Assert.Equal("-", Result(unknown));
        Assert.Equal("1 attempt", Result(WebhookFixtures.DeliveryObject(WebhookFixtures.GivenUpId, status: "dead")));
    }

    [Fact]
    public void The_webhook_cell_names_the_address_and_a_removed_or_unknown_webhook()
    {
        Dictionary<Guid, WebhookResponse> webhooks = new()
        {
            [Guid.Parse(WebhookFixtures.ActiveId)] = Read<WebhookResponse>(WebhookFixtures.WebhookObject()),
            [Guid.Parse(WebhookFixtures.RemovedId)] = Read<WebhookResponse>(WebhookFixtures.RemovedObject()),
        };

        Assert.Equal("hooks.example.com/kyberware", DeliveryText.WebhookCell(Delivery(WebhookFixtures.Delivered()), webhooks));
        Assert.Equal(
            "hooks.example.com/kyberware (removed)",
            DeliveryText.WebhookCell(Delivery(WebhookFixtures.Delivered(subscriptionId: WebhookFixtures.RemovedId)), webhooks));
        Assert.Equal(
            "webhook 6f3b0c24",
            DeliveryText.WebhookCell(Delivery(WebhookFixtures.Delivered(subscriptionId: WebhookFixtures.OtherId)), webhooks));
    }

    [Fact]
    public void The_csv_columns_say_webhook_never_subscription()
    {
        Dictionary<Guid, WebhookResponse> webhooks = new();
        IReadOnlyList<Column<WebhookDeliveryResponse>> columns = DeliveryColumns.Csv(webhooks, payload: false);
        IReadOnlyList<Column<WebhookDeliveryResponse>> withPayload = DeliveryColumns.Csv(webhooks, payload: true);

        Assert.Equal(
            "id,webhook_id,url,event,status,state,attempt,response_code,last_error,next_attempt_at,created_at,delivered_at",
            string.Join(',', columns.Select(column => column.Header)));
        Assert.Equal("payload", withPayload[^1].Header);
        Assert.DoesNotContain(withPayload, column => column.Header.Contains("subscription", StringComparison.Ordinal));
    }

    [Fact]
    public void The_replay_row_joins_the_ids_with_semicolons()
    {
        WebhookDeliveryReplayResponse response = new()
        {
            ReplayedCount = 2,
            DeliveryIds = [Guid.Parse(WebhookFixtures.RetryingId), Guid.Parse(WebhookFixtures.GivenUpId)],
        };

        IReadOnlyList<(string Label, string? Value)> row = DeliveryColumns.ReplayRow(response);

        Assert.Equal(
            [("replayed_count", (string?)"2"), ("delivery_ids", WebhookFixtures.RetryingId + ";" + WebhookFixtures.GivenUpId)],
            row);
    }

    private static string Result(JsonObject delivery) => DeliveryText.Result(Delivery(delivery), TimeZoneInfo.Utc);

    private static WebhookDeliveryResponse Delivery(JsonObject delivery) => Read<WebhookDeliveryResponse>(delivery);

    private static T Read<T>(JsonObject json) => WorkspaceFixtures.Read<T>(json);
}
