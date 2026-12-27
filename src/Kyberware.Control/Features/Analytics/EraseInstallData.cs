using System.Globalization;

using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Control.Infrastructure;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Ports;
using Kyberware.Domain.Primitives;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;

namespace Kyberware.Control.Features.Analytics;

/// <summary>
/// <c>DELETE /api/v1/privacy/installs/{install_id}</c> — tenant-scoped GDPR Article 17 / DSAR
/// erasure of end-user installation records.
/// </summary>
/// <remarks>
/// Deletes only rows within the authenticated caller's tenant. The immutable administrative audit
/// entry records only the tenant scope and row counts — never the end-user <c>install_id</c> — so
/// erasing personal data never reintroduces it into <c>audit_log</c>.
/// </remarks>
public static class EraseInstallData
{
    /// <summary>Erases all stored data associated with one <paramref name="installId"/> in scope.</summary>
    /// <param name="installId">The SDK installation identifier supplied by the data subject.</param>
    /// <param name="context">The HTTP request, for authenticated tenant and operator identity.</param>
    /// <param name="store">Tenant-scoped privacy erasure store.</param>
    /// <param name="audit">Administrative audit writer.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with erased counts per table, or 400 when the identifier is malformed.</returns>
    public static async Task<IResult> HandleAsync(
        [FromRoute(Name = "install_id")] string installId,
        HttpContext context,
        IPrivacyErasureStore store,
        IAuditLogWriter audit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(installId);
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(audit);

        // As it is, with its white space: without it, this would be another identifier, and the answer would say that nothing
        // is stored.
        if (!InstallIdentifier.IsUsable(installId, InstallIdentifier.MaxLength) || HasEncodedSlash(context))
        {
            return KyberwareProblem.Validation("install_id", InstallIdentifier.Rule(InstallIdentifier.MaxLength));
        }

        KyberwareCaller caller = context.RequireKyberwareCaller();

        InstallErasureResult result = await audit.RecordAsync(
            token => store.EraseInstallAsync(caller.TenantId, installId, token),
            erased => AdministrativeAudit.Entry(
                caller,
                AuditActions.PrivacyInstallErased,
                AuditActions.PrivacySubject,
                caller.TenantId.ToString(),
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["erased_installs"] = erased.ErasedInstalls.ToString(CultureInfo.InvariantCulture),
                    ["erased_attributions"] = erased.ErasedAttributions.ToString(CultureInfo.InvariantCulture),
                    ["erased_sdk_events"] = erased.ErasedSdkEvents.ToString(CultureInfo.InvariantCulture),
                }),
            cancellationToken);

        InstallErasureResponse response = new()
        {
            ErasedInstalls = result.ErasedInstalls,
            ErasedAttributions = result.ErasedAttributions,
            ErasedSdkEvents = result.ErasedSdkEvents,
        };

        return TypedResults.Json(response, AnalyticsJsonContext.Default.InstallErasureResponse);
    }

    /// <summary>Whether the identifier in the URL has a slash.</summary>
    /// <param name="context">The HTTP request.</param>
    /// <returns><see langword="true"/> when the path has <c>%2F</c>.</returns>
    /// <remarks>
    /// The router gives the route <c>%2F</c> and not the slash, and also for an identifier that really has these three
    /// characters. The path as sent tells them apart: there, the second one is <c>%252F</c>. Without this check, the
    /// identifier with a slash would match nothing, and the answer would say that nothing is stored.
    /// </remarks>
    private static bool HasEncodedSlash(HttpContext context)
    {
        string target = context.Features.Get<IHttpRequestFeature>()?.RawTarget ?? string.Empty;

        return target.Split('?', 2)[0].Contains("%2F", StringComparison.OrdinalIgnoreCase);
    }
}
