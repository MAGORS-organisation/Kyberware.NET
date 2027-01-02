using Parquet;
using Parquet.Schema;

namespace Kyberware.Analytics.Postgres;

/// <summary>
/// Apache Parquet export of analytics reports.
/// </summary>
/// <remarks>
/// <para>
/// Column names, order and meaning are identical to <see cref="CsvAnalyticsExporter"/>, so the two
/// formats are the same report in two encodings rather than two subtly different reports. Only the
/// amounts of a breakdown differ: CSV has no lists, so they are one text there. Parquet
/// exists here for the case CSV handles badly: a year of hourly buckets loaded into a warehouse or
/// a notebook, where typed columns and column pruning are worth more than being readable in a text
/// editor.
/// </para>
/// <para>
/// The schema is the contract: the column names are chosen here, next to the CSV headers they must match, instead of
/// falling out of C# property naming.
/// </para>
/// <para>
/// The file has a row group for each <see cref="RowsPerGroup"/> rows. Only the columns of one group are in memory, and a
/// complete group goes to the destination before the next one starts.
/// </para>
/// </remarks>
public sealed class ParquetAnalyticsExporter : IAnalyticsExporter
{
    /// <summary>The rows of one row group.</summary>
    internal const int RowsPerGroup = 10_000;

    /// <inheritdoc />
    public string Format => AnalyticsExportFormats.Parquet;

    /// <inheritdoc />
    public string ContentType => "application/vnd.apache.parquet";

    /// <inheritdoc />
    public string FileExtension => "parquet";

    /// <inheritdoc />
    public Task WriteTimeSeriesAsync(
        Stream destination,
        IReadOnlyList<TimeSeriesPoint> rows,
        CancellationToken ct)
    {
        DataField<DateTime> bucket = new("bucket");
        DataField<long> clicks = new("clicks");
        DataField<long> installs = new("installs");
        DataField<long> conversions = new("conversions");

        return WriteAsync(
            destination,
            new ParquetSchema(bucket, clicks, installs, conversions),
            rows,
            async (group, chunk) =>
            {
                await group.WriteAsync<DateTime>(bucket, Column(chunk, static row => row.Bucket.UtcDateTime), cancellationToken: ct);
                await group.WriteAsync<long>(clicks, Column(chunk, static row => row.Clicks), cancellationToken: ct);
                await group.WriteAsync<long>(installs, Column(chunk, static row => row.Installs), cancellationToken: ct);
                await group.WriteAsync<long>(conversions, Column(chunk, static row => row.Conversions), cancellationToken: ct);
            },
            ct);
    }

    /// <inheritdoc />
    public Task WriteBreakdownAsync(
        Stream destination,
        string dimension,
        IReadOnlyList<BreakdownRow> rows,
        CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dimension);

        DataField<string> dimensionName = new("dimension");
        DataField<string> key = new("key");
        DataField<long> clicks = new("clicks");
        DataField<long> installs = new("installs");
        DataField<string> currency = new("currency", nullable: true);
        DataField<decimal> value = new("value");
        ListField values = new("values", new StructField("element", currency, value));
        DataField<bool?> truncated = new("values_truncated");

