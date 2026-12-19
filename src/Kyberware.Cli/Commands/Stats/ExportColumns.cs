using Kyberware.Cli.Output;
using Kyberware.Cli.Stats;

namespace Kyberware.Cli.Commands.Stats;

/// <summary>The CSV columns of <c>kyberware stats export</c>: one row about the saved report.</summary>
internal static class ExportColumns
{
    /// <summary>The columns: <c>report,format,file,bytes,from,to</c>, the counted period in UTC.</summary>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<StatsExportResult>> Csv() =>
    [
        new("report", result => result.Report),
        new("format", result => result.Format),
        new("file", result => result.File),
        new("bytes", result => StatsFormat.Raw(result.Bytes)),
        new("from", result => StatsFormat.Instant(result.From)),
        new("to", result => StatsFormat.Instant(result.To)),
    ];
}
