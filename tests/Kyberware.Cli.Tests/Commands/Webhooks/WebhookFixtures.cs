using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Http;

namespace Kyberware.Cli.Tests.Commands.Webhooks;

/// <summary>
/// Webhooks, deliveries and answers of the webhook command tests. The ids are UUID v7 as the server issues them:
/// the webhooks share their first 8 hex digits (the timestamp), so only the last 8 tell them apart.
/// </summary>
internal static class WebhookFixtures
{
    /// <summary>An active webhook; its short id is <see cref="ActiveShort"/>.</summary>
    public const string ActiveId = "0193a7c2-4b1e-7c3d-9a2f-6e8d1c4b7a90";

    public const string ActiveShort = "1c4b7a90";

    /// <summary>A removed webhook; its short id is <see cref="RemovedShort"/>.</summary>
    public const string RemovedId = "0193a7c2-6f20-7a51-8c3e-0d4f5e2a9b13";

    public const string RemovedShort = "5e2a9b13";

    /// <summary>A second active webhook; its short id is <see cref="OtherShort"/>.</summary>
    public const string OtherId = "0193a7c2-7d31-7b62-9d4f-1e5a6f3b0c24";

    public const string OtherShort = "6f3b0c24";

    /// <summary>A webhook whose id ends with the same 8 hex digits as <see cref="ActiveId"/>.</summary>
    public const string SameTailId = "0193a7c2-8e42-7c73-ae50-2f6b1c4b7a90";

    public const string Url = "https://hooks.example.com/kyberware";

    public const string Address = "hooks.example.com/kyberware";

    public const string Host = "hooks.example.com";

    /// <summary>The signing secret of a new webhook: base64 of 32 bytes. It may appear only once.</summary>
    public const string Secret = "c2lnbmluZy1zZWNyZXQtZm9yLXRlc3RzLTAxMjM0NTY=";

    public const string SigningKeyId = "whsk-2026-12";

    public const string DeliveredId = "0193a7d0-1a2b-7c3d-8e4f-3e5f7a1c2d84";

    public const string DeliveredShort = "7a1c2d84";

    public const string RetryingId = "0193a7d0-2b3c-7d4e-9f5a-4b6c8d2e3f95";

    public const string RetryingShort = "8d2e3f95";

    public const string GivenUpId = "0193a7d0-3c4d-7e5f-a06b-5d7e9f3a4b06";

    public const string GivenUpShort = "9f3a4b06";

    public const string WebhooksPath = "/api/v1/webhooks";

    public const string DeliveriesPath = "/api/v1/webhooks/deliveries";

    public const string ReplayDeadPath = "/api/v1/webhooks/deliveries/replay-dead";

    public const string Payload = """{"event":"attribution.created","id":"evt_1","occurred_at":"2026-12-05T21:13:00Z","data":{"link_id":"7319422148110589953"}}""";

    public const string ReadWebhooksError =
        "✗ This API key may not read webhooks or their deliveries: that needs an admin or owner key with the keys:read scope.";

    public const string ChangeWebhooksError =
        "✗ This API key may not add, remove, test or replay webhooks: that needs an owner key with the keys:read and keys:write scopes.";

    public const string WhoamiHint = "  `kyberware whoami` shows the key in use.";

    public static string WebhookPath(string id = ActiveId) => WebhooksPath + "/" + id;

    public static string TestPath(string id = ActiveId) => WebhookPath(id) + "/test";

    public static string ReplayPath(string id) => DeliveriesPath + "/" + id + "/replay";

    /// <summary>A webhook as <c>GET /api/v1/webhooks</c> lists it.</summary>
    public static JsonObject WebhookObject(
        string id = ActiveId,
        string url = Url,
        bool isActive = true,
        string[]? events = null,
        string createdAt = "2026-12-01T10:00:00+00:00") =>
        new()
        {
            ["id"] = id,
            ["url"] = url,
            ["event_types"] = WorkspaceFixtures.JsonStrings(events ?? ["attribution.created", "link.quarantined"]),
            ["is_active"] = isActive,
            ["created_at"] = createdAt,
        };

