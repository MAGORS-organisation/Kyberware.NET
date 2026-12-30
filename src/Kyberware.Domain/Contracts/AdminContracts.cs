using System.Collections.ObjectModel;
using System.ComponentModel;

namespace Kyberware.Domain.Contracts;

/// <summary>Body of <c>POST /api/v1/tenants</c>.</summary>
public sealed record CreateTenantRequest
{
    /// <summary>A short name that is unique in the installation. Nobody can change it later.</summary>
    public required string Slug { get; init; }

    /// <summary>Display name: 1 to 200 characters, without control characters.</summary>
    public required string Name { get; init; }

    /// <summary>
    /// Consent mode: <c>off</c>, <c>aggregate_only</c> or <c>full</c>. Without it, the tenant gets the default of the
    /// installation (<c>Kyberware:Privacy:ConsentMode</c>).
    /// </summary>
    public string? ConsentMode { get; init; }
}

/// <summary>A tenant.</summary>
public sealed record TenantResponse
{
    /// <summary>Tenant identifier.</summary>
    public required Guid Id { get; init; }

    /// <summary>The short name of the tenant. It never changes.</summary>
    public required string Slug { get; init; }

    /// <summary>Display name.</summary>
    public required string Name { get; init; }

    /// <summary>The status: <c>active</c>, <c>suspended</c> or <c>deleted</c>.</summary>
    public required string Status { get; init; }

    /// <summary>The consent mode of the tenant.</summary>
    public required string ConsentMode { get; init; }

    /// <summary>Creation instant.</summary>
    public required DateTimeOffset CreatedAt { get; init; }
}

/// <summary>Body of <c>POST /api/v1/api-keys</c>.</summary>
public sealed record CreateApiKeyRequest
{
    /// <summary>Display name: 1 to 200 characters, without control characters. It identifies the key without its secret.</summary>
    public required string Name { get; init; }

    /// <summary>Role: <c>owner</c>, <c>admin</c>, <c>editor</c> or <c>viewer</c>.</summary>
    public required string Role { get; init; }

    /// <summary>Optional narrower scopes within the role. Without this member, the key can do all that its role permits,
    /// but never more than the credential that issues it. <c>null</c> is refused.</summary>
    public IReadOnlyList<string> Scopes { get; init; } = [];

    /// <summary>Expiry instant. Keys without one never expire, which is discouraged.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}

/// <summary>
/// A new API key. Only this answer has its secret: the control plane stores only a hash (Argon2id), so nobody can read
/// a lost key again.
/// </summary>
public sealed record ApiKeyCreatedResponse
{
    /// <summary>Key identifier.</summary>
    public required Guid Id { get; init; }

    /// <summary>Human readable name.</summary>
    public required string Name { get; init; }

    /// <summary>The secret. Send it as a bearer token or in the header <c>X-Api-Key</c>.</summary>
    public required string Secret { get; init; }

    /// <summary>The part of the key that is not secret. It identifies the key in a list and in a log.</summary>
    public required string Prefix { get; init; }

    /// <summary>Assigned role.</summary>
    public required string Role { get; init; }

    /// <summary>The scopes of the key. Empty when the key can do all that its role permits.</summary>
    public IReadOnlyList<string> Scopes { get; init; } = [];

    /// <summary>Expiry instant.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}

/// <summary>An API key, without its secret.</summary>
public sealed record ApiKeyResponse
{
    /// <summary>Key identifier.</summary>
    public required Guid Id { get; init; }

    /// <summary>Human readable name.</summary>
    public required string Name { get; init; }

    /// <summary>The part of the key that is not secret.</summary>
    public required string Prefix { get; init; }

    /// <summary>Assigned role.</summary>
    public required string Role { get; init; }

    /// <summary>The scopes of the key. Empty when the key can do all that its role permits.</summary>
    public IReadOnlyList<string> Scopes { get; init; } = [];

    /// <summary>When the key was last used, for spotting keys that can be retired.</summary>
    public DateTimeOffset? LastUsedAt { get; init; }

    /// <summary>Expiry instant.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>Revocation instant, when the key has been revoked.</summary>
    public DateTimeOffset? RevokedAt { get; init; }

    /// <summary>Creation instant.</summary>
    public required DateTimeOffset CreatedAt { get; init; }
}

/// <summary>The numbers of a period over time.</summary>
public sealed record TimeSeriesResponse
{
    /// <summary>The length of an interval.</summary>
    public required string Grain { get; init; }

    /// <summary>The intervals, oldest first.</summary>
    public IReadOnlyList<TimeSeriesPoint> Points { get; init; } = [];

    /// <summary>The totals of the period.</summary>
    public FunnelSummary? Totals { get; init; }
}

/// <summary>The clicks of a period, grouped by one dimension.</summary>
public sealed record BreakdownResponse
{
    /// <summary>The dimension, for example <c>country</c> or <c>channel</c>.</summary>
    public required string Dimension { get; init; }

