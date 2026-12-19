using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Overview;

/// <summary>
/// What <see cref="WorkspaceReader.ReadAsync"/> read about the workspace, one <see cref="Readout{T}"/>
/// per request of <c>kyberware status</c> (part 6 spec §1.21), so every item can say whether its data
/// was read, not visible to the key, or could not be read.
/// </summary>
/// <param name="Tenant">
/// The workspace (<c>GET /api/v1/tenants/me</c>): read, or <see cref="ReadoutState.NotVisible"/> after
/// a 403 or 404. Never <see cref="ReadoutState.Failed"/>: any other failure stops the read.
/// </param>
/// <param name="Domains">The domains of the workspace, ordered by host as the server lists them.</param>
/// <param name="Apps">The registered apps, ordered by platform and bundle id as the server lists them.</param>
/// <param name="Links">
/// At most two links, newest first, archived ones included: enough to tell "none", "one" and "more".
/// </param>
/// <param name="SdkKey">
/// The first active SDK key among the first <see cref="WorkspaceReader.SdkKeyAppLimit"/> apps in list
/// order: read with the <see cref="SdkKeyFinding"/>, or read with <see langword="null"/> when there is
/// no app or none of those apps has an active key. When the apps could not be read, it carries the
/// state and error of <paramref name="Apps"/>; a refused or failed key list carries its own.
/// </param>
/// <param name="ApiKeys">
/// The API keys without revoked ones (expired ones included), newest first; <see langword="null"/> when
/// the snapshot was read without the health checks.
/// </param>
/// <param name="Webhooks">
/// The active webhook subscriptions; <see langword="null"/> when the snapshot was read without the
/// health checks.
/// </param>
/// <param name="Deliveries">
/// The newest webhook deliveries of every subscription, newest first; <see langword="null"/> when they
/// were not requested: without the health checks, or when no active webhook was listed.
/// </param>
/// <param name="AbuseReports">
/// The new abuse reports, at most <see cref="WorkspaceReader.AbuseReportLimit"/>; <see langword="null"/>
/// when the snapshot was read without the health checks.
/// </param>
internal sealed record WorkspaceSnapshot(
    Readout<TenantResponse> Tenant,
    Readout<IReadOnlyList<DomainResponse>> Domains,
    Readout<IReadOnlyList<AppResponse>> Apps,
    Readout<IReadOnlyList<LinkResponse>> Links,
    Readout<SdkKeyFinding> SdkKey,
    Readout<IReadOnlyList<ApiKeyResponse>>? ApiKeys,
    Readout<IReadOnlyList<WebhookResponse>>? Webhooks,
    Readout<IReadOnlyList<WebhookDeliveryResponse>>? Deliveries,
    Readout<IReadOnlyList<AbuseReportDetailResponse>>? AbuseReports);
