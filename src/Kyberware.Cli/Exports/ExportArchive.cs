using Kyberware.Domain.Contracts;

namespace Kyberware.Cli.Exports;

/// <summary>An exported archive that passed its check (<see cref="ExportArchiveCheck"/>).</summary>
/// <param name="Manifest">The manifest of the archive, as read.</param>
/// <param name="Entries">The entries with their rows, in archive order, without the manifest.</param>
internal sealed record ExportArchive(TenantExportManifest Manifest, IReadOnlyList<ExportEntry> Entries);
