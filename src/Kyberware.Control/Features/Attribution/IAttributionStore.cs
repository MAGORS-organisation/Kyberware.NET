using Kyberware.Domain.Entities;
using Kyberware.Domain.Privacy;
using Kyberware.Domain.Routing;
using Kyberware.Persistence.Repositories;

namespace Kyberware.Control.Features.Attribution;

/// <summary>
/// A link, reduced to what an attributed installation needs in order to navigate.
/// </summary>
/// <param name="Id">Link identifier.</param>
/// <param name="TenantId">Owning tenant. Compared before anything is returned, so a click that
/// belongs to another tenant becomes "no match" rather than a leak.</param>
/// <param name="DeeplinkPath">Path the application should open.</param>
/// <param name="Campaign">Campaign name, when the link belongs to one and <see cref="IAttributionStore.FindLinkAsync"/>
/// read it.</param>
/// <param name="Title">Human readable link title.</param>
/// <param name="Parameters">Parameters handed to the application, typically the UTM set.</param>
/// <param name="RoutingRules">The link's rule set, evaluated for device targeting. Empty when nobody can read it.</param>
/// <param name="IsServable">Whether the edge would serve the link right now: active, not
/// quarantined, inside its start and expiry window. A link that answers 404 or 410 on the edge must
/// not hand an installed application a destination either.</param>
/// <param name="DomainConsentMode">Optional per-domain consent mode override, which can only
/// tighten the tenant mode.</param>
/// <param name="CampaignId">The campaign, when the link belongs to one and
/// <see cref="IAttributionStore.FindLinkByHostAndSlugAsync"/> read it.</param>
public sealed record AttributedLink(
    long Id,
    Guid TenantId,
    string? DeeplinkPath,
    string? Campaign,
    string? Title,
    IReadOnlyDictionary<string, string> Parameters,
    IReadOnlyList<RoutingRule>? RoutingRules = null,
    bool IsServable = true,
    ConsentMode? DomainConsentMode = null,
    Guid? CampaignId = null);

/// <summary>A custom domain of the tenant, reduced to what decides about an SDK call.</summary>
/// <param name="ConsentMode">The consent mode override of the domain, if it has one.</param>
/// <param name="IsActive">Whether the domain serves its links.</param>
public sealed record OwnDomain(ConsentMode? ConsentMode, bool IsActive);

/// <summary>
/// Outcome of one attribution decision: what was stored, and what became of the claim code it was
/// made from.
/// </summary>
/// <param name="Write">The attribution write outcome and resulting row.</param>
/// <param name="ClaimCodeConsumed"><see langword="true"/> when this decision spent its claim code;
/// <see langword="false"/> when it was made without one, or when a concurrent redemption had already
/// spent the code.</param>
public sealed record AttributionCommitResult(
    AttributionWriteResult Write,
    bool ClaimCodeConsumed);

/// <summary>
/// Everything the attribution use cases persist or read, behind one seam.
/// </summary>
/// <remarks>
/// <para>
/// The seam exists so that the two integrity rules — one installation has at most one
/// attribution, one click is credited to at most one installation — can be exercised without a
/// database. They are enforced by unique indexes in the real implementation, and the fake used in
/// tests enforces exactly the same two rules, so a test that passes against the fake is testing the
/// decision logic rather than a mock's opinion of it.
/// </para>
/// <para>
/// Every method assumes the ambient tenant scope has already been entered. Nothing here takes a
/// tenant argument except the tenant's own configuration, because the tenant filter on the context
/// is what enforces isolation and passing it around would invite someone to pass the wrong one.
/// </para>
/// </remarks>
public interface IAttributionStore
{
    /// <summary>Reads the consent mode configured on a tenant.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The configured mode. An unknown or missing tenant yields
    /// <see cref="ConsentMode.Off"/>: the gate fails closed.</returns>
    Task<ConsentMode> GetTenantConsentModeAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>
    /// Returns the installation row, creating it on first sight.
    /// </summary>
    /// <param name="candidate">The installation as reported by the SDK.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored installation. A repeated resolve finds the existing row, which is what
    /// makes the call idempotent.</returns>
    Task<Install> GetOrCreateInstallAsync(Install candidate, CancellationToken cancellationToken);

