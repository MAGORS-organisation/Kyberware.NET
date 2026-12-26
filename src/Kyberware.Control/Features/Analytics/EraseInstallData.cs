using System.Globalization;

using Kyberware.Control.Features.Shared;
using Kyberware.Control.Identity;
using Kyberware.Domain.Contracts;
using Kyberware.Domain.Ports;

using Microsoft.AspNetCore.Http;

namespace Kyberware.Control.Features.Analytics;

/// <summary>
/// <c>DELETE /api/v1/privacy/installs/{installId}</c> — tenant-scoped GDPR Article 17 / DSAR
/// erasure of end-user installation records.
/// </summary>
/// <remarks>
/// Deletes only rows within the authenticated caller's tenant. The immutable administrative audit
/// entry records only the tenant scope and row counts — never the end-user <c>install_id</c> — so
/// erasing personal data never reintroduces it into <c>audit_log</c>.
/// </remarks>
public static class EraseInstallData
{
    private const int MaxInstallIdLength = 256;

    /// <summary>Erases all stored data associated with one <paramref name="installId"/> in scope.</summary>
    /// <param name="installId">The SDK installation identifier supplied by the data subject.</param>
    /// <param name="context">The HTTP request, for authenticated tenant and operator identity.</param>
    /// <param name="store">Tenant-scoped privacy erasure store.</param>
    /// <param name="audit">Administrative audit writer.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>200 with erased counts per table, or 400 when the identifier is malformed.</returns>
    public static async Task<IResult> HandleAsync(
        string installId,
        HttpContext context,
        IPrivacyErasureStore store,
        IAuditLogWriter audit,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(audit);

        if (string.IsNullOrWhiteSpace(installId))
        {
            return KyberwareProblemResults.ValidationFailed("An install identifier is required.");
        }

        string normalized = installId.Trim();

        if (normalized.Length > MaxInstallIdLength || ContainsDisallowedCharacters(normalized))
        {
            return KyberwareProblemResults.ValidationFailed(
                $"The install identifier must be at most {MaxInstallIdLength} printable characters with no whitespace or control characters.");
        }

        KyberwareCaller caller = context.RequireKyberwareCaller();

        InstallErasureResult result = await audit.RecordAsync(
            token => store.EraseInstallAsync(caller.TenantId, normalized, token),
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

    /// <summary>Whether an installation identifier has white space or a control character.</summary>
    /// <param name="value">The identifier.</param>
    /// <returns><see langword="true"/> when the identifier is refused.</returns>
    /// <remarks>
    /// The SDK routes have the same rule: an installation that they store must be one that this route can erase.
    /// </remarks>
    internal static bool ContainsDisallowedCharacters(string value)
    {
        foreach (char ch in value)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch))
            {
                return true;
            }
        }

        return false;
    }
}
