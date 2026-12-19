using Kyberware.Cli.Analytics;
using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Stats;

namespace Kyberware.Cli.Commands.Stats;

/// <summary>The columns of <c>kyberware stats breakdown</c>: its table and its CSV.</summary>
internal static class BreakdownColumns
{
    /// <summary>
    /// The table columns: the label under the dimension's header, <c>Clicks</c> (right), <c>Share</c>,
    /// <c>Installs</c> (right) and, when a shown row has one, <c>Value</c> (right, <c>-</c> where absent).
    /// </summary>
    /// <param name="dimension">The dimension.</param>
    /// <param name="withValue">Whether a shown row has a conversion value.</param>
    /// <returns>The columns.</returns>
    public static IReadOnlyList<Column<ShareRow>> Table(StatsDimension dimension, bool withValue)
    {
        ArgumentNullException.ThrowIfNull(dimension);

        Column<ShareRow> label = new(dimension.Header, row => row.Label);
        Column<ShareRow> clicks = new("Clicks", row => DisplayFormat.Count(row.Clicks), AlignRight: true);
        Column<ShareRow> share = new("Share", row => row.Share);
        Column<ShareRow> installs = new("Installs", row => DisplayFormat.Count(row.Installs), AlignRight: true);
        if (!withValue)
        {
            return [label, clicks, share, installs];
        }

        Column<ShareRow> value = new("Value", row => row.Value is decimal amount ? StatsFormat.Value(amount) : null, AlignRight: true);
        return [label, clicks, share, installs, value];
    }

    /// <summary>
    /// The CSV columns: <c>from,to,dimension,key,clicks,installs,value,share</c>, the counted period in UTC on every
    /// row, the API name of the dimension, the key as the server sent it (neutralized against spreadsheet formulas,
    /// like every text cell: visitors choose their language and referrer) and an empty value where there is none.
    /// The value is literal: a sum of conversion values may be negative.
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
            new("value", row => row.Value is decimal amount ? StatsFormat.Raw(amount) : null, Literal: true),
            new("share", row => StatsFormat.Raw(row.Share)),
        ];
    }
}
