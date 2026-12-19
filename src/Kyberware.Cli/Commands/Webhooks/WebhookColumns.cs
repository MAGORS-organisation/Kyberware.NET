using System.Globalization;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Webhooks;

/// <summary>
/// The columns and CSV rows of the webhook commands. Tables show the short id and the full URL; CSV carries the
/// whole id, the events joined with <c>;</c> and the times in ISO 8601, and says <c>webhook_id</c>, never
/// "subscription".
/// </summary>
internal static class WebhookColumns
{
    /// <summary>Separates the events in a table cell.</summary>
    private const string TableSeparator = ", ";

    /// <summary>Separates the events in a CSV field.</summary>
    private const char CsvSeparator = ';';

    /// <summary>
    /// The table columns of <c>kyberware webhooks list</c>: <c>ID</c> (the short id), <c>URL</c> (the full URL,
    /// the only place a sentence-free full URL appears), <c>Events</c>, <c>Status</c> (<c>active</c> or
    /// <c>removed</c>) and <c>Created</c>.
    /// </summary>
    /// <param name="zone">The time zone the creation time is shown in.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<WebhookResponse>> Table(TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);

        return
        [
            new("ID", webhook => ShortId.Of(webhook.Id)),
            new("URL", webhook => TerminalText.Reveal(webhook.Url ?? string.Empty)),
            new("Events", webhook => string.Join(TableSeparator, Events(webhook.EventTypes).Select(TerminalText.Reveal))),
            new("Status", WebhookText.State),
            new("Created", webhook => DisplayFormat.Timestamp(webhook.CreatedAt, zone)),
        ];
    }

    /// <summary>The CSV columns of <c>webhooks list</c>: <c>id,url,events,active,created_at</c>.</summary>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<WebhookResponse>> Csv() =>
    [
        new("id", webhook => Id(webhook.Id)),
        new("url", webhook => webhook.Url),
        new("events", webhook => string.Join(CsvSeparator, Events(webhook.EventTypes))),
        new("active", webhook => Boolean(webhook.IsActive)),
        new("created_at", webhook => DisplayFormat.Iso(webhook.CreatedAt)),
    ];

    /// <summary>
    /// The CSV row of <c>webhooks add</c>: <c>id,url,events,active,created_at,secret,signing_key_id</c>. The
    /// secret appears here and in the JSON document only.
    /// </summary>
    /// <param name="created">The created webhook.</param>
    /// <returns>The labels and values.</returns>
    public static IReadOnlyList<(string Label, string? Value)> CreatedRow(WebhookCreatedResponse created)
    {
        ArgumentNullException.ThrowIfNull(created);

        return
        [
            ("id", Id(created.Id)),
            ("url", created.Url),
            ("events", string.Join(CsvSeparator, Events(created.EventTypes))),
            ("active", Boolean(created.IsActive)),
            ("created_at", DisplayFormat.Iso(created.CreatedAt)),
            ("secret", created.Secret),
            ("signing_key_id", created.SigningKeyId),
        ];
    }

    /// <summary>
    /// The CSV row of <c>webhooks test</c>:
    /// <c>webhook_id,delivered,outcome,response_code,error,elapsed_ms,signing_key_id,payload</c>.
    /// </summary>
    /// <param name="webhookId">The id of the tested webhook.</param>
    /// <param name="result">The answer of the test.</param>
    /// <returns>The labels and values.</returns>
    public static IReadOnlyList<(string Label, string? Value)> TestRow(Guid webhookId, TestWebhookResponse result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return
        [
            ("webhook_id", Id(webhookId)),
            ("delivered", Boolean(result.Delivered)),
            ("outcome", result.Outcome),
            ("response_code", result.ResponseCode?.ToString(CultureInfo.InvariantCulture)),
            ("error", result.Error),
            ("elapsed_ms", result.ElapsedMs.ToString(CultureInfo.InvariantCulture)),
            ("signing_key_id", result.SigningKeyId),
            ("payload", result.Payload),
        ];
    }

    /// <summary>A whole id as CSV and JSON carry it.</summary>
    /// <param name="id">The id.</param>
    /// <returns>The id in the <c>D</c> format.</returns>
    internal static string Id(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>A Boolean as CSV writes it: <c>true</c> or <c>false</c>.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The text.</returns>
    internal static string Boolean(bool value) => value ? "true" : "false";

    /// <summary>The event names of a webhook, an empty list when the server sent none.</summary>
    /// <param name="events">The event names as sent, or <see langword="null"/>.</param>
    /// <returns>The event names.</returns>
    internal static IReadOnlyList<string> Events(IReadOnlyList<string>? events) => events ?? [];
}