    /// <summary>Records the account hash reported after a sign-in, for later reconciliation.</summary>
    /// <param name="installRowId">Primary key of the installation row.</param>
    /// <param name="loginKeyHash">Keyed hash of the account identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the value is stored.</returns>
    Task RecordLoginKeyAsync(Guid installRowId, byte[] loginKeyHash, CancellationToken cancellationToken);

    /// <summary>
    /// Backfills missing installation metadata (<c>platform</c>, <c>app_version</c>, consented
    /// <c>raw_referrer</c>) when an install row was created earlier without them.
    /// </summary>
    /// <param name="installRowId">Primary key of the installation row.</param>
    /// <param name="platform">Platform value when known.</param>
    /// <param name="appVersion">App version when known.</param>
    /// <param name="rawReferrer">Consented raw install referrer, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task BackfillInstallAsync(
        Guid installRowId,
        string? platform,
        string? appVersion,
        string? rawReferrer,
        CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Reads the attribution of an installation.</summary>
    /// <param name="installRowId">Primary key of the installation row.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The attribution, or <see langword="null"/> when the installation has none yet.</returns>
    Task<AttributionRecord?> FindAttributionByInstallAsync(Guid installRowId, CancellationToken cancellationToken);

    /// <summary>
    /// Decides an installation that has no attribution yet. Writes the attribution and its outbox
    /// webhook deliveries, and spends its claim code, in one transaction.
    /// </summary>
    /// <param name="record">The attribution to write.</param>
    /// <param name="refusal">The decision to store instead, in the same transaction, when the click
    /// is already claimed or the claim code was spent meanwhile. <see langword="null"/> stores
    /// nothing in that case.</param>
    /// <param name="claimCode">The claim code the attribution was made from, or
    /// <see langword="null"/>. It is spent on every outcome, also when it bought nothing.</param>
    /// <param name="eventType">Event type that announces a created attribution.</param>
    /// <param name="now">The instant of the decision.</param>
    /// <param name="buildOutboxPayloadJson">Renders the event payload for the attribution as it will
    /// be stored, or <see langword="null"/> to announce nothing.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What happened, and the attribution now in force.</returns>
    /// <remarks>
    /// There is deliberately no default implementation, and no other member spends a claim code: a
    /// store that cannot write all of this in the attribution transaction must not compile, because
    /// no caller announces an attribution or spends a code after the commit.
    /// </remarks>
    Task<AttributionCommitResult> TryCreateAttributionAtomicAsync(
        AttributionRecord record,
        AttributionRecord? refusal,
        ClaimCodeRecord? claimCode,
        string eventType,
        DateTimeOffset now,
        Func<AttributionRecord, string>? buildOutboxPayloadJson,
        CancellationToken cancellationToken);

    /// <summary>
    /// Replaces a stored <c>none</c> decision with a deterministic one, in place. Writes the
    /// attribution and its outbox webhook deliveries, and spends its claim code, in one transaction.
    /// </summary>
    /// <param name="replacement">The decision that should take its place. Its
    /// <see cref="AttributionRecord.InstallId"/> names the row to replace.</param>
    /// <param name="claimCode">The claim code the attribution was made from, or
    /// <see langword="null"/>. It is spent on every outcome, also when it bought nothing.</param>
    /// <param name="eventType">Event type that announces a replaced decision.</param>
    /// <param name="now">The instant of the decision.</param>
    /// <param name="buildOutboxPayloadJson">Renders the event payload for the attribution as it will
    /// be stored, or <see langword="null"/> to announce nothing.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// <see cref="AttributionOutcome.Created"/> when the row was replaced,
    /// <see cref="AttributionOutcome.AlreadyAttributed"/> when the installation already carries a
    /// real match and must keep it, and <see cref="AttributionOutcome.ClickAlreadyClaimed"/> when
    /// the click is spoken for.
    /// </returns>
    /// <remarks>
    /// <para>
    /// This is the narrow remedy for an expired claim code. A user whose claim code had expired asks for a new
    /// one and enters it; without this the stored "organic" verdict would be permanent and the new
    /// code would be pointless. It is deliberately the only mutation path: it never creates a second
    /// attribution, it only fires when the stored verdict is <c>none</c>, and the caller only offers
    /// it deterministic evidence.
    /// </para>
    /// <para>No default implementation, for the reason given on <see cref="TryCreateAttributionAtomicAsync"/>.</para>
    /// </remarks>
    Task<AttributionCommitResult> TryUpgradeNoneAttributionAtomicAsync(
        AttributionRecord replacement,
        ClaimCodeRecord? claimCode,
        string eventType,
        DateTimeOffset now,
        Func<AttributionRecord, string>? buildOutboxPayloadJson,
        CancellationToken cancellationToken);