    public static JsonObject RemovedObject(string id = RemovedId, string url = Url) => WebhookObject(id, url, isActive: false);

    /// <summary>The answer of <c>POST /api/v1/webhooks</c>, with the signing secret.</summary>
    public static JsonObject CreatedObject(
        string id = ActiveId,
        string url = Url,
        string[]? events = null,
        string? signingKeyId = SigningKeyId)
    {
        JsonObject created = WebhookObject(id, url, isActive: true, events);
        created["secret"] = Secret;
        if (signingKeyId is not null)
        {
            created["signing_key_id"] = signingKeyId;
        }

        return created;
    }

    /// <summary>The answer of <c>POST /api/v1/webhooks/{id}/test</c>.</summary>
    public static JsonObject TestObject(string outcome, int? responseCode = null, string? error = null, int elapsedMs = 182)
    {
        JsonObject result = new()
        {
            ["delivered"] = string.Equals(outcome, "delivered", StringComparison.Ordinal),
            ["outcome"] = outcome,
            ["elapsed_ms"] = elapsedMs,
            ["payload"] = """{"event":"webhook.test","id":"evt_test","occurred_at":"2026-12-01T12:00:00Z","data":{}}""",
            ["signing_key_id"] = SigningKeyId,
        };
        if (responseCode is int code)
        {
            result["response_code"] = code;
        }

        if (error is not null)
        {
            result["error"] = error;
        }

        return result;
    }

    public static JsonObject DeliveredTest(int responseCode = 200, int elapsedMs = 182) => TestObject("delivered", responseCode, elapsedMs: elapsedMs);

    public static JsonObject RefusedTest(int responseCode, int elapsedMs = 96) =>
        TestObject("failed", responseCode, "The endpoint answered " + responseCode.ToString(CultureInfo.InvariantCulture) + ".", elapsedMs);

    public static JsonObject NoAnswerTest(string? error = "The endpoint did not answer within 10 seconds.") =>
        TestObject("failed", null, error, 10004);

    public static JsonObject UnsendableTest(string? error = "The destination URL is not a permitted target.") =>
        TestObject("unsendable", null, error, 0);

    /// <summary>
    /// A delivery, built on <see cref="WorkspaceFixtures.DeliveryObject"/>: its id, event and next attempt as given
    /// (<paramref name="nextAttemptAt"/> <see langword="null"/> leaves none).
    /// </summary>
    public static JsonObject DeliveryObject(
        string id,
        string subscriptionId = ActiveId,
        string status = "delivered",
        int attempt = 1,
        string? lastError = null,
        int? responseCode = null,
        string? nextAttemptAt = null,
        string eventType = "attribution.created",
        string createdAt = "2026-12-05T21:13:00+00:00",
        string? payload = null)
    {
        JsonObject delivery = WorkspaceFixtures.DeliveryObject(1, subscriptionId, status, attempt, lastError, responseCode, createdAt);
        delivery["id"] = id;
        delivery["event_type"] = eventType;
        delivery.Remove("next_attempt_at");
        if (nextAttemptAt is not null)
        {
            delivery["next_attempt_at"] = nextAttemptAt;
        }

        if (payload is not null)
        {
            delivery["payload"] = payload;
        }

        return delivery;
    }

    public static JsonObject Delivered(string id = DeliveredId, string subscriptionId = ActiveId, string? payload = null) =>
        DeliveryObject(id, subscriptionId, "delivered", 1, null, 200, payload: payload);

    public static JsonObject Retrying(string id = RetryingId, string subscriptionId = ActiveId, string? nextAttemptAt = "2026-12-05T21:15:00+00:00") =>
        DeliveryObject(
            id,
            subscriptionId,
            "pending",
            2,
            "The endpoint answered 503 Service Unavailable.",
            503,
            nextAttemptAt,
            createdAt: "2026-12-05T21:12:00+00:00");

    public static JsonObject Waiting(string id, string subscriptionId = ActiveId) =>
        DeliveryObject(id, subscriptionId, "pending", 0, null, null, "2026-12-05T21:14:00+00:00");

