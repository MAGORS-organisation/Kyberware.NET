using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Domain.Contracts;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Kyberware.Control.Features.Abuse;

/// <summary>
/// <c>POST /api/v1/admin/links/{link_id}/quarantine</c> and <c>/quarantine/release</c> — enforcement.
/// </summary>
/// <remarks>
/// An instance operator action, not a tenant one: the party whose link is being withdrawn is not
/// the party who decides. The link is addressed by identifier across tenants, which is why these
/// endpoints live in the abuse feature rather than alongside the tenant's own link management.
/// </remarks>
public static class QuarantineLink
{
    /// <summary>Longest reason, without the white space at its ends.</summary>
    internal const int MaxReasonLength = 1_000;

    /// <summary>Withdraws a link from service.</summary>
    /// <param name="linkId">The link identifier, as text because identifiers are 64 bit.</param>
    /// <param name="request">The stated reason.</param>
    /// <param name="http">The request, for the operator taking the decision.</param>
    /// <param name="locator">Locates the link across tenants.</param>
    /// <param name="quarantine">Enforcement service.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>204 when withdrawn or already withdrawn, 404 when there is no such link.</returns>
    public static async Task<IResult> QuarantineAsync(
        [FromRoute(Name = "link_id")] string linkId,
        QuarantineDecisionRequest request,
        HttpContext http,
        AbuseLinkLocator locator,
        LinkQuarantineService quarantine,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(locator);
        ArgumentNullException.ThrowIfNull(quarantine);

        if (!LinkId.TryParse(linkId, out long id))
        {
            return KyberwareProblemResults.NotFound("There is no link with that identifier.");
        }

        if (!TryValidateReason(
                request.Reason,
                "A quarantine decision has to carry a reason.",
                "Say why the link is being withdrawn. It is served with the 410 trail.",
                out IResult? validationFailure))
        {
            return validationFailure!;
        }

        LocatedLink? link = await locator.FindByIdAsync(id, cancellationToken);

        if (link is null)
        {
            return KyberwareProblemResults.NotFound("There is no link with that identifier.");
        }

        await quarantine.QuarantineAsync(
            link,
            request.Reason.Trim(),
            RequestActor.Of(http.RequireKyberwareCaller()),
            cancellationToken);

        // 204 whether or not this call was the one that changed the state: the caller asked for the
        // link to be out of service, and it is.
        return TypedResults.NoContent();
    }

    /// <summary>Returns a withdrawn link to service after a successful appeal.</summary>
    /// <param name="linkId">The link identifier.</param>
    /// <param name="request">The stated reason.</param>
    /// <param name="http">The request, for the operator taking the decision.</param>
    /// <param name="locator">Locates the link across tenants.</param>
    /// <param name="quarantine">Enforcement service.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>204 when released or already in service, 404 when there is no such link.</returns>
    public static async Task<IResult> ReleaseAsync(
        [FromRoute(Name = "link_id")] string linkId,
        QuarantineDecisionRequest request,
        HttpContext http,
        AbuseLinkLocator locator,
        LinkQuarantineService quarantine,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(locator);
        ArgumentNullException.ThrowIfNull(quarantine);

        if (!LinkId.TryParse(linkId, out long id))
        {
            return KyberwareProblemResults.NotFound("There is no link with that identifier.");
        }

        if (!TryValidateReason(
                request.Reason,
                "Lifting a quarantine has to carry a reason.",
                "Say why the withdrawal is being lifted. The appeal is part of the record.",
                out IResult? validationFailure))
        {
            return validationFailure!;
        }

        LocatedLink? link = await locator.FindByIdAsync(id, cancellationToken);

        if (link is null)
        {
            return KyberwareProblemResults.NotFound("There is no link with that identifier.");
        }

        await quarantine.ReleaseAsync(
            link,
            request.Reason.Trim(),
            RequestActor.Of(http.RequireKyberwareCaller()),
            cancellationToken);

        return TypedResults.NoContent();
    }

    private static bool TryValidateReason(
        string? reason,
        string emptyTitle,
        string emptyDetail,
        out IResult? failure)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            failure = KyberwareProblemResults.ValidationFailed(
                emptyTitle,
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["reason"] = [emptyDetail],
                });
            return false;
        }

        if (reason.Trim().Length > MaxReasonLength)
        {
            failure = KyberwareProblemResults.ValidationFailed(
                "The quarantine reason is too long.",
                new Dictionary<string, string[]>(StringComparer.Ordinal)
                {
                    ["reason"] =
                    [
                        string.Create(CultureInfo.InvariantCulture, $"A quarantine reason must be at most {MaxReasonLength} characters."),
                    ],
                });
            return false;
        }

        failure = null;
        return true;
    }
}
