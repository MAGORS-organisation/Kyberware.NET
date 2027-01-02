using System.Text.Json;

using Kyberware.Control.Identity;
using Kyberware.Domain.Ports;

namespace Kyberware.Control.Features.Shared;

/// <summary>
/// The action names written to the administrative audit trail.
/// </summary>
/// <remarks>
/// Constants rather than interpolated strings, because these values are queried: an operator asking
/// "who changed this domain last quarter" filters on them, and a typo in one handler would make an
/// operation invisible to that query without failing anything.
/// </remarks>
public static class AuditActions
{
    /// <summary>A link was created.</summary>
    public const string LinkCreated = "link.created";

    /// <summary>A link was edited.</summary>
    public const string LinkUpdated = "link.updated";

    /// <summary>A link was archived, meaning switched off but kept.</summary>
    public const string LinkArchived = "link.archived";

    /// <summary>A link was deleted outright.</summary>
    public const string LinkDeleted = "link.deleted";

    /// <summary>
    /// A batch of links was imported. Every link in it also has a <see cref="LinkCreated"/> entry.
    /// </summary>
    public const string LinkBulkImported = "link.bulk_imported";

    /// <summary>A campaign was created. Until <c>1.0.0-a3</c>, the name was <c>template.created</c>.</summary>
    public const string CampaignCreated = "campaign.created";

    /// <summary>A campaign was edited. Until <c>1.0.0-a3</c>, the name was <c>template.updated</c>.</summary>
    public const string CampaignUpdated = "campaign.updated";

    /// <summary>A campaign was deleted. Until <c>1.0.0-a3</c>, the name was <c>template.deleted</c>.</summary>
    public const string CampaignDeleted = "campaign.deleted";

    /// <summary>A domain was registered.</summary>
    public const string DomainCreated = "domain.created";

    /// <summary>A domain was edited.</summary>
    public const string DomainUpdated = "domain.updated";

    /// <summary>A domain was removed.</summary>
    public const string DomainDeleted = "domain.deleted";

    /// <summary>A domain verification run was executed.</summary>
    public const string DomainVerified = "domain.verified";

    /// <summary>DNS TXT ownership of a custom domain was proven.</summary>
    public const string DomainOwnershipVerified = "domain.ownership_verified";

    /// <summary>An application was registered.</summary>
    public const string AppCreated = "app.created";

    /// <summary>An application was edited.</summary>
    public const string AppUpdated = "app.updated";

    /// <summary>The engine removed the store URL of an application, because a reputation source lists it.</summary>
    public const string AppStoreUrlRemoved = "app.store_url_removed";

    /// <summary>An application was removed.</summary>
    public const string AppDeleted = "app.deleted";

    /// <summary>A key embedded in a customer application was issued.</summary>
    public const string SdkKeyCreated = "sdk_key.created";

    /// <summary>A key embedded in a customer application was revoked.</summary>
    public const string SdkKeyRevoked = "sdk_key.revoked";

    /// <summary>A tenant was provisioned.</summary>
    public const string TenantCreated = "tenant.created";

    /// <summary>A tenant was edited.</summary>
    public const string TenantUpdated = "tenant.updated";

    /// <summary>A tenant was deactivated.</summary>
    public const string TenantDeleted = "tenant.deleted";

    /// <summary>A control-plane API key was issued.</summary>
    public const string ApiKeyCreated = "api_key.created";

    /// <summary>A control-plane API key was revoked.</summary>
    public const string ApiKeyRevoked = "api_key.revoked";

    /// <summary>One or more failed or dead webhook deliveries were queued for replay.</summary>
    public const string WebhookDeliveryReplayed = "webhook_delivery.replayed";

    /// <summary>All installation data for an end-user install identifier was erased.</summary>
    public const string PrivacyInstallErased = "privacy.install_erased";

    /// <summary>Subject kind of a link.</summary>
    public const string LinkSubject = "link";

    /// <summary>Subject kind of a campaign. Until <c>1.0.0-a3</c>, it was <c>template</c>.</summary>
    public const string CampaignSubject = "campaign";

    /// <summary>Subject kind of a domain.</summary>
    public const string DomainSubject = "domain";

    /// <summary>Subject kind of an application.</summary>
    public const string AppSubject = "app";

    /// <summary>Subject kind of a key embedded in a customer application.</summary>
    public const string SdkKeySubject = "sdk_key";

    /// <summary>Subject kind of a tenant.</summary>
    public const string TenantSubject = "tenant";

    /// <summary>Subject kind of a control-plane API key.</summary>
    public const string ApiKeySubject = "api_key";

