using Kyberware.Control.Features.Campaigns;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Features.Webhooks;
using Kyberware.Control.Identity;
using Kyberware.Control.Infrastructure;

using Microsoft.EntityFrameworkCore;

using Npgsql;

namespace Kyberware.Control.Features.Links;

/// <summary>
/// Why a link could not be written. Rendered either as a problem document or as one line of a bulk
/// result, which is why it is a value rather than an <see cref="IResult"/>.
/// </summary>
public enum LinkWriteError
{
    /// <summary>The write succeeded.</summary>
    None = 0,

    /// <summary>A field failed validation.</summary>
    Validation = 1,

    /// <summary>The slug is syntactically invalid or reserved.</summary>
    SlugInvalid = 2,

    /// <summary>The slug is already taken on that domain.</summary>
    SlugTaken = 3,

    /// <summary>The target failed the safety policy.</summary>
    UnsafeTarget = 4,

    /// <summary>The supplied rule set has no default rule.</summary>
    MissingDefaultRule = 5,

    /// <summary>The supplied rule set is otherwise invalid.</summary>
    InvalidRoutingRules = 6,

    /// <summary>The domain of a stored link does not exist anymore.</summary>
    DomainNotFound = 7,

    /// <summary>The link does not exist, or belongs to another tenant.</summary>
    LinkNotFound = 8,

    /// <summary>
    /// The link changed between the caller's read and this write - another edit, or an abuse
    /// quarantine - and the write was refused rather than allowed to reverse it.
    /// </summary>
    Conflict = 9,

    /// <summary>
    /// The resolve-time fields are together larger than the covering index can hold.
    /// </summary>
    TooLarge = 10,

    /// <summary>The link is quarantined, so its tenant cannot change it.</summary>
    Quarantined = 11,
}

/// <summary>
/// The outcome of writing a link.
/// </summary>
/// <param name="Link">The stored link, when the write succeeded.</param>
/// <param name="Host">Host of the serving domain, when the write succeeded.</param>
/// <param name="Error">Why it failed, or <see cref="LinkWriteError.None"/>.</param>
/// <param name="Detail">Human readable explanation of the failure.</param>
/// <param name="FieldErrors">Per field messages, for the <c>errors</c> extension of the problem document.</param>
public sealed record LinkWriteOutcome(
    Link? Link,
    string? Host,
    LinkWriteError Error,
    string? Detail,
    IReadOnlyDictionary<string, string[]>? FieldErrors)
{
    /// <summary>Whether the write succeeded.</summary>
    public bool Succeeded => Error == LinkWriteError.None && Link is not null;

    /// <summary>Builds a successful outcome.</summary>
    /// <param name="link">The stored link.</param>
    /// <param name="host">Host of the serving domain.</param>
    /// <returns>The outcome.</returns>
    public static LinkWriteOutcome Success(Link link, string host) =>
        new(link, host, LinkWriteError.None, null, null);

    /// <summary>Builds a failed outcome.</summary>
    /// <param name="error">Why it failed.</param>
    /// <param name="detail">Human readable explanation.</param>
    /// <param name="fieldErrors">Per field messages.</param>
    /// <returns>The outcome.</returns>
    public static LinkWriteOutcome Failure(
        LinkWriteError error,
        string detail,
        IReadOnlyDictionary<string, string[]>? fieldErrors = null) =>
        new(null, null, error, detail, fieldErrors);
}

/// <summary>
/// Creates and edits links: validation, slug allocation and the write itself.
/// </summary>
/// <remarks>
/// <para>
/// Both the single-link endpoints and the streamed bulk import go through this class, which is why
/// it returns a value rather than a result. A rule that only the single-link path enforced would be
/// a rule the bulk path could be used to bypass, and a ten thousand row import is exactly how
/// somebody would try.
/// </para>
/// <para>
/// Nothing here ever takes a redirect target from anywhere but the request body of an authenticated
/// operator, and every such target is put through <see cref="TargetUrlPolicy"/> and
/// <see cref="IUrlSafetyChecker"/> before it is stored. That is the write side of the rule that a
/// redirect target never comes from the request being served: by the time the edge reads a target,
/// an operator has stored it and the safety pipeline has passed it.
/// </para>
/// <para>
/// The audit entry is written here as well, with the row it is about and in the same transaction.
/// Validation stays outside of that transaction, because it reaches out to other services.
/// </para>
/// </remarks>
public sealed class LinkWriteService
{
    /// <summary>PostgreSQL SQLSTATE for a unique violation.</summary>
    private const string UniqueViolation = "23505";

    /// <summary>Identifier given to the rule synthesised for a link that declares none.</summary>
    private const string SynthesisedDefaultRuleId = "default";

    /// <summary>Longest tag accepted, so the GIN index stays usable.</summary>
    internal const int MaxTagLength = 64;

    /// <summary>Most tags one link may carry.</summary>
    internal const int MaxTags = 32;

    /// <summary>The most characters of a title. It is a text of the preview page, as the ones of <see cref="OgMeta"/>.</summary>
    internal const int MaxTitleLength = OgMeta.MaxTextLength;

    /// <summary>The most characters of a description, and of the note about a change.</summary>
    internal const int MaxNoteLength = 4_000;

