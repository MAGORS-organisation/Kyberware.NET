namespace Kyberware.Cli.Exports;

/// <summary>
/// The workspace export of the control plane: <c>GET /api/v1/exports/tenant</c> streams a ZIP archive of the
/// workspace of the credential in use. It needs an owner key with <c>keys:write</c>.
/// </summary>
internal static class ExportApi
{
    /// <summary>The path of the export; it takes no query.</summary>
    public const string Tenant = "/api/v1/exports/tenant";

    /// <summary>The media type of the archive.</summary>
    public const string ZipMediaType = "application/zip";

    /// <summary>The <c>Accept</c> header of the request: the archive, or a problem document when it fails.</summary>
    public const string Accept = "application/zip, application/problem+json";
}
