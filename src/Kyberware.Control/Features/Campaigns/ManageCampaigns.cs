using System.Collections.ObjectModel;

using Kyberware.Control.Features.Links;
using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Control.Infrastructure;

namespace Kyberware.Control.Features.Campaigns;

/// <summary>
/// <c>GET</c>, <c>POST</c>, <c>PATCH</c> and <c>DELETE /api/v1/campaigns</c>.
/// </summary>
/// <remarks>
/// Nothing here is validated as strictly as a link, because a campaign is not served. The rules are
/// checked when a link is created from it, against the same validator every other link passes
/// through: a half-finished campaign is a legitimate intermediate state, a half-finished link is not.
/// </remarks>
public static class ManageCampaigns
{
    /// <summary>Lists the campaigns, newest first.</summary>
    /// <param name="page">Which page.</param>
    /// <param name="campaigns">Campaign storage.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The campaigns.</returns>
    public static async Task<IResult> ListAsync(
        [AsParameters] PageQuery page,
        CampaignStore campaigns,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(campaigns);

        return TypedResults.Ok((await campaigns.ListAsync(page.Request, cancellationToken)).Map(Project));
    }

    /// <summary>Reads one campaign.</summary>
    /// <param name="id">The campaign identifier.</param>
    /// <param name="campaigns">Campaign storage.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the campaign, or 404.</returns>
    public static async Task<IResult> GetAsync(
        Guid id,
        CampaignStore campaigns,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(campaigns);

        return await campaigns.GetAsync(id, cancellationToken) is { } campaign
            ? TypedResults.Ok(Project(campaign))
            : NotFound();
    }

    /// <summary>Creates a campaign.</summary>
    /// <param name="request">The campaign.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="campaigns">Campaign storage.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>201 with the created campaign, or a problem document.</returns>
    public static async Task<IResult> CreateAsync(
        CreateCampaignRequest request,
        HttpContext http,
        CampaignStore campaigns,
        AuditLogWriter audit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(campaigns);
        ArgumentNullException.ThrowIfNull(audit);

        CampaignDocument document = new()
        {
            Utm = request.Utm,
            RoutingRules = request.RoutingRules,
            TargetUrl = CampaignStore.Text(request.TargetUrl),
            DeeplinkPath = CampaignStore.Text(request.DeeplinkPath),
            Og = request.Og,
            Tags = request.Tags,
        };

        Dictionary<string, string[]> errors = Check(document);

        if (!DisplayName.TryRead(request.Name, out string name))
        {
            errors["name"] = [DisplayName.Rule];
        }

        if (errors.Count > 0)
        {
            return KyberwareProblem.Validation(errors);
        }

        KyberwareCaller caller = http.RequireKyberwareCaller();
        Campaign campaign = await audit.RecordAsync(
            token => campaigns.CreateAsync(name, document, token),
            stored => Describe(caller, AuditActions.CampaignCreated, stored),
            cancellationToken);

        return TypedResults.Created(
            string.Create(CultureInfo.InvariantCulture, $"/api/v1/campaigns/{campaign.Id}"),
            Project(campaign));
    }

    /// <summary>Changes a campaign.</summary>
    /// <param name="id">The campaign identifier.</param>
    /// <param name="request">The members to change.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="campaigns">Campaign storage.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with the campaign, or a problem document.</returns>
    public static async Task<IResult> UpdateAsync(
        Guid id,
        UpdateCampaignRequest request,
        HttpContext http,
        CampaignStore campaigns,
        AuditLogWriter audit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(campaigns);
        ArgumentNullException.ThrowIfNull(audit);

        // Only the values of the request are checked. A stored value that is refused today does not stop a different change.
        CampaignDocument values = ValuesOf(request);
        IReadOnlyList<string> members = Change.GivenMembers(request);
        Dictionary<string, string[]> errors = Check(values);
        string name = string.Empty;

        if (request.Name.IsGiven && !DisplayName.TryRead(request.Name.Value, out name))
        {
            errors["name"] = [DisplayName.Rule];
        }

        if (errors.Count > 0)
        {
            return KyberwareProblem.Validation(errors);
        }

        KyberwareCaller caller = http.RequireKyberwareCaller();
        Campaign? campaign = await audit.RecordAsync(
            token => campaigns.ChangeAsync(caller.TenantId, id, Apply, token),
            stored => stored is null
                ? null
                : Describe(caller, AuditActions.CampaignUpdated, stored, new() { ["fields"] = AdministrativeAudit.Fields(request) }),
            cancellationToken);

        return campaign is null ? NotFound() : TypedResults.Ok(Project(campaign));

        void Apply(Campaign stored)
        {
            stored.Name = request.Name.IsGiven ? name : stored.Name;

            // The name has a column of its own. A request with only a name leaves the document as it is.
            string[] inTheDocument = [.. members.Where(static member => member != "name")];
            stored.Utm = inTheDocument.Length == 0 ? stored.Utm : CampaignStore.Replace(stored.Utm, values, inTheDocument);
        }
    }