    private readonly LinkRepository _links;
    private readonly DomainRepository _domains;
    private readonly SlugSequenceAllocator _sequence;
    /// <summary>
    /// Counter values tried before a generated slug is given up on. Each attempt collides only with
    /// probability (links on the domain) / (generated slug space), so eight is far more than enough.
    /// </summary>
    private const int MaxGeneratedSlugAttempts = 8;

    private readonly ISlugGenerator _slugs;
    private readonly IUrlSafetyChecker _safety;
    private readonly SnowflakeIdGenerator _ids;
    private readonly CampaignStore _campaigns;
    private readonly AuditLogWriter _audit;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the service.</summary>
    /// <param name="links">Link storage.</param>
    /// <param name="domains">Domain storage, used to resolve the serving host.</param>
    /// <param name="sequence">The slug counter.</param>
    /// <param name="slugs">The keyed permutation that turns a counter value into a slug.</param>
    /// <param name="safety">The target URL safety pipeline.</param>
    /// <param name="ids">Mints the time-ordered link identifier before the insert.</param>
    /// <param name="campaigns">The campaigns, whose values prefill a new link.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="timeProvider">Clock, for the instant a webhook event reports.</param>
    public LinkWriteService(
        LinkRepository links,
        DomainRepository domains,
        SlugSequenceAllocator sequence,
        ISlugGenerator slugs,
        IUrlSafetyChecker safety,
        SnowflakeIdGenerator ids,
        CampaignStore campaigns,
        AuditLogWriter audit,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(domains);
        ArgumentNullException.ThrowIfNull(sequence);
        ArgumentNullException.ThrowIfNull(slugs);
        ArgumentNullException.ThrowIfNull(safety);
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(campaigns);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _links = links;
        _domains = domains;
        _sequence = sequence;
        _slugs = slugs;
        _safety = safety;
        _ids = ids;
        _campaigns = campaigns;
        _audit = audit;
        _timeProvider = timeProvider;
    }

    /// <summary>Creates one link and records it in the audit trail.</summary>
    /// <param name="request">The link to create.</param>
    /// <param name="caller">The authenticated operator, recorded on the first revision.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored link, or why it could not be stored.</returns>
    public async Task<LinkWriteOutcome> CreateAsync(
        CreateLinkRequest request,
        KyberwareCaller caller,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);

        LinkDomain? domain = await _domains.GetAsync(request.DomainId, cancellationToken);

        if (domain is null)
        {
            return UnknownDomain();
        }

        // A campaign prefills what the request left out, and never overrides what the request stated.
        // That direction is the whole contract — the campaign is a starting point, not a live
        // inheritance that could rewrite a link from a distance.
        CampaignDocument? defaults = null;

        if (request.CampaignId is Guid campaignId)
        {
            Campaign? campaign = await _campaigns.GetAsync(campaignId, cancellationToken);

            if (campaign is null)
            {
                return UnknownCampaign();
            }

            // Without this rule, the link would serve clients that the campaign blocks or sends to a different place.
            if (request.RoutingRules is not { Count: > 0 } && !CampaignStore.CanCheckRules(campaign.Utm))
            {
                return Refuse(
                    "campaign_id",
                    "The control plane cannot check the routing rules of the campaign. Send routing_rules, or replace the rules of the campaign.",
                    "The routing rules of the campaign cannot be copied to the link.");
            }

            defaults = CampaignStore.Parse(campaign.Utm);
        }

        string targetUrl = string.IsNullOrWhiteSpace(request.TargetUrl)
            ? defaults?.TargetUrl?.Trim() ?? string.Empty
            : request.TargetUrl.Trim();

        string? title = Trim(request.Title);
        string? description = Trim(request.Description);
        string? deeplinkPath = Trim(request.DeeplinkPath) ?? Trim(defaults?.DeeplinkPath);
        IReadOnlyList<string> tags = MergeTags(request.Tags, defaults?.Tags);
        IReadOnlyDictionary<string, string> utm = MergeUtm(request.Utm, defaults?.Utm);

        Dictionary<string, string[]> fieldErrors = new(StringComparer.Ordinal);

        if (request.TargetUrl is null)
        {
            // The member is required, so null is a mistake. An empty text says that the rules or the campaign have the target.
            fieldErrors["target_url"] =
                ["The value cannot be null. Send an empty text if the routing rules or the campaign have the target."];
        }

        TextLimit.Check(title, MaxTitleLength, "title", fieldErrors);
        TextLimit.Check(description, MaxNoteLength, "description", fieldErrors);
        ValidateTags(tags, fieldErrors);
        ControlJson.ValidateUtm(utm, fieldErrors);
        ValidateWindow(request.StartsAt, request.ExpiresAt, fieldErrors);
        ValidateDeeplinkPath(deeplinkPath, "deeplink_path", fieldErrors);

        OgMeta? effectiveOg = request.Og ?? defaults?.Og;
        ControlJson.ValidateOgMeta(effectiveOg, "og", fieldErrors);

        if (fieldErrors.Count > 0)
        {
            return LinkWriteOutcome.Failure(
                LinkWriteError.Validation,
                "One or more fields are unusable.",
                fieldErrors);
        }

        // The target of the request wins over the one of the campaign, so the default rule of the campaign must go there too.
        IReadOnlyList<RoutingRule>? supplied = request.RoutingRules is { Count: > 0 }
            ? request.RoutingRules
            : defaults?.RoutingRules is { Count: > 0 } fromCampaign ? Retarget(fromCampaign, defaults.TargetUrl, targetUrl) : null;

