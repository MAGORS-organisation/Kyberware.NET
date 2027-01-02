using Kyberware.Cli.Analytics;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Stats;
using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Commands.Stats;

/// <summary>The columns of <c>kyberware stats breakdown</c>: its table and its CSV.</summary>
internal static class BreakdownColumns
{
    /// <summary>
    /// The table columns: the label under the dimension's header, <c>Clicks</c> (right), <c>Share</c>,
    /// <c>Installs</c> (right) and, when a shown row has some, <c>Values</c> (right, <c>-</c> where absent).
    /// </summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="withValues">Whether a shown row has conversion values.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<ShareRow>> Table(StatsDimension dimension, bool withValues)
    {
        ArgumentNullException.ThrowIfNull(dimension);

        Column<ShareRow> label = new(dimension.Header, row => row.Label);
        Column<ShareRow> clicks = new("Clicks", row => DisplayFormat.Count(row.Clicks), AlignRight: true);
        Column<ShareRow> share = new("Share", row => row.Share);
        Column<ShareRow> installs = new("Installs", row => DisplayFormat.Count(row.Installs), AlignRight: true);
        if (!withValues)
        {
            return [label, clicks, share, installs];
        }

        Column<ShareRow> values = new("Values", row => StatsFormat.Values(row.Values), AlignRight: true);
        return [label, clicks, share, installs, values];
    }

    /// <summary>
    /// The CSV columns: <c>from,to,dimension,key,clicks,installs,values,share,values_truncated</c>, the counted period in UTC on every
    /// row, the API name of the dimension, the key as the server sent it (neutralized against spreadsheet formulas,
    /// like every text cell: visitors choose their language and referrer) and the conversion values as one text
    /// (<see cref="CurrencyAmount.ToText"/>), as in the CSV export of the server; empty where there is none.
    /// <c>values_truncated</c> is <c>true</c> when the server left amounts out, and empty otherwise.
    /// </summary>
    /// <param name="apiDimension">The API name of the dimension.</param>
    /// <param name="counted">The counted period.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<StatsBreakdownRow>> Csv(string apiDimension, TimeWindow counted)
    {
        ArgumentNullException.ThrowIfNull(apiDimension);
        ArgumentNullException.ThrowIfNull(counted);

        string from = StatsFormat.Instant(counted.From);
        string to = StatsFormat.Instant(counted.To);
        return
        [
            new("from", _ => from),
            new("to", _ => to),
            new("dimension", _ => apiDimension),
            new("key", row => row.Key),
            new("clicks", row => StatsFormat.Raw(row.Clicks)),
            new("installs", row => StatsFormat.Raw(row.Installs)),
            new("values", row => CurrencyAmount.ToText(row.Values)),
            new("share", row => StatsFormat.Raw(row.Share)),
            new("values_truncated", row => row.ValuesTruncated is true ? "true" : null),
        ];
    }
}