    public static JsonObject GivenUp(string id = GivenUpId, string subscriptionId = ActiveId, int attempt = 1) =>
        DeliveryObject(
            id,
            subscriptionId,
            "dead",
            attempt,
            "The endpoint answered 410 Gone.",
            410,
            eventType: "link.quarantined",
            createdAt: "2026-12-05T20:40:00+00:00");

    /// <summary>A numbered delivery id, for long pages and batches.</summary>
    public static string NumberedDeliveryId(int number) =>
        "0193a7d0-9000-7000-8000-" + number.ToString("D12", CultureInfo.InvariantCulture);

    /// <summary>The answer of a replay: <c>{"replayed_count":n,"delivery_ids":[…]}</c>.</summary>
    public static JsonObject ReplayObject(params string[] ids) =>
        new()
        {
            ["replayed_count"] = ids.Length,
            ["delivery_ids"] = WorkspaceFixtures.JsonStrings(ids),
        };

    public static HttpResponseMessage ReplayResponse(params string[] ids) =>
        CliHarness.JsonResponse(HttpStatusCode.OK, ReplayObject(ids).ToJsonString());

    /// <summary><paramref name="count"/> numbered delivery ids starting at <paramref name="first"/>.</summary>
    public static string[] Ids(int first, int count) =>
        Enumerable.Range(first, count).Select(NumberedDeliveryId).ToArray();

    public static void AnswerWebhooks(CliHarness cli, params JsonObject[] webhooks) =>
        cli.Answer(HttpMethod.Get, WebhooksPath, HttpStatusCode.OK, WorkspaceFixtures.Webhooks(webhooks));

    public static void AnswerDeliveries(CliHarness cli, params JsonObject[] deliveries) =>
        cli.Answer(HttpMethod.Get, DeliveriesPath, HttpStatusCode.OK, WorkspaceFixtures.Deliveries(deliveries));

    /// <summary>Answers a method on a path with the 403 the server writes for a missing role or scope.</summary>
    public static void Forbid(CliHarness cli, HttpMethod method, string path) =>
        cli.AnswerWith(method, path, _ => WorkspaceFixtures.StatusResponse(HttpStatusCode.Forbidden));

    /// <summary>The cells of a table line: the text between runs of two or more spaces.</summary>
    public static string[] Cells(string line) =>
        line.Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>Fails unless a write carried an idempotency key of its own in the <c>D</c> format.</summary>
    public static void AssertFreshKey(CapturedRequest request) =>
        Assert.True(Guid.TryParseExact(request.Headers["Idempotency-Key"], "D", out _), "The write carries no idempotency key.");

    /// <summary>The idempotency key of a request.</summary>
    public static string KeyOf(CapturedRequest request) => request.Headers["Idempotency-Key"];

    /// <summary>Fails unless every request was a read without an idempotency key.</summary>
    public static void AssertOnlyReads(CliHarness cli) =>
        Assert.All(cli.Requests, request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.False(request.Headers.ContainsKey("Idempotency-Key"), "A read carries an idempotency key.");
        });

    /// <summary>Fails unless standard error holds the access-denied message, the refused request (with --verbose) and the hint.</summary>
    public static void AssertRefused(CliHarness cli, string message, string? verboseRequest = null)
    {
        string[] lines = cli.StderrLines;
        int error = Array.IndexOf(lines, message);
        Assert.True(error >= 0, "The refusal is missing: " + cli.Stderr);
        Assert.Contains(WhoamiHint, lines);
        if (verboseRequest is not null)
        {
            Assert.Contains(
                lines,
                line => line.StartsWith("  The server answered " + verboseRequest + " with HTTP 403", StringComparison.Ordinal));
        }
    }

    /// <summary>The query parameters of a request, by name.</summary>
    public static Dictionary<string, string> Query(CapturedRequest request)
    {
        Dictionary<string, string> query = new(StringComparer.Ordinal);
        string text = request.Uri.Query.TrimStart('?');
        foreach (string pair in text.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = pair.Split('=', 2);
            query[Uri.UnescapeDataString(parts[0])] = parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : string.Empty;
        }

        return query;
    }
}