        return WriteAsync(
            destination,
            new ParquetSchema(dimensionName, key, clicks, installs, values, truncated),
            rows,
            async (group, chunk) =>
            {
                await group.WriteAsync(dimensionName, Column(chunk, _ => dimension));
                await group.WriteAsync(key, Column(chunk, static row => row.Key));
                await group.WriteAsync<long>(clicks, Column(chunk, static row => row.Clicks), cancellationToken: ct);
                await group.WriteAsync<long>(installs, Column(chunk, static row => row.Installs), cancellationToken: ct);

                AmountColumns amounts = AmountColumns.Of(chunk, values, currency, value);
                await group.WriteAllPartsAsync<ReadOnlyMemory<char>>(
                    currency, amounts.Currencies, amounts.CurrencyLevels, amounts.Repetitions, ct);
                await group.WriteAllPartsAsync<decimal>(value, amounts.Values, amounts.ValueLevels, amounts.Repetitions, ct);
                await group.WriteAsync<bool>(truncated, Column(chunk, static row => row.ValuesTruncated), cancellationToken: ct);
            },
            ct);
    }

    /// <inheritdoc />
    public Task WriteMatchTypesAsync(
        Stream destination,
        IReadOnlyList<MatchTypeSummary> rows,
        CancellationToken ct)
    {
        DataField<string> matchType = new("match_type");
        DataField<long> count = new("count");
        DataField<decimal> confidence = new("average_confidence");

        return WriteAsync(
            destination,
            new ParquetSchema(matchType, count, confidence),
            rows,
            async (group, chunk) =>
            {
                await group.WriteAsync(matchType, Column(chunk, static row => row.MatchType));
                await group.WriteAsync<long>(count, Column(chunk, static row => row.Count), cancellationToken: ct);
                await group.WriteAsync<decimal>(confidence, Column(chunk, static row => row.AverageConfidence), cancellationToken: ct);
            },
            ct);
    }

    private static TValue[] Column<TRow, TValue>(ArraySegment<TRow> rows, Func<TRow, TValue> read)
    {
        TValue[] column = new TValue[rows.Count];

        for (int i = 0; i < column.Length; i++)
        {
            column[i] = read(rows[i]);
        }

        return column;
    }

    /// <summary>Writes the rows group by group.</summary>
    private static async Task WriteAsync<T>(
        Stream destination,
        ParquetSchema schema,
        IReadOnlyList<T> rows,
        Func<ParquetRowGroupWriter, ArraySegment<T>, Task> writeColumns,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(rows);

        await using ParquetGroupBuffer buffer = new();

        await using (ParquetWriter writer = await ParquetWriter.CreateAsync(schema, buffer, cancellationToken: ct))
        {
            T[] chunk = new T[Math.Min(rows.Count, RowsPerGroup)];

            for (int start = 0; start < rows.Count; start += RowsPerGroup)
            {
                int size = Math.Min(rows.Count - start, RowsPerGroup);

                for (int i = 0; i < size; i++)
                {
                    chunk[i] = rows[start + i];
                }

                using (ParquetRowGroupWriter group = writer.CreateRowGroup())
                {
                    await writeColumns(group, new ArraySegment<T>(chunk, 0, size));
                    group.CompleteValidate();
                }

                await buffer.MoveToAsync(destination, ct);
            }
        }

        await buffer.MoveToAsync(destination, ct);
        await destination.FlushAsync(ct);
    }

    /// <summary>The amounts of some rows as the two columns of a list, with the levels that say where each list starts and ends.</summary>
    private sealed record AmountColumns(
        ReadOnlyMemory<char>[] Currencies,
        int[] CurrencyLevels,
        decimal[] Values,
        int[] ValueLevels,
        int[] Repetitions)
    {
        internal static AmountColumns Of(
            ArraySegment<BreakdownRow> rows,
            ListField list,
            DataField currency,
            DataField value)
        {
            List<ReadOnlyMemory<char>> currencies = [];
            List<int> currencyLevels = [];
            List<decimal> values = [];
            List<int> valueLevels = [];
            List<int> repetitions = [];

            // The level of a list that is there and has no element.
            int empty = list.MaxDefinitionLevel - 1;

            foreach (BreakdownRow row in rows)
            {
                // A group without a conversion that has a value gets an empty list, not a zero:
                // BreakdownRow draws that distinction and the export must not erase it.
                if (row.Values.Count == 0)
                {
                    repetitions.Add(0);
                    currencyLevels.Add(empty);
                    valueLevels.Add(empty);
                }

                for (int i = 0; i < row.Values.Count; i++)
                {
                    CurrencyAmount amount = row.Values[i];
                    repetitions.Add(i == 0 ? 0 : currency.MaxRepetitionLevel);
                    values.Add(amount.Value);
                    valueLevels.Add(value.MaxDefinitionLevel);

                    if (amount.Currency is { } code)
                    {
                        currencies.Add(code.AsMemory());
                        currencyLevels.Add(currency.MaxDefinitionLevel);
                    }
                    else
                    {
                        currencyLevels.Add(currency.MaxDefinitionLevel - 1);
                    }
                }
            }

            return new AmountColumns([.. currencies], [.. currencyLevels], [.. values], [.. valueLevels], [.. repetitions]);
        }
    }
}