        if (supplied is null && targetUrl.Length == 0)
        {
            return MissingTarget();
        }

        LinkWriteOutcome? syntaxFailure = ValidateTargetSyntax(targetUrl);

        if (syntaxFailure is not null)
        {
            return syntaxFailure;
        }

        IReadOnlyList<RoutingRule> rules = ResolveRules(supplied, targetUrl);

        LinkWriteOutcome? ruleFailure = ValidateRules(supplied, rules);

        if (ruleFailure is not null)
        {
            return ruleFailure;
        }

        LinkWriteOutcome? targetFailure =
            await ValidateTargetsAsync(targetUrl, request.ExpiredUrl, rules, cancellationToken);

        if (targetFailure is not null)
        {
            return targetFailure;
        }

        (string? slug, LinkWriteOutcome? slugFailure) =
            await ResolveSlugAsync(request.Slug, request.DomainId, cancellationToken);

        if (slug is null)
        {
            return slugFailure ?? LinkWriteOutcome.Failure(
                LinkWriteError.SlugInvalid,
                "The slug could not be settled.");
        }

        Link link = new()
        {
            Id = _ids.Next(),
            TenantId = caller.TenantId,
            DomainId = request.DomainId,
            Slug = slug,
            Title = title,
            Description = description,
            TargetUrl = targetUrl,
            DeeplinkPath = deeplinkPath,
            RoutingRules = ControlJson.WriteRoutingRules(rules),
            OgMeta = ControlJson.WriteOgMeta(effectiveOg),
            Utm = ControlJson.WriteStringMap(utm),
            CampaignId = request.CampaignId,
            Tags = NormalizeTags(tags),
            IsActive = request.IsActive,

            // A request can have any offset, but the column takes only UTC.
            StartsAt = request.StartsAt?.ToUniversalTime(),
            ExpiresAt = request.ExpiresAt?.ToUniversalTime(),
            ExpiredUrl = Trim(request.ExpiredUrl),
            CreatedBy = caller.ActorId,
        };

