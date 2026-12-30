using System.Net;
using System.Text;
using System.Text.RegularExpressions;

using ClickHouse.Client.ADO;

using Kyberware.Analytics.ClickHouse;
using Kyberware.Analytics.Postgres;
using Kyberware.Domain.Analytics;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace Kyberware.UnitTests.Analytics;

/// <summary>
/// The statements that the reports send to ClickHouse, and how they read the answer. The driver is the real one, and the
/// server is a stub, so these tests do not prove that a server accepts a statement.
/// </summary>
public sealed class ClickHouseClickAnalyticsStoreTests
{
    private static readonly AnalyticsQuery Query = new()
    {
        TenantId = Guid.Parse("0193a7c2-0000-7000-8000-00000000a001"),
        From = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero),
        To = new DateTimeOffset(2026, 12, 8, 0, 0, 0, TimeSpan.Zero),
        LinkId = 7319422148110589953,
        CampaignId = Guid.Parse("0193a7c2-0000-7000-8000-00000000c001"),
        Country = "SK",
        Platform = "ios",
    };

    [Fact]
    public async Task Breakdown_MakesOneRowOfTheAmountsOfAKey()
    {
        using ClickHouseStub server = new(ClickHouseStub.Rows(
            ("SK", 20, 3, "EUR", 1_205_000, 3),
            ("SK", 20, 3, "", 30_000, 3),
            ("DE", 7, 1, "", null, 0)));

        IReadOnlyList<BreakdownRow> rows = await Store(server).GetBreakdownAsync(Query, "country", TestContext.Current.CancellationToken);

        Assert.Equal(
            ["SK 20 3 [EUR=120.5;unknown=3]", "DE 7 1 []"],
            rows.Select(row => $"{row.Key} {row.Clicks} {row.Installs} [{Amounts(row)}]"));
        Assert.Equal([true, null], rows.Select(row => row.ValuesTruncated));

        // The driver can drop the zeros at the end of a decimal.
        static string Amounts(BreakdownRow row) =>
            string.Join(';', row.Values.Select(amount => FormattableString.Invariant($"{amount.Currency ?? "unknown"}={amount.Value:0.####}")));
    }

    [Fact]
    public async Task Breakdown_FindsTheClickOfAConversion_ThroughItsInstallation_InOneTenant()
    {
        using ClickHouseStub server = new([]);

        _ = await Store(server).GetBreakdownAsync(Query, "campaign", TestContext.Current.CancellationToken);

        string attributed = Part("attributed");
        string amounts = Part("amounts");
        Assert.Contains("INNER JOIN click_events AS ce ON ce.click_id = a.click_id", attributed, StringComparison.Ordinal);
        Assert.Contains("FROM attributed AS t", amounts, StringComparison.Ordinal);
        Assert.Contains("INNER JOIN installs AS ins FINAL ON ins.id = t.attributed_install", amounts, StringComparison.Ordinal);
        Assert.Contains(
            "INNER JOIN sdk_events AS s ON s.app_id = ins.app_id AND s.install_id = ins.install_id", amounts, StringComparison.Ordinal);
        Assert.Contains("s.occurred_at >= t.clicked_at", amounts, StringComparison.Ordinal);
        Assert.DoesNotContain("s.click_id", amounts, StringComparison.Ordinal);

        foreach ((string alias, string part) in new[] { ("a", attributed), ("ce", attributed), ("ins", amounts), ("s", amounts) })
        {
            Assert.Contains($" {alias}.tenant_id = toUUID({{tenantId:String}})", part, StringComparison.Ordinal);
        }

        string Part(string name) =>
            Regex.Match(Assert.Single(server.Statements), name + @" AS\s+\(\n(.+?)\n\)", RegexOptions.Singleline).Groups[1].Value;
    }

    [Fact]
    public async Task Breakdown_LimitsTheAmountsOfAKeyAndOfTheReport_AsThePostgreSqlProviderDoes()
    {
        using ClickHouseStub server = new([]);

        _ = await Store(server).GetBreakdownAsync(Query, "country", TestContext.Current.CancellationToken);

        string statement = Assert.Single(server.Statements);
        Assert.Matches(@"ORDER BY has\(\{currencies:Array\(String\)\}, toString\(amount_currency\)\) DESC, abs\(amount\) DESC", statement);
        Assert.Contains("WHERE place <= {amountsPerKey:UInt32}", statement, StringComparison.Ordinal);
        Assert.Contains("LIMIT {amountsPerReport:UInt32}", statement, StringComparison.Ordinal);
        string parameters = Uri.UnescapeDataString(server.Address!.Query);
        Assert.Contains("param_currencies=['AED','AFN',", parameters, StringComparison.Ordinal);
        Assert.Contains("param_amountsPerKey=200", parameters, StringComparison.Ordinal);
        Assert.Contains("param_amountsPerReport=100000", parameters, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheSeriesAndTheFunnel_FindTheLinkOfAConversion_ThroughItsInstallation_InOneTenant()
    {
        using ClickHouseStub server = new([]);
        ClickHouseClickAnalyticsStore store = Store(server);

        _ = await store.GetTimeSeriesAsync(Query, TestContext.Current.CancellationToken);
        _ = await store.GetFunnelAsync(Query, TestContext.Current.CancellationToken);

        Assert.Equal(2, server.Statements.Count);

        foreach (string statement in server.Statements)
        {
            string conversions = Regex.Match(statement, @"FROM sdk_events AS s\n.+?s\.occurred_at >= t\.attributed_at", RegexOptions.Singleline).Value;
            Assert.Contains("ON t.attributed_app = s.app_id AND t.attributed_install = s.install_id", conversions, StringComparison.Ordinal);
            Assert.Contains("INNER JOIN installs AS ins FINAL ON ins.id = a.install_id", conversions, StringComparison.Ordinal);
            Assert.Contains("a.link_id = {linkId:Int64}", conversions, StringComparison.Ordinal);
            Assert.Contains("a.link_id IN (SELECT id FROM links FINAL", conversions, StringComparison.Ordinal);
            Assert.Contains("lower(ins.platform) = {platform:String}", conversions, StringComparison.Ordinal);
            Assert.DoesNotContain("s.link_id", statement, StringComparison.Ordinal);

            // A direct open has an empty click identifier here, and so has each click in the consent mode "off". Without this
            // condition, the join has a row for each pair of them.
            Assert.Contains("LEFT JOIN click_events AS ce ON ce.click_id = a.click_id", conversions, StringComparison.Ordinal);
            Assert.Contains(" AND ce.click_id != ''\n", conversions, StringComparison.Ordinal);

            foreach (string alias in new[] { "a", "ins", "s" })
            {
                Assert.Contains($" {alias}.tenant_id = toUUID({{tenantId:String}})", conversions, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task TheConversionsOfAPlatform_AreTheOnesOfItsInstallations()
    {
        using ClickHouseStub server = new([]);
        AnalyticsQuery ofPlatform = Query with { LinkId = null, CampaignId = null };
        ClickHouseClickAnalyticsStore store = Store(server);

        _ = await store.GetFunnelAsync(ofPlatform, TestContext.Current.CancellationToken);
        _ = await store.GetFunnelAsync(ofPlatform with { Platform = null }, TestContext.Current.CancellationToken);

        Assert.Contains(
            "(s.app_id, s.install_id) IN (SELECT ins.app_id, ins.install_id FROM installs AS ins FINAL "
            + "WHERE ins.tenant_id = toUUID({tenantId:String}) AND lower(ins.platform) = {platform:String})",
            server.Statements[0],
            StringComparison.Ordinal);
        Assert.DoesNotContain("attributed_at", server.Statements[0], StringComparison.Ordinal);
        Assert.DoesNotContain("installs AS ins", server.Statements[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task EachStatement_HasTheAliasOfATable_BeforeFinal()
    {
        // ClickHouse reads "installs FINAL AS i" as a syntax error, so a report with it never gives an answer.
        using ClickHouseStub server = new([]);
        ClickHouseClickAnalyticsStore store = Store(server);

        _ = await store.GetTimeSeriesAsync(Query, TestContext.Current.CancellationToken);
        _ = await store.GetFunnelAsync(Query, TestContext.Current.CancellationToken);
        _ = await store.GetMatchTypesAsync(Query, TestContext.Current.CancellationToken);
        _ = await store.GetBreakdownAsync(Query, "campaign", TestContext.Current.CancellationToken);

        Assert.Equal(4, server.Statements.Count);
        Assert.All(server.Statements, statement => Assert.Contains(" FINAL", statement, StringComparison.Ordinal));
        Assert.All(server.Statements, statement => Assert.DoesNotContain("FINAL AS", statement, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheTwoProviders_HaveTheSameDimensions()
    {
        using ClickHouseStub server = new([]);
        ClickHouseClickAnalyticsStore store = Store(server);

        foreach (string dimension in AnalyticsDimensions.Names)
        {
            _ = await store.GetBreakdownAsync(Query, dimension, TestContext.Current.CancellationToken);
        }

        Assert.Equal(AnalyticsDimensions.Names.Count, server.Statements.Count);
        _ = await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => store.GetBreakdownAsync(Query, "ab_variant", TestContext.Current.CancellationToken));
    }

    private static ClickHouseClickAnalyticsStore Store(ClickHouseStub server) =>
        new(server, NullLogger<ClickHouseClickAnalyticsStore>.Instance);

    /// <summary>A server that keeps each statement and gives the same rows for all of them.</summary>
    private sealed class ClickHouseStub : IClickHouseConnectionFactory, IDisposable
    {
        private readonly Handler _server;
        private readonly HttpClient _http;

        public ClickHouseStub(byte[] rows)
        {
            _server = new Handler(rows);
            _http = new HttpClient(_server);
        }

        public List<string> Statements => _server.Statements;

        /// <summary>The address of the last statement. It has the parameters.</summary>
        public Uri? Address => _server.Address;

        public int CommandTimeoutSeconds => 5;

        /// <summary>The answer to a breakdown in the format <c>RowBinaryWithNamesAndTypes</c>.</summary>
        /// <param name="rows">Key, clicks, installs, currency, the amount in ten thousandths, and the number of the amounts of the key.</param>
        public static byte[] Rows(params (string Key, long Clicks, long Installs, string Currency, Int128? Amount, long AmountCount)[] rows)
        {
            using MemoryStream bytes = new();
            using BinaryWriter writer = new(bytes, Encoding.UTF8);
            string[] columns =
            [
                "key", "clicks", "installs", "amount_currency", "amount", "amount_count",
                "String", "Int64", "Int64", "LowCardinality(String)", "Nullable(Decimal(38, 4))", "Int64",
            ];
            writer.Write7BitEncodedInt(columns.Length / 2);
            Array.ForEach(columns, writer.Write);

            foreach ((string key, long clicks, long installs, string currency, Int128? amount, long amountCount) in rows)
            {
                writer.Write(key);
                writer.Write(clicks);
                writer.Write(installs);
                writer.Write(currency);
                writer.Write(amount is null);

                if (amount is { } value)
                {
                    writer.Write((ulong)value);
                    writer.Write((ulong)(value >> 64));
                }

                writer.Write(amountCount);
            }

            writer.Flush();

            return bytes.ToArray();
        }

        public async Task<ClickHouseConnection> OpenAsync(CancellationToken ct)
        {
            ClickHouseConnection connection = new("Host=clickhouse.test;Compression=false", _http);
            await connection.OpenAsync(ct);

            return connection;
        }

        public void Dispose()
        {
            _http.Dispose();
            _server.Dispose();
        }

        private sealed class Handler(byte[] rows) : HttpMessageHandler
        {
            public List<string> Statements { get; } = [];

            public Uri? Address { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                string statement = await request.Content!.ReadAsStringAsync(cancellationToken);

                if (statement.Contains("version()", StringComparison.Ordinal))
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("24.3.1.1\tUTC\n") };
                }

                Address = request.RequestUri;
                Statements.Add(statement.ReplaceLineEndings("\n"));

                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(rows) };
            }
        }
    }
}