    /// <summary>Finds an outstanding claim code by the keyed hash of the code.</summary>
    /// <param name="codeHash">Hash of the normalized code.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The record, or <see langword="null"/> when no such code was issued for this tenant.</returns>
    Task<ClaimCodeRecord?> FindClaimCodeAsync(byte[] codeHash, CancellationToken cancellationToken);

    /// <summary>Stores a newly issued claim code.</summary>
    /// <param name="record">The code row, carrying only the hash of the code.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored row.</returns>
    Task<ClaimCodeRecord> AddClaimCodeAsync(ClaimCodeRecord record, CancellationToken cancellationToken);

    /// <summary>
    /// Attempts to store a newly issued claim code, taking over an expired or consumed row with the
    /// same hash and returning <see langword="false"/> when a live row already holds it.
    /// </summary>
    /// <param name="record">The code row, carrying only the hash of the code.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when stored; <see langword="false"/> on a live collision.</returns>
    async Task<bool> TryAddClaimCodeAsync(ClaimCodeRecord record, CancellationToken cancellationToken)
    {
        _ = await AddClaimCodeAsync(record, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Reads the link an attribution points at.</summary>
    /// <param name="linkId">The link identifier.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The link, or <see langword="null"/> when it does not exist in this tenant.</returns>
    Task<AttributedLink?> FindLinkAsync(long linkId, CancellationToken cancellationToken);

    /// <summary>
    /// Reads the most restrictive consent mode override among the custom domains of a tenant.
    /// </summary>
    /// <remarks>
    /// Used when a click identifier must be judged before its link, and so its domain, is known:
    /// if any domain of the tenant could forbid the linkage, the identifier is not stored.
    /// </remarks>
    /// <param name="tenantId">The tenant that owns the domains.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The most restrictive override, or <see langword="null"/> when no domain of the
    /// tenant has one. An unreadable override counts as <see cref="ConsentMode.Off"/>.</returns>
    Task<ConsentMode?> GetStrictestDomainConsentModeAsync(Guid tenantId, CancellationToken cancellationToken);

    /// <summary>Finds a domain of the tenant by the host of a reported URL, also when it is switched off.</summary>
    /// <param name="tenantId">The tenant of the SDK key.</param>
    /// <param name="host">Normalized host.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The domain, or <see langword="null"/> when the tenant has no domain with this host.</returns>
    Task<OwnDomain?> FindDomainAsync(Guid tenantId, string host, CancellationToken cancellationToken);

    /// <summary>Resolves the URL reported by a <c>link_open</c> event to one of this tenant's links.</summary>
    /// <param name="host">Normalized host.</param>
    /// <param name="slug">Normalized slug.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The link, or <see langword="null"/> when the URL is not ours or belongs to another
    /// tenant.</returns>
    /// <remarks>
    /// The link has no name of its campaign. The name is one more query for some slugs, and the time of an answer must not
    /// tell which slugs exist.
    /// </remarks>
    Task<AttributedLink?> FindLinkByHostAndSlugAsync(string host, string slug, CancellationToken cancellationToken);

    /// <summary>Reads the name of a campaign, for an answer that has it.</summary>
    /// <param name="campaignId">The campaign of the link.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The name, or <see langword="null"/> when the campaign does not exist in this tenant.</returns>
    Task<string?> FindCampaignNameAsync(Guid campaignId, CancellationToken cancellationToken);
}