    /// <summary>The rows. The one with the most clicks is the first.</summary>
    public IReadOnlyList<BreakdownRow> Rows { get; init; } = [];
}

/// <summary>How the control plane matched the installations of a period with clicks.</summary>
public sealed record AttributionQualityResponse
{
    /// <summary>The installations with a deterministic match. Its confidence is 1.00.</summary>
    public required long Deterministic { get; init; }

    /// <summary>The installations with a probabilistic match.</summary>
    public required long Probabilistic { get; init; }

    /// <summary>The installations without a match.</summary>
    public required long Unmatched { get; init; }

    /// <summary>The mean confidence of the probabilistic matches. Zero without such a match.</summary>
    public required decimal AverageProbabilisticConfidence { get; init; }

    /// <summary>The numbers for each kind of match.</summary>
    public IReadOnlyList<MatchTypeSummary> ByMatchType { get; init; } = [];
}

/// <summary>Body of <c>POST /api/v1/webhooks</c>.</summary>
public sealed record CreateWebhookRequest
{
    /// <summary>Where the deliveries go: an absolute URL with <c>https</c>. Its host must have a public address.</summary>
    public required string Url { get; init; }

    /// <summary>The events that the webhook gets, for example <c>attribution.created</c>.</summary>
    public required IReadOnlyList<string> EventTypes { get; init; }

    /// <summary>
    /// Whether the webhook gets deliveries. A webhook with <c>false</c> gets nothing, and no request can activate it
    /// later. The list has it only with <c>include_deleted=true</c>, as a removed one.
    /// </summary>
    [DefaultValue(true)]
    public bool? IsActive { get; init; }
}

/// <summary>A webhook, without its secret.</summary>
public sealed record WebhookResponse
{
    /// <summary>The identifier of the webhook.</summary>
    public required Guid Id { get; init; }

    /// <summary>Where the deliveries go.</summary>
    public required string Url { get; init; }

    /// <summary>The events that the webhook gets.</summary>
    public IReadOnlyList<string> EventTypes { get; init; } = [];

    /// <summary>Whether the webhook gets deliveries. A removed webhook gets none.</summary>
    public required bool IsActive { get; init; }

    /// <summary>Creation instant.</summary>
    public required DateTimeOffset CreatedAt { get; init; }
}

/// <summary>
/// Envelope delivered to a webhook endpoint. Signed twice: a symmetric HMAC for simplicity and an
/// Ed25519 signature a third party can verify against the JWKS endpoint without holding the shared
/// secret. The second one also covers the identifier of the webhook. The second slot is also where a post-quantum signature lands later.
/// </summary>
public sealed record WebhookPayload
{
    /// <summary>Event type, for example <c>attribution.created</c>.</summary>
    public required string Event { get; init; }

    /// <summary>
    /// Identifier of the event. It is the same for each attempt and for each webhook, so a receiver uses it to recognize an
    /// event that it already has.
    /// </summary>
    public required string Id { get; init; }

    /// <summary>When the underlying event happened.</summary>
    public required DateTimeOffset OccurredAt { get; init; }

    /// <summary>Event payload.</summary>
    public IReadOnlyDictionary<string, string> Data { get; init; } = ReadOnlyDictionary<string, string>.Empty;
}

/// <summary>Body of <c>POST /abuse-reports</c>.</summary>
/// <remarks>
/// The bodies of the management API refuse an unknown member. This one ignores it: a notice with one member too many is
/// still a notice.
/// </remarks>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Skip)]
public sealed record CreateAbuseReportRequest
{
    /// <summary>The URL of the reported short link.</summary>
    public required string Url { get; init; }

    /// <summary>Reason: <c>phishing</c>, <c>malware</c>, <c>spam</c>, <c>illegal</c>,
    /// <c>copyright</c> or <c>other</c>.</summary>
    public required string Reason { get; init; }

    /// <summary>A text about the report. By default, it has at most 4,000 characters (<c>Kyberware:Abuse:MaxDetailsLength</c>).</summary>
    public string? Details { get; init; }

    /// <summary>The e-mail address of the reporter. The control plane stores only its hash.</summary>
    public string? ReporterEmail { get; init; }
}

/// <summary>The answer to an abuse report. It does not say whether the short link exists.</summary>
public sealed record AbuseReportResponse
{
    /// <summary>The identifier of the report, for a question about it later.</summary>
    public required Guid Id { get; init; }

    /// <summary>Report status: <c>new</c>, <c>triaged</c>, <c>confirmed</c>, <c>rejected</c> or
    /// <c>resolved</c>.</summary>
    public required string Status { get; init; }

    /// <summary>When the report was received.</summary>
    public required DateTimeOffset CreatedAt { get; init; }
}