    /// <summary>Removes a campaign.</summary>
    /// <param name="id">The campaign identifier.</param>
    /// <param name="http">The request, for the authenticated caller.</param>
    /// <param name="campaigns">Campaign storage.</param>
    /// <param name="audit">The administrative audit trail.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>204, or 404.</returns>
    /// <remarks>
    /// Links already created from the campaign keep the values they were given, and its identifier in
    /// <c>campaign_id</c>. A campaign is a starting point, not a live inheritance: a change of a campaign
    /// that silently rewrote every link created from it would make a link's stored definition untrustworthy.
    /// </remarks>
    public static async Task<IResult> DeleteAsync(
        Guid id,
        HttpContext http,
        CampaignStore campaigns,
        AuditLogWriter audit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(campaigns);
        ArgumentNullException.ThrowIfNull(audit);

        KyberwareCaller caller = http.RequireKyberwareCaller();

        bool removed = await audit.RecordAsync(
            token => campaigns.RemoveAsync(id, token),
            done => done
                ? AdministrativeAudit.Entry(caller, AuditActions.CampaignDeleted, AuditActions.CampaignSubject, id.ToString())
                : null,
            cancellationToken);

        return removed ? TypedResults.NoContent() : NotFound();
    }

    private static IResult NotFound() => KyberwareProblem.NotFound("There is no campaign with that identifier.");

    /// <summary>Describes a write of a campaign for the audit trail.</summary>
    /// <param name="caller">The authenticated caller.</param>
    /// <param name="action">What was done, from <see cref="AuditActions"/>.</param>
    /// <param name="campaign">The stored row.</param>
    /// <param name="details">What else the entry has.</param>
    /// <returns>The entry.</returns>
    private static AuditLogEntry Describe(
        KyberwareCaller caller,
        string action,
        Campaign campaign,
        Dictionary<string, string>? details = null) =>
        AdministrativeAudit.Entry(
            caller,
            action,
            AuditActions.CampaignSubject,
            campaign.Id.ToString(),
            new Dictionary<string, string>(details ?? [], StringComparer.Ordinal) { ["name"] = campaign.Name });

    /// <summary>Projects a campaign row.</summary>
    /// <param name="campaign">The stored row.</param>
    /// <returns>The representation.</returns>
    private static CampaignResponse Project(Campaign campaign)
    {
        CampaignDocument document = CampaignStore.Parse(campaign.Utm);

        return new CampaignResponse
        {
            Id = campaign.Id,
            Name = campaign.Name,
            Utm = document.Utm,
            RoutingRules = document.RoutingRules,
            TargetUrl = document.TargetUrl,
            DeeplinkPath = document.DeeplinkPath,

            // Not OgMeta.Empty, which has two default values. A client that sends the answer back would store them.
            Og = document.Og ?? new OgMeta(),
            Tags = document.Tags,
            CreatedAt = campaign.CreatedAt,
        };
    }

    /// <summary>The values that a change gives. A member that it clears or does not name has no value.</summary>
    /// <param name="request">The members to change.</param>
    /// <returns>The values.</returns>
    private static CampaignDocument ValuesOf(UpdateCampaignRequest request) => new()
    {
        Utm = request.Utm.Value ?? ReadOnlyDictionary<string, string>.Empty,
        RoutingRules = request.RoutingRules.Value ?? [],
        TargetUrl = CampaignStore.Text(request.TargetUrl.Value),
        DeeplinkPath = CampaignStore.Text(request.DeeplinkPath.Value),
        Og = request.Og.Value,
        Tags = request.Tags.Value ?? [],
    };

    /// <summary>Checks the values that are refused in a campaign already, and not only in a link that is created from it.</summary>
    /// <param name="document">The values of the request.</param>
    /// <returns>Per member, what is wrong. Empty when the values may be stored.</returns>
    /// <remarks>
    /// The limits are the ones of a link: a longer value could never be in a link. Whether a value is useful, for example whether
    /// a tag is empty or a target is safe, is a question for the link.
    /// </remarks>
    private static Dictionary<string, string[]> Check(CampaignDocument document)
    {
        Dictionary<string, string[]> errors = new(StringComparer.Ordinal);

        ControlJson.ValidateOgMeta(document.Og, "og", errors);
        ControlJson.ValidateUtm(document.Utm, errors);
        TextLimit.Check(document.TargetUrl, TargetUrlPolicy.MaxUrlLength, "target_url", errors);
        TextLimit.Check(document.DeeplinkPath, RoutingRuleValidator.MaxDeeplinkPathLength, "deeplink_path", errors);

        if (document.RoutingRules.Count > RoutingRuleValidator.MaxRules || RoutingRuleValidator.AreTooLong(document.RoutingRules))
        {
            errors["routing_rules"] =
            [
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"A campaign can have at most {RoutingRuleValidator.MaxRules} routing rules, with at most {RoutingRuleValidator.MaxJsonBytes / 1024} KiB of JSON together."),
            ];
        }

        if (document.Tags.Count > LinkWriteService.MaxTags || document.Tags.Any(static tag => tag?.Length > LinkWriteService.MaxTagLength))
        {
            errors["tags"] =
            [
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"A campaign can have at most {LinkWriteService.MaxTags} tags, with at most {LinkWriteService.MaxTagLength} characters each."),
            ];
        }

        ControlJson.ValidateNulls(document, errors);

        return errors;
    }
}
