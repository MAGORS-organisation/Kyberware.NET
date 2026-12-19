using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Commands.Export;

/// <summary>
/// The document <c>kyberware export</c> writes in the JSON and YAML formats: <c>{"file", "bytes", "manifest"}</c>.
/// </summary>
/// <param name="File">The path the archive was saved to, as written.</param>
/// <param name="Bytes">The size of the archive in bytes.</param>
/// <param name="Manifest">The manifest of the archive, as read from it.</param>
internal sealed record ExportResult(string File, long Bytes, TenantExportManifest Manifest);