        try
        {
            await _audit.RecordAsync(
                token => _links.AddAsync(
                    link,
                    caller.ActorId,
                    stored => Announce(WebhookEventTypes.LinkCreated, stored, _timeProvider.GetUtcNow()),
                    token),
                stored => AdministrativeAudit.Entry(
                    caller,
                    AuditActions.LinkCreated,
                    AuditActions.LinkSubject,
                    stored.Id.ToString(CultureInfo.InvariantCulture),
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["slug"] = stored.Slug,
                        ["host"] = domain.Host,
                        ["domain_id"] = stored.DomainId.ToString(),
                    }),
                cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            // Two callers raced for the same custom slug. The unique index is the arbiter; the loser
            // gets the same answer it would have got from the pre-check a moment earlier.
            return LinkWriteOutcome.Failure(
                LinkWriteError.SlugTaken,
                "That slug is already in use on this domain.");
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation })
        {
            // Somebody deleted the domain after the look-up.
            return UnknownDomain();
        }
        catch (DbUpdateException exception) when (IsIndexRowTooLarge(exception))
        {
            return LinkWriteOutcome.Failure(LinkWriteError.TooLarge, TooLargeDetail);
        }
        catch (DbUpdateException exception) when (UnstorableTextExceptionHandler.IsUnstorableText(exception))
        {
            // The handler gives this answer on each other route. A bulk import needs it here: one bad row does not end
            // the batch, and the rows before it are stored.
            return LinkWriteOutcome.Failure(LinkWriteError.Validation, UnstorableTextExceptionHandler.Detail);
        }

        return LinkWriteOutcome.Success(link, domain.Host);
    }

    /// <summary>
    /// Applies a partial change to a link, appends its revision and records it in the audit trail.
    /// </summary>
    /// <param name="id">The link identifier.</param>
    /// <param name="request">The fields to change.</param>
    /// <param name="caller">The authenticated operator.</param>
    /// <param name="describe">Describes the change for the audit trail, from the link as stored.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored link, or why it could not be stored.</returns>
    /// <remarks>
    /// A link that belongs to another tenant is simply not in the queryable, so it arrives here as
    /// <see cref="LinkWriteError.LinkNotFound"/> — the same answer as an identifier nobody ever
    /// issued.
    /// </remarks>
    public async Task<LinkWriteOutcome> UpdateAsync(
        long id,
        UpdateLinkRequest request,
        KyberwareCaller caller,
        Func<Link, AuditLogEntry> describe,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(describe);

        Link? link = await _links.GetAsync(id, includeQuarantined: true, cancellationToken);

        if (link is null)
        {
            return LinkWriteOutcome.Failure(
                LinkWriteError.LinkNotFound,
                "There is no link with that identifier.");
        }

        if (link.QuarantinedAt is not null)
        {
            return LinkWriteOutcome.Failure(LinkWriteError.Quarantined, LinkWriteProblem.QuarantinedDetail);
        }

        LinkDomain? domain = await _domains.GetAsync(link.DomainId, cancellationToken);

        if (domain is null)
        {
            return LinkWriteOutcome.Failure(
                LinkWriteError.DomainNotFound,
                "The domain serving this link no longer exists.");
        }

        Dictionary<string, string[]> fieldErrors = new(StringComparer.Ordinal);

        TextLimit.Check(Trim(request.Title.Value), MaxTitleLength, "title", fieldErrors);
        TextLimit.Check(Trim(request.Description.Value), MaxNoteLength, "description", fieldErrors);
        TextLimit.Check(request.ChangeNote, MaxNoteLength, "change_note", fieldErrors);
        ValidateTags(request.Tags.Value ?? [], fieldErrors);
        ControlJson.ValidateUtm(request.Utm.Value, fieldErrors);
        ValidateWindow(
            request.StartsAt.Or(link.StartsAt),
            request.ExpiresAt.Or(link.ExpiresAt),
            fieldErrors);
        ValidateDeeplinkPath(request.DeeplinkPath.Value, "deeplink_path", fieldErrors);

        ControlJson.ValidateOgMeta(request.Og.Value, "og", fieldErrors);

        string targetUrl = request.TargetUrl.IsGiven ? request.TargetUrl.Value?.Trim() ?? string.Empty : link.TargetUrl;
        bool isNewTarget = !string.Equals(targetUrl, link.TargetUrl, StringComparison.Ordinal);

        if (isNewTarget && targetUrl.Length == 0 && request.RoutingRules.Value is not { Count: > 0 })
        {
            // Without new rules, the stored ones would keep serving the old URL while the link itself
            // showed none. New rules must have a target of their own, as for a new link.
            fieldErrors["target_url"] =
                ["A link needs a target URL. It can be empty only together with routing rules that have a target."];
        }

        if (isNewTarget && !request.RoutingRules.IsGiven && !ControlJson.CanReadRoutingRules(link))
        {
            // The default rule cannot move to the new target. The link would go to the old one as soon as
            // a release that can read the rules runs again.
            fieldErrors["routing_rules"] =
                ["The stored routing rules cannot be read, so they cannot follow the new target URL. Send routing_rules too."];
        }

        if (fieldErrors.Count > 0)
        {
            return LinkWriteOutcome.Failure(
                LinkWriteError.Validation,
                "One or more fields are unusable.",
                fieldErrors);
        }

        if (request.TargetUrl.IsGiven)
        {
            LinkWriteOutcome? syntaxFailure = ValidateTargetSyntax(targetUrl);

            if (syntaxFailure is not null)
            {
                return syntaxFailure;
            }
        }

        if (request.RoutingRules is { IsGiven: true, Value: not { Count: > 0 } } && targetUrl.Length == 0)
        {
            return MissingTarget();
        }

        bool rulesChange = request.RoutingRules.IsGiven || isNewTarget;
        IReadOnlyList<RoutingRule> rules = request.RoutingRules.IsGiven
            ? ResolveRules(request.RoutingRules.Value, targetUrl)
            : Retarget(ControlJson.ReadRoutingRules(link.RoutingRules), link.TargetUrl, targetUrl);

        if (request.RoutingRules.IsGiven)
        {
            LinkWriteOutcome? ruleFailure = ValidateRules(request.RoutingRules.Value, rules);

            if (ruleFailure is not null)
            {
                return ruleFailure;
            }
        }

        // The target is re-validated on every change, not only on creation. A link whose target was
        // safe in March and is a phishing page in June is the ordinary case, and an edit is the one
        // moment the engine gets to look again.
        if (request.TargetUrl.IsGiven || request.ExpiredUrl.IsGiven || request.RoutingRules.IsGiven)
        {
            LinkWriteOutcome? targetFailure = await ValidateTargetsAsync(
                targetUrl,
                request.ExpiredUrl.Or(link.ExpiredUrl),
                rules,
                cancellationToken);

            if (targetFailure is not null)
            {
                return targetFailure;
            }
        }

        if (request.CampaignId.Value is Guid campaignId && campaignId != link.CampaignId)
        {
            Campaign? campaign = await _campaigns.GetAsync(campaignId, cancellationToken);

            if (campaign is null)
            {
                return UnknownCampaign();
            }
        }

        link.Title = Trim(request.Title.Or(link.Title));
        link.Description = Trim(request.Description.Or(link.Description));
        link.TargetUrl = targetUrl;
        link.DeeplinkPath = Trim(request.DeeplinkPath.Or(link.DeeplinkPath));

        // Without a change, the rules stay as they are stored. A later release can store a value that
        // this one cannot read, and nobody asked to remove it.
        link.RoutingRules = rulesChange ? ControlJson.WriteRoutingRules(rules) : link.RoutingRules;
        link.OgMeta = request.Og.IsGiven ? ControlJson.WriteOgMeta(request.Og.Value) : link.OgMeta;
        link.Utm = request.Utm.IsGiven ? ControlJson.WriteStringMap(request.Utm.Value) : link.Utm;
        link.CampaignId = request.CampaignId.Or(link.CampaignId);
        link.Tags = request.Tags.IsGiven ? NormalizeTags(request.Tags.Value ?? []) : link.Tags;
        link.IsActive = request.IsActive.Or(link.IsActive);
        link.StartsAt = request.StartsAt.Or(link.StartsAt)?.ToUniversalTime();
        link.ExpiresAt = request.ExpiresAt.Or(link.ExpiresAt)?.ToUniversalTime();
        link.ExpiredUrl = Trim(request.ExpiredUrl.Or(link.ExpiredUrl));
        int readVersion = link.Version;

        try
        {
            await _audit.RecordAsync(
                token =>
                {
                    // The repository counts the version up on this instance. A replay has to be guarded
                    // by the version that was read, not by the one a failed attempt left behind.
                    link.Version = readVersion;

                    return _links.UpdateAsync(
                        link,
                        caller.ActorId,
                        request.ChangeNote,
                        stored => Announce(WebhookEventTypes.LinkUpdated, stored, _timeProvider.GetUtcNow()),
                        token);
                },
                _ => describe(link),
                cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The version read at the top of this method is no longer the row's version: another
            // edit, or an abuse quarantine, landed in between. Overwriting it would silently undo
            // that write, so the caller is told to read again.
            return LinkWriteOutcome.Failure(
                LinkWriteError.Conflict,
                "The link changed while this request was being prepared. Read it again and retry.");
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            return LinkWriteOutcome.Failure(
                LinkWriteError.SlugTaken,
                "That slug is already in use on this domain.");
        }
        catch (DbUpdateException exception) when (IsIndexRowTooLarge(exception))
        {
            return LinkWriteOutcome.Failure(LinkWriteError.TooLarge, TooLargeDetail);
        }

        return LinkWriteOutcome.Success(link, domain.Host);
    }

    /// <summary>
    /// Renders the webhook event that announces a stored link.
    /// </summary>
    /// <param name="eventType">
    /// <see cref="WebhookEventTypes.LinkCreated"/> or <see cref="WebhookEventTypes.LinkUpdated"/>.
    /// </param>
    /// <param name="link">The link as it is being stored: slug normalized, version bumped.</param>
    /// <param name="now">When it is stored.</param>
    /// <returns>The event, which the repository writes to the outbox in the transaction of the write.</returns>
    /// <remarks>
    /// Identifiers only, never the target or the rules: the event says which link changed, and the
    /// receiver reads the link through the API with credentials that entitle it to the content. The
    /// version lets a receiver that sees two events out of order keep the later one.
    /// </remarks>
    internal static OutboxEvent Announce(string eventType, Link link, DateTimeOffset now)
    {
        Dictionary<string, string> data = new(StringComparer.Ordinal)
        {
            ["link_id"] = link.Id.ToString(CultureInfo.InvariantCulture),
            ["domain_id"] = link.DomainId.ToString(),
            ["slug"] = link.Slug,
            ["version"] = link.Version.ToString(CultureInfo.InvariantCulture),
        };

        return new OutboxEvent(
            eventType,
            WebhookEventTypes.Render(eventType, Guid.CreateVersion7(now), now, data));
    }

    /// <summary>
    /// Chooses the rule set that will be stored.
    /// </summary>
    /// <param name="supplied">The rules the caller sent, possibly empty.</param>
    /// <param name="targetUrl">The web fallback target.</param>
    /// <returns>The rules to store.</returns>
    /// <remarks>
    /// A caller that sends no rules at all is describing the ordinary short link: one target, no
    /// conditions. Rather than making every such caller write out a default rule, one is synthesised
    /// from the target URL — which is what the link means anyway, and which keeps the invariant the
    /// edge relies on: a stored link always has exactly one default rule. A caller that <em>does</em>
    /// send a rule set is held to it, and a set without a default rule is refused.
    /// </remarks>
    private static IReadOnlyList<RoutingRule> ResolveRules(
        IReadOnlyList<RoutingRule>? supplied,
        string targetUrl)
    {
        if (supplied is { Count: > 0 })
        {
            return supplied;
        }

        return
        [
            new RoutingRule
            {
                Id = SynthesisedDefaultRuleId,
                When = null,
                Then = new RuleAction
                {
                    Action = RoutingActionKind.Web,
                    Url = targetUrl?.Trim(),
                },
            },
        ];
    }

    /// <summary>The refusal of a request because of one member.</summary>
    /// <param name="member">The member.</param>
    /// <param name="message">What is wrong with it.</param>
    /// <param name="detail">Human readable explanation.</param>
    /// <returns>The outcome.</returns>
    private static LinkWriteOutcome Refuse(string member, string message, string detail) => LinkWriteOutcome.Failure(
        LinkWriteError.Validation,
        detail,
        new Dictionary<string, string[]>(StringComparer.Ordinal) { [member] = [message] });

    /// <summary>The refusal of a domain that the tenant does not have. It does not tell that another tenant has it.</summary>
    private static LinkWriteOutcome UnknownDomain() => Refuse(
        "domain_id",
        "The domain does not exist.",
        "There is no such domain. Register the host first, or use one of the tenant's own.");

    /// <summary>The refusal of a campaign that the tenant does not have. It does not tell that another tenant has it.</summary>
    private static LinkWriteOutcome UnknownCampaign() =>
        Refuse("campaign_id", "The campaign does not exist.", "There is no such campaign.");

    /// <summary>The refusal of a link that has no URL at all, neither as its target nor in its rules.</summary>
    private static LinkWriteOutcome MissingTarget() =>
        Refuse("target_url", "An absolute http or https target URL is required.", "A link needs a target.");

    /// <summary>Validates the rule set that will be stored.</summary>
    /// <param name="supplied">What the caller sent, so an omitted set is not blamed on them.</param>
    /// <param name="effective">The set that would be stored.</param>
    /// <returns>A failure, or <see langword="null"/> when the set may be stored.</returns>
    private static LinkWriteOutcome? ValidateRules(
        IReadOnlyList<RoutingRule>? supplied,
        IReadOnlyList<RoutingRule> effective)
    {
        IReadOnlyList<RoutingValidationError> errors = RoutingRuleValidator.Validate(effective);

        if (errors.Count == 0)
        {
            return null;
        }

        bool hasDefault = false;

        foreach (RoutingRule rule in effective)
        {
            if (rule?.When is null)
            {
                hasDefault = true;
                break;
            }
        }

        Dictionary<string, string[]> fieldErrors = new(StringComparer.Ordinal);

        foreach (RoutingValidationError error in errors)
        {
            string path = string.Create(CultureInfo.InvariantCulture, $"routing_{error.Path}");

            fieldErrors[path] = fieldErrors.TryGetValue(path, out string[]? existing)
                ? [.. existing, error.Message]
                : [error.Message];
        }

        if (!hasDefault && supplied is { Count: > 0 })
        {
            // This is the rejection that keeps a link from being stored in a state where a
            // client matching nothing silently receives 404 for a link the marketer believes is live.
            return LinkWriteOutcome.Failure(
                LinkWriteError.MissingDefaultRule,
                "The rule set has no default rule. Exactly one rule must omit \"when\", and it must "
                + "be last, so that every client resolves to a target.",
                fieldErrors);
        }

        return LinkWriteOutcome.Failure(
            LinkWriteError.InvalidRoutingRules,
            "The routing rules are invalid.",
            fieldErrors);
    }

    /// <summary>
    /// Moves a catch-all web rule that was pointing at the link's target along with the target, so
    /// that a <c>PATCH</c> of <c>target_url</c> alone cannot leave the two disagreeing. A new link
    /// with a target of its own needs the same for the rules of its campaign.
    /// </summary>
    /// <param name="stored">The rule set as it is stored.</param>
    /// <param name="previousTarget">The target the stored rules were written against.</param>
    /// <param name="requestedTarget">The new target, or <see langword="null"/> when the request leaves it alone.</param>
    /// <returns>The rule set to store.</returns>
    /// <remarks>
    /// A link created with only a <c>target_url</c> is stored with a default rule synthesised from
    /// that URL, and the edge routes from the rules alone: <c>target_url</c> is never read at
    /// resolve time. Writing the stored rules back unchanged after a target change therefore kept
    /// every visitor going to the old destination while the API, the revision history and the
    /// console all reported the new one — a link silently serving the wrong page, with nothing in
    /// the product disagreeing with anything else.
    /// </remarks>
    /// <remarks>
    /// Only a rule that was in step with the target moves (<see cref="RoutingRule.FollowsTarget"/>): a
    /// catch-all (no <c>when</c>) web rule whose URL is the previous target. A rule set the caller
    /// authored to send the default case somewhere other than <c>target_url</c> is left exactly as
    /// written, because there the two fields are meant to differ.
    /// </remarks>
    private static IReadOnlyList<RoutingRule> Retarget(
        IReadOnlyList<RoutingRule> stored,
        string? previousTarget,
        string? requestedTarget)
    {
        string? target = Trim(requestedTarget);

        if (target is null || string.IsNullOrWhiteSpace(previousTarget))
        {
            return stored;
        }

        string previous = previousTarget.Trim();
        List<RoutingRule>? moved = null;

        for (int i = 0; i < stored.Count; i++)
        {
            RoutingRule rule = stored[i];

            if (!rule.FollowsTarget(previous))
            {
                continue;
            }

            moved ??= [.. stored];
            moved[i] = rule with { Then = rule.Then with { Url = target } };
        }

        return moved ?? stored;
    }

    /// <summary>
    /// Refuses a target the safety policy would refuse on sight — a <c>javascript:</c>, <c>data:</c>
    /// or relative URL, a forbidden host name — before the rule set is derived from it.
    /// </summary>
    /// <param name="targetUrl">The web fallback target, or nothing when the rules supply every target.</param>
    /// <returns>A failure, or <see langword="null"/> when the target may go on to the rules and the full check.</returns>
    /// <remarks>
    /// Without this the default rule synthesised from the target carries the bad URL, and a caller
    /// who sent only <c>target_url</c> is told about <c>routing_rules[0].then.url</c>, a field that
    /// was never in the request, under the wrong problem type. The full check runs afterwards as
    /// before; this is the same syntax verdict, delivered against the right field.
    /// </remarks>
    private static LinkWriteOutcome? ValidateTargetSyntax(string? targetUrl)
    {
        if (string.IsNullOrWhiteSpace(targetUrl))
        {
            return null;
        }

        UrlSafetyVerdict verdict = TargetUrlPolicy.ValidateSyntax(targetUrl);

        if (verdict.Level == UrlSafetyLevel.Safe)
        {
            return null;
        }

        return LinkWriteOutcome.Failure(
            LinkWriteError.UnsafeTarget,
            string.Create(
                CultureInfo.InvariantCulture,
                $"The target was refused by the {verdict.Source} check: {verdict.Reason}"),
            new Dictionary<string, string[]>(StringComparer.Ordinal)
            {
                ["target_url"] =
                [
                    verdict.Reason
                        ?? "The target is not a permitted redirect destination.",
                ],
            });
    }

    /// <summary>
    /// Puts every redirect target through the safety policy.
    /// </summary>
    /// <param name="targetUrl">The web fallback target.</param>
    /// <param name="expiredUrl">Where an expired link sends the visitor.</param>
    /// <param name="rules">The rule set, whose actions carry targets of their own.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A failure, or <see langword="null"/> when every target passed.</returns>
    /// <remarks>
    /// Every distinct URL is checked once. Two URLs are the same only when each character is the same, because a reputation
    /// source can list one of two URLs that differ only in the case of a letter. That matters for a bulk import: a ten
    /// thousand row batch pointing at one campaign landing page performs one reputation lookup per row otherwise, and
    /// the checker's own network work is the slowest part of a create.
    /// </remarks>
    private async Task<LinkWriteOutcome?> ValidateTargetsAsync(
        string? targetUrl,
        string? expiredUrl,
        IReadOnlyList<RoutingRule> rules,
        CancellationToken cancellationToken)
    {
        Dictionary<string, string> candidates = new(StringComparer.Ordinal);

        Add(candidates, targetUrl, "target_url");
        Add(candidates, expiredUrl, "expired_url");

        for (int i = 0; i < rules.Count; i++)
        {
            RuleAction? action = rules[i]?.Then;

            if (action is null)
            {
                continue;
            }

            Add(candidates, action.Url, string.Create(CultureInfo.InvariantCulture, $"routing_rules[{i}].then.url"));
            Add(candidates, action.StoreUrl, string.Create(CultureInfo.InvariantCulture, $"routing_rules[{i}].then.store_url"));
        }

        if (candidates.Count == 0)
        {
            return MissingTarget();
        }

        foreach (KeyValuePair<string, string> candidate in candidates)
        {
            UrlSafetyVerdict verdict = await _safety.CheckAsync(candidate.Key, cancellationToken);

            if (verdict.Level == UrlSafetyLevel.Safe)
            {
                continue;
            }

            return LinkWriteOutcome.Failure(
                LinkWriteError.UnsafeTarget,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The target was refused by the {verdict.Source} check: {verdict.Reason}"),
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    [candidate.Value] =
                    [
                        verdict.Reason
                            ?? "The target is not a permitted redirect destination.",
                    ],
                });
        }

        return null;

        static void Add(Dictionary<string, string> into, string? url, string field)
        {
            if (!string.IsNullOrWhiteSpace(url))
            {
                into.TryAdd(url.Trim(), field);
            }
        }
    }

    /// <summary>
    /// Settles the slug: the caller's, checked, or a fresh one from the counter.
    /// </summary>
    /// <param name="requested">The slug the caller asked for, or <see langword="null"/>.</param>
    /// <param name="domainId">The serving domain, within which slugs are unique.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The settled slug, or the failure that prevents one being settled.</returns>
    /// <remarks>
    /// <para>
    /// A generated slug is unique as a byte string by construction — the counter value is unique and
    /// the permutation is a bijection — but the slug column is <c>citext</c>, so two generated slugs
    /// that differ only in letter case are the same slug to the unique index. At a million links on
    /// one domain the odds of such a pair are about one in four. A custom slug can also have the
    /// spelling of a slug that the counter reaches later. So a generated slug is
    /// looked up like a custom one, and a case-insensitive collision simply takes the next counter
    /// value; a handful of attempts makes a failure astronomically unlikely.
    /// </para>
    /// <para>
    /// The unique index remains the final arbiter for the race between the check and the insert.
    /// </para>
    /// </remarks>
    private async Task<(string? Slug, LinkWriteOutcome? Failure)> ResolveSlugAsync(
        string? requested,
        Guid domainId,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(requested))
        {
            for (int attempt = 0; attempt < MaxGeneratedSlugAttempts; attempt++)
            {
                long sequence = await _sequence.NextAsync(cancellationToken);
                string generated = _slugs.FromSequence(sequence);

                if (!await _links.SlugExistsAsync(domainId, generated, cancellationToken))
                {
                    return (generated, null);
                }
            }

            return (null, LinkWriteOutcome.Failure(
                LinkWriteError.SlugTaken,
                "No free generated slug was found on this domain; retry the request."));
        }

        if (!SlugPolicy.TryNormalize(requested, out string slug))
        {
            return (null, LinkWriteOutcome.Failure(
                LinkWriteError.SlugInvalid,
                "The slug contains characters that are not allowed. Use letters, digits, hyphens, and underscores."));
        }

        if (SlugPolicy.IsReserved(slug))
        {
            return (null, LinkWriteOutcome.Failure(
                LinkWriteError.SlugInvalid,
                "That slug is reserved by the engine and cannot be used for a link."));
        }

        if (!SlugPolicy.IsValidCustom(slug))
        {
            return (null, LinkWriteOutcome.Failure(
                LinkWriteError.SlugInvalid,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"A custom slug must be {SlugPolicy.MinCustomLength} to {SlugPolicy.MaxLength} characters.")));
        }

        if (await _links.SlugExistsAsync(domainId, slug, cancellationToken))
        {
            return (null, LinkWriteOutcome.Failure(
                LinkWriteError.SlugTaken,
                "That slug is already in use on this domain."));
        }

        return (slug, null);
    }

    /// <summary>Checks the tag list.</summary>
    /// <param name="tags">The tags supplied.</param>
    /// <param name="errors">Field errors collected so far.</param>
    private static void ValidateTags(IReadOnlyList<string> tags, Dictionary<string, string[]> errors)
    {
        if (tags.Count > MaxTags)
        {
            errors["tags"] =
            [
                string.Create(CultureInfo.InvariantCulture, $"A link may carry at most {MaxTags} tags."),
            ];

            return;
        }

        foreach (string tag in tags)
        {
            if (string.IsNullOrWhiteSpace(tag) || tag.Trim().Length > MaxTagLength)
            {
                errors["tags"] =
                [
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"A tag must be between 1 and {MaxTagLength} characters."),
                ];

                return;
            }
        }
    }

    /// <summary>Checks that the serving window makes sense.</summary>
    /// <param name="startsAt">When the link starts serving.</param>
    /// <param name="expiresAt">When it stops.</param>
    /// <param name="errors">Field errors collected so far.</param>
    private static void ValidateWindow(
        DateTimeOffset? startsAt,
        DateTimeOffset? expiresAt,
        Dictionary<string, string[]> errors)
    {
        if (startsAt is DateTimeOffset from && expiresAt is DateTimeOffset to && to <= from)
        {
            errors["expires_at"] = ["The expiry must be later than the activation instant."];
        }
    }

    /// <summary>
    /// Checks that a deep link path is a path.
    /// </summary>
    /// <param name="deeplinkPath">The value supplied.</param>
    /// <param name="field">Field name for the error message.</param>
    /// <param name="errors">Field errors collected so far.</param>
    /// <remarks>
    /// Accepting an absolute or protocol-relative value here would turn the deep link path into an
    /// open redirect that never passes the target policy, which is the same hole
    /// <see cref="RoutingRuleValidator"/> closes inside a rule.
    /// </remarks>
    private static void ValidateDeeplinkPath(
        string? deeplinkPath,
        string field,
        Dictionary<string, string[]> errors)
    {
        string? error = RoutingRuleValidator.ValidateDeeplinkPath(deeplinkPath);

        if (error is not null)
        {
            errors[field] = [error];
        }
    }

    /// <summary>Merges the campaign's UTM defaults under the link's own.</summary>
    /// <param name="requested">What the request stated.</param>
    /// <param name="defaults">What the campaign supplies.</param>
    /// <returns>The merged map, with the request winning every collision.</returns>
    private static IReadOnlyDictionary<string, string> MergeUtm(
        IReadOnlyDictionary<string, string> requested,
        IReadOnlyDictionary<string, string>? defaults)
    {
        if (defaults is null || defaults.Count == 0)
        {
            return requested;
        }

        Dictionary<string, string> merged = new(defaults, StringComparer.Ordinal);

        foreach (KeyValuePair<string, string> entry in requested)
        {
            merged[entry.Key] = entry.Value;
        }

        return merged;
    }

    /// <summary>Combines the campaign's tags with the link's own.</summary>
    /// <param name="requested">What the request stated.</param>
    /// <param name="defaults">What the campaign supplies.</param>
    /// <returns>The union.</returns>
    private static IReadOnlyList<string> MergeTags(
        IReadOnlyList<string> requested,
        IReadOnlyList<string>? defaults)
    {
        if (defaults is null || defaults.Count == 0)
        {
            return requested;
        }

        List<string> merged = [.. requested];
        merged.AddRange(defaults);

        return merged;
    }

    /// <summary>Normalizes tags to lowercase, trimmed and distinct.</summary>
    /// <param name="tags">The tags supplied.</param>
    /// <returns>The tags to store.</returns>
    private static List<string> NormalizeTags(IReadOnlyList<string> tags)
    {
        List<string> normalized = new(tags.Count);

        foreach (string tag in tags)
        {
            string candidate = tag.Trim().ToLowerInvariant();

            if (candidate.Length > 0 && !normalized.Contains(candidate, StringComparer.Ordinal))
            {
                normalized.Add(candidate);
            }
        }

        return normalized;
    }

    /// <summary>Trims a value, turning an empty result into <see langword="null"/>.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The trimmed value, or <see langword="null"/>.</returns>
    private static string? Trim(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim();
    }

    /// <summary>Tells a unique violation from any other write failure.</summary>
    /// <param name="exception">The failure reported by EF Core.</param>
    /// <returns><see langword="true"/> when the failure is a unique violation.</returns>
    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException postgres
        && string.Equals(postgres.SqlState, UniqueViolation, StringComparison.Ordinal);

    /// <summary>
    /// SQLSTATE 54000 (program_limit_exceeded) is what PostgreSQL answers when a row's entry in
    /// the covering resolve index would exceed the btree maximum. The fields that make
    /// up that entry are all caller supplied, so this is the caller's problem to shorten, not an
    /// outage and not a 500.
    /// </summary>
    private static bool IsIndexRowTooLarge(DbUpdateException exception) =>
        exception.InnerException is PostgresException postgres
        && string.Equals(postgres.SqlState, ProgramLimitExceeded, StringComparison.Ordinal);

    private const string ProgramLimitExceeded = "54000";

    private const string TooLargeDetail =
        "The link's resolve-time fields (target URL, deep link path, expired URL, title, UTM set, routing rules, "
        + "Open Graph metadata) are together too large for the resolve index. Shorten them; the "
        + "limit is roughly 2.7 kB after compression.";
}
