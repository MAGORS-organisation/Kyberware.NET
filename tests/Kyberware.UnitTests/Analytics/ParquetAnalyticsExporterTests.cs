using System.Globalization;

using Kyberware.Analytics.Postgres;
using Kyberware.Domain.Analytics;

using Parquet;
using Parquet.Schema;
using Parquet.Serialization;

using Xunit;

namespace Kyberware.UnitTests.Analytics;

/// <summary>The Parquet file of a breakdown, read back as another program reads it.</summary>
public sealed class ParquetAnalyticsExporterTests
{
    [Fact]
    public async Task WriteBreakdownAsync_WritesTheAmountsOfARow_AsAList()
    {
        using var output = new MemoryStream();

        await new ParquetAnalyticsExporter().WriteBreakdownAsync(
            output,
            "country",
            [
                new BreakdownRow("SK", Clicks: 12, Installs: 3)
                {
                    Values =
                    [
                        new CurrencyAmount { Currency = "EUR", Value = 120.5000m },
                        new CurrencyAmount { Currency = "USD", Value = -5.0000m },
                        new CurrencyAmount { Value = 99_999_999_999_999.9999m },
                    ],
                },
                new BreakdownRow("DE", Clicks: 7, Installs: 1) { Values = [], ValuesTruncated = true },
                new BreakdownRow("unknown", Clicks: 1, Installs: 1) { Values = [new CurrencyAmount { Currency = "CZK", Value = 0m }] },
            ],
            TestContext.Current.CancellationToken);

        output.Position = 0;
        DeserializationResult<Dictionary<string, object>> file =
            await ParquetSerializer.DeserializeUntypedAsync(output, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(["dimension", "key", "clicks", "installs", "values", "values_truncated"], file.Schema.Fields.Select(field => field.Name));
        Assert.IsType<ListField>(file.Schema.Fields[^2]);
        Assert.Equal(
            [
                "country SK 12 3 [EUR 120.5, USD -5, null 99999999999999.9999]",
                "country DE 7 1 [] truncated",
                "country unknown 1 1 [CZK 0]",
            ],
            file.Data.Select(Describe));
    }

    /// <summary>A file goes to a slow client, so it must never be complete in the memory that all tenants share.</summary>
    [Fact]
    public async Task ALargeReport_GoesOutGroupByGroup_WithoutASynchronousWrite()
    {
        const int Rows = (2 * ParquetAnalyticsExporter.RowsPerGroup) + 1;
        await using AnswerOfAServer answer = new();
        BreakdownRow[] report =
        [
            .. Enumerable.Range(0, Rows).Select(i => new BreakdownRow($"host-{Guid.NewGuid():N}.example", Rows - i, i)
            {
                Values = [.. Enumerable.Range(0, i % 3).Select(n => new CurrencyAmount { Currency = n == 0 ? "EUR" : null, Value = i + n })],
            }),
        ];

        await new ParquetAnalyticsExporter().WriteBreakdownAsync(answer, "referrer_host", report, TestContext.Current.CancellationToken);

        Assert.True(answer.LargestWrite < answer.Content.Length * 0.6, $"{answer.LargestWrite} of {answer.Content.Length} bytes in one piece");
        answer.Content.Position = 0;
        await using (ParquetReader reader = await ParquetReader.CreateAsync(answer.Content, cancellationToken: TestContext.Current.CancellationToken))
        {
            Assert.Equal(3, reader.RowGroupCount);
        }

        answer.Content.Position = 0;
        DeserializationResult<Dictionary<string, object>> file =
            await ParquetSerializer.DeserializeUntypedAsync(answer.Content, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(
            report.Select(row => string.Create(
                CultureInfo.InvariantCulture,
                $"referrer_host {row.Key} {row.Clicks} {row.Installs} [{string.Join(", ", row.Values.Select(amount => $"{amount.Currency ?? "null"} {amount.Value}"))}]")),
            file.Data.Select(Describe));
    }

    [Fact]
    public async Task AReportWithoutARow_IsAFileWithoutARow()
    {
        using MemoryStream output = new();

        await new ParquetAnalyticsExporter().WriteTimeSeriesAsync(output, [], TestContext.Current.CancellationToken);

        output.Position = 0;
        DeserializationResult<Dictionary<string, object>> file =
            await ParquetSerializer.DeserializeUntypedAsync(output, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(["bucket", "clicks", "installs", "conversions"], file.Schema.Fields.Select(field => field.Name));
        Assert.Empty(file.Data);
    }

    private static string Describe(Dictionary<string, object> row)
    {
        // The reader leaves a null out.
        IEnumerable<string> amounts = ((IEnumerable<object>)row["values"])
            .Cast<Dictionary<string, object>>()
            .Select(amount => string.Create(
                CultureInfo.InvariantCulture,
                $"{amount.GetValueOrDefault("currency", "null")} {(decimal)amount["value"]:0.####}"));

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{row["dimension"]} {row["key"]} {row["clicks"]} {row["installs"]} [{string.Join(", ", amounts)}]{(row.GetValueOrDefault("values_truncated") is true ? " truncated" : "")}");
    }

    /// <summary>The body of an answer: as Kestrel does, it refuses each synchronous write.</summary>
    private sealed class AnswerOfAServer : Stream
    {
        public MemoryStream Content { get; } = new();

        public int LargestWrite { get; private set; }

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            LargestWrite = Math.Max(LargestWrite, buffer.Length);
            await Content.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override void Flush() => throw new InvalidOperationException("Synchronous operations are disallowed.");

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new InvalidOperationException("Synchronous operations are disallowed.");

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            Content.Dispose();
            base.Dispose(disposing);
        }
    }
}
