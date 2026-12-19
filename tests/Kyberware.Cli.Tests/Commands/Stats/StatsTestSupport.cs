using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Infrastructure;
using Kyberware.Cli.Output;
using Kyberware.Cli.Stats;
using Kyberware.Cli.Tests.Stats;

namespace Kyberware.Cli.Tests.Commands.Stats;

/// <summary>
/// What the tests of the <c>kyberware stats</c> commands share besides <see cref="StatsFixtures"/>: the lines a quiet
/// table renders, the cells of a line, and the texts every refusal repeats.
/// </summary>
internal static class StatsTestSupport
{
    /// <summary>The message of a key without <c>analytics:read</c>.</summary>
    public const string ReadAnalyticsMessage = "✗ This API key may not read statistics: that needs a key with the analytics:read scope.";

    /// <summary>The hint line of every access refusal.</summary>
    public const string WhoamiHint = "  `kyberware whoami` shows the key in use.";

    /// <summary>The section heading of the last seven days at <see cref="StatsFixtures.Now"/>, without filters.</summary>
    public const string LastWeek = "2026-11-28 18:42 to 2026-12-05 18:42";

    /// <summary>
    /// The lines of a table as <see cref="OutputWriter"/> renders it with colors off: every column as wide as its
    /// widest cell, two spaces between columns, numbers on the right, and no line ending in spaces.
    /// </summary>
    /// <param name="right">Per column, whether it is aligned on the right.</param>
    /// <param name="rows">The header row, then the data rows, every one with a cell per column.</param>
    /// <returns>The lines.</returns>
    public static string[] Table(bool[] right, params string[][] rows)
    {
        int[] widths = new int[right.Length];
        foreach (string[] row in rows)
        {
            Assert.Equal(right.Length, row.Length);
            for (int i = 0; i < row.Length; i++)
            {
                widths[i] = Math.Max(widths[i], row[i].Length);
            }
        }

        return
        [
            .. rows.Select(row => string.Concat(row.Select((cell, i) =>
            {
                string padded = right[i] ? cell.PadLeft(widths[i]) : cell.PadRight(widths[i]);
                return i == row.Length - 1 ? padded : padded + "  ";
            })).TrimEnd()),
        ];
    }

    /// <summary>The cells of a table line: the text between runs of two or more spaces.</summary>
    /// <param name="line">The line.</param>
    /// <returns>The cells.</returns>
    public static string[] Cells(string line) =>
        line.Split("  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>A share cell of the summary's channels or a breakdown: the bar relative to the largest row, the share of the total.</summary>
    /// <param name="clicks">The clicks of the row.</param>
    /// <param name="largest">The clicks of the largest row shown.</param>
    /// <param name="total">The clicks of every row.</param>
    /// <param name="glyphs">The characters of the bar; <see cref="ChartGlyphs.Full"/> when <see langword="null"/>.</param>
    /// <returns>The cell.</returns>
    public static string Share(long clicks, long largest, long total, ChartGlyphs? glyphs = null) =>
        StatsFormat.ShareCell((decimal)clicks / largest, StatsFormat.Share(clicks, total), glyphs ?? ChartGlyphs.Full);

    /// <summary>The sparkline of a count of buckets 1 to 30 of <see cref="StatsFixtures.DaySeries"/>.</summary>
    /// <param name="divisor">1 for clicks, 10 for installs, 100 for conversions.</param>
    /// <param name="glyphs">The characters; <see cref="ChartGlyphs.Full"/> when <see langword="null"/>.</param>
    /// <returns>The sparkline.</returns>
    public static string DaySparkline(long divisor, ChartGlyphs? glyphs = null) =>
        UnicodeChart.Sparkline([.. Enumerable.Range(1, 30).Select(i => StatsFixtures.DayClicks(i) / divisor)], 30, glyphs);

    /// <summary>
    /// Answers every <c>GET</c> of a path with the framework document of a status, over any answer set before (a
    /// method route wins over a path route).
    /// </summary>
    /// <param name="cli">The harness.</param>
    /// <param name="path">The path.</param>
    /// <param name="status">The status, for example 403.</param>
    public static void Refuse(CliHarness cli, string path, HttpStatusCode status) =>
        cli.AnswerWith(HttpMethod.Get, path, _ => WorkspaceFixtures.StatusResponse(status));

    /// <summary>Answers a path with a 429 and a <c>Retry-After</c> of 2 seconds first, then with a JSON document.</summary>
    /// <param name="cli">The harness.</param>
    /// <param name="path">The path.</param>
    /// <param name="json">The document of the second and later answers.</param>
    public static void RateLimitedOnce(CliHarness cli, string path, string json) =>
        cli.AnswerSequence(
            HttpMethod.Get,
            path,
            RateLimited,
            () => CliHarness.JsonResponse(HttpStatusCode.OK, json));

    /// <summary>The 429 of the server's safety net, with a <c>Retry-After</c> of 2 seconds.</summary>
    /// <returns>The answer.</returns>
    public static HttpResponseMessage RateLimited() =>
        CliHarness.ProblemResponse(HttpStatusCode.TooManyRequests, "rate-limited", retryAfter: TimeSpan.FromSeconds(2));

    /// <summary>A 400 of the analytics binder with one field error and the server's detail.</summary>
    /// <param name="detail">The detail.</param>
    /// <param name="field">The field.</param>
    /// <param name="message">The field error.</param>
    /// <returns>The answer.</returns>
    public static HttpResponseMessage Invalid(string detail, string field, string message) =>
        CliHarness.ProblemResponse(
            HttpStatusCode.BadRequest,
            "validation-failed",
            detail,
            new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] });

    /// <summary>A time series whose totals count nothing, with one empty day bucket.</summary>
    /// <returns>The answer.</returns>
    public static string EmptySeries() =>
        AnalyticsFixtures.TimeSeries(
            "day",
            [AnalyticsFixtures.PointObject(new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero), 0, 0, 0)],
            AnalyticsFixtures.FunnelObject(0, 0, 0, 0, 0.0000m));

    /// <summary>A time series of one bucket with the given totals.</summary>
    /// <param name="totals">The totals.</param>
    /// <returns>The answer.</returns>
    public static string OneBucket(JsonObject totals) =>
        AnalyticsFixtures.TimeSeries(
            "day",
            [AnalyticsFixtures.PointObject(new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero), 10, 1, 0)],
            totals);

    /// <summary>The text of a JSON number as written, for documents whose decimals keep their scale.</summary>
    /// <param name="document">The JSON text.</param>
    /// <param name="name">The member name.</param>
    /// <returns>For example <c>"share": 0.3400</c>.</returns>
    public static string Member(string document, string name)
    {
        int start = document.IndexOf("\"" + name + "\": ", StringComparison.Ordinal);
        Assert.True(start >= 0, "The document has no member " + name + ".");
        int end = document.IndexOfAny([',', '\n', '}'], start);
        return document[start..end];
    }

    /// <summary>The value a <see cref="DisplayFormat.Bytes"/> size shows for a body.</summary>
    /// <param name="body">The body.</param>
    /// <returns>For example <c>42 bytes</c>.</returns>
    public static string Size(byte[] body) => DisplayFormat.Bytes(body.Length);
}