    /// <summary>Subject kind of a webhook subscription or delivery batch.</summary>
    public const string WebhookSubject = "webhook";

    /// <summary>Subject kind of a tenant privacy operation (never an end-user identifier).</summary>
    public const string PrivacySubject = "privacy";
}

/// <summary>
/// Describes administrative operations for the audit trail.
/// </summary>
/// <remarks>
/// <para>
/// The entry records four things and only four: which operator acted, what they did, which
/// configuration object they did it to, and when. There is deliberately nowhere in it for an end
/// user identifier — no click identifier, no install identifier, no address, no user agent. That
/// shape is what keeps an append-only trail compatible with the right to erasure under article 17
/// of the GDPR: the two requirements only contradict each other when the immutable record contains
/// data about a data subject, and here it structurally cannot. An erasure request therefore only
/// ever reaches the click stream and the attributions, where no retention obligation stands in its
/// way.
/// </para>
/// <para>
/// <see cref="AuditLogWriter"/> enforces the same rule again on the way into the database, refusing
/// metadata that carries a forbidden key. Two checks for one invariant is not redundancy: this one
/// keeps the call sites honest, that one keeps the table honest.
/// </para>
/// <para>
/// Nothing here writes. The entry goes to <see cref="IAuditLogWriter.RecordAsync"/> with the change it
/// describes, and the two are one database transaction.
/// </para>
/// </remarks>
internal static class AdministrativeAudit
{
    /// <summary>Describes an operation of the calling operator.</summary>
    /// <param name="caller">The authenticated caller.</param>
    /// <param name="action">What was done, from <see cref="AuditActions"/>.</param>
    /// <param name="subjectType">Kind of object acted upon.</param>
    /// <param name="subjectId">Identifier of that object, as text.</param>
    /// <param name="metadata">
    /// Configuration detail of the change, such as which fields were replaced. Never anything
    /// derived from an end user.
    /// </param>
    /// <returns>The entry, for <see cref="IAuditLogWriter.RecordAsync"/>.</returns>
    internal static AuditLogEntry Entry(
        KyberwareCaller caller,
        string action,
        string subjectType,
        string subjectId,
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        ArgumentNullException.ThrowIfNull(caller);

        return Entry(RequestActor.Of(caller), action, subjectType, subjectId, metadata);
    }

    /// <summary>Describes an operation of an operator, or of the engine itself.</summary>
    /// <param name="actor">Who acted.</param>
    /// <param name="action">What was done.</param>
    /// <param name="subjectType">Kind of object acted upon.</param>
    /// <param name="subjectId">Identifier of that object, as text.</param>
    /// <param name="metadata">Configuration detail of the change, never anything derived from an end user.</param>
    /// <returns>The entry, for <see cref="IAuditLogWriter.RecordAsync"/>.</returns>
    internal static AuditLogEntry Entry(
        RequestActor actor,
        string action,
        string subjectType,
        string subjectId,
        IReadOnlyDictionary<string, string>? metadata = null) => new()
        {
            ActorId = actor.ActorId,
            ActorType = actor.ActorType,
            Action = action,
            SubjectType = subjectType,
            SubjectId = subjectId,
            Metadata = Render(metadata),
        };

    /// <summary>Lists the members that a <c>PATCH</c> names, for the member <c>fields</c> of its entry.</summary>
    /// <typeparam name="T">The type of the body.</typeparam>
    /// <param name="request">The body. A member that it clears is one of them.</param>
    /// <returns>The names with a comma between them, and never a value.</returns>
    /// <remarks>
    /// Names only. The audit trail records that the target URL changed, not what it changed to: keeping the
    /// trail free of payload keeps it small enough to retain for years. The old target URL is in the link
    /// revision, which is where a forensic question belongs. A consent mode has no revision, so the entry of a
    /// domain or of a tenant has its old and its new value too.
    /// </remarks>
    internal static string Fields<T>(T request)
        where T : class => string.Join(',', Change.GivenMembers(request));

    /// <summary>Renders the metadata document.</summary>
    /// <param name="metadata">The entries, or <see langword="null"/>.</param>
    /// <returns>A JSON object, never <see langword="null"/>.</returns>
    private static string Render(IReadOnlyDictionary<string, string>? metadata)
    {
        if (metadata is null || metadata.Count == 0)
        {
            return ControlJson.EmptyObject;
        }

        Dictionary<string, string> materialized = metadata as Dictionary<string, string>
            ?? new Dictionary<string, string>(metadata, StringComparer.Ordinal);

        return JsonSerializer.Serialize(
            materialized,
            KyberwareDomainJsonContext.Default.DictionaryStringString);
    }
}
