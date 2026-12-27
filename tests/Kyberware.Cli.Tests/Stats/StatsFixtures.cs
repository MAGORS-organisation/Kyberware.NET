using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

using Kyberware.Cli.Tests.Commands;
using Kyberware.Cli.Tests.Http;
using Kyberware.Domain.Analytics;

namespace Kyberware.Cli.Tests.Stats;

/// <summary>
/// What the <c>stats</c> tests share: the clock of the spec's examples (2026-12-05T17:42:13Z in Europe/Bratislava),
/// the time zones of the plan tests, the analytics paths, query decoding, answers routed by the period of a part,
/// and the series, breakdown and quality answers of the examples.
/// </summary>
internal static class StatsFixtures
{
    /// <summary>The time series path.</summary>
    public const string TimeSeriesPath = "/api/v1/analytics/timeseries";

    /// <summary>The funnel path.</summary>
    public const string FunnelsPath = "/api/v1/analytics/funnels";

    /// <summary>The attribution quality path.</summary>
    public const string QualityPath = "/api/v1/analytics/attribution-quality";

    /// <summary>The breakdown path.</summary>
    public const string BreakdownPath = "/api/v1/analytics/breakdown";

    /// <summary>The export path.</summary>
    public const string ExportPath = "/api/v1/analytics/export";

    /// <summary>The workspace path.</summary>
    public const string TenantPath = "/api/v1/tenants/me";

    /// <summary>The template list path.</summary>
    public const string TemplatesPath = "/api/v1/links/templates";

    /// <summary>The start of the default period at <see cref="Now"/>, on the wire.</summary>
    public const string DefaultFrom = "2026-11-05T17:42:13Z";

    /// <summary>The end of the default period at <see cref="Now"/>, on the wire.</summary>
    public const string DefaultTo = "2026-12-05T17:42:13Z";

    /// <summary>The query of the default period.</summary>
    public const string DefaultWindow = "from=" + DefaultFrom + "&to=" + DefaultTo;

    /// <summary>The query of the default comparison period: the previous 30 days in whole UTC days.</summary>
    public const string DefaultPreviousWindow = "from=2026-10-06T00:00:00Z&to=2026-11-05T00:00:00Z";

    /// <summary>The section heading of the default period without filters.</summary>
    public const string DefaultHeading = "2026-11-05 18:42 to 2026-12-05 18:42 · bots excluded";

    /// <summary>The instant of the spec's examples.</summary>
    public static readonly DateTimeOffset Now = new(2026, 12, 5, 17, 42, 13, TimeSpan.Zero);

    /// <summary>Europe/Bratislava: UTC+1, UTC+2 in summer.</summary>
    public static TimeZoneInfo Bratislava { get; } = Zone("Europe/Bratislava", "Central Europe Standard Time");

    /// <summary>America/New_York: UTC−5, UTC−4 in summer.</summary>
    public static TimeZoneInfo NewYork { get; } = Zone("America/New_York", "Eastern Standard Time");

    /// <summary>Pacific/Honolulu: UTC−10 all year.</summary>
    public static TimeZoneInfo Honolulu { get; } = Zone("Pacific/Honolulu", "Hawaiian Standard Time");

    /// <summary>Pacific/Auckland: UTC+12, UTC+13 in the southern summer.</summary>
    public static TimeZoneInfo Auckland { get; } = Zone("Pacific/Auckland", "New Zealand Standard Time");

    /// <summary>The heading line of every stats table against the harness's server and workspace.</summary>
    public static string HeadingLine => "Kyberware CLI " + CliApplication.ProductVersion + "  · go.example.test · workspace Acme Corp";

    /// <summary>A harness at <see cref="Now"/> in Europe/Bratislava.</summary>
    /// <returns>The harness, which the caller disposes.</returns>
    public static CliHarness Harness() => new() { Now = Now, LocalTimeZone = Bratislava };

    /// <summary>The decoded query of a captured request, without the question mark.</summary>
    /// <param name="request">The request.</param>
    /// <returns>For example <c>from=2026-11-05T17:42:13Z&amp;to=…</c>.</returns>
    public static string Query(CapturedRequest request) => Uri.UnescapeDataString(request.Uri.Query.TrimStart('?'));

    /// <summary>A parameter of a request's query, decoded.</summary>
    /// <param name="request">The request.</param>
    /// <param name="name">The parameter.</param>
    /// <returns>Its value, or <see langword="null"/>.</returns>
    public static string? Param(HttpRequestMessage request, string name)
    {
        string query = request.RequestUri!.Query.TrimStart('?');
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = pair.IndexOf('=', StringComparison.Ordinal);
            string key = Uri.UnescapeDataString(equals < 0 ? pair : pair[..equals]);
            if (string.Equals(key, name, StringComparison.Ordinal))
            {
                return equals < 0 ? string.Empty : Uri.UnescapeDataString(pair[(equals + 1)..]);
            }
        }

        return null;
    }

    /// <summary>The method, path and decoded query of every request, in order.</summary>
    /// <param name="cli">The harness.</param>
    /// <returns>For example <c>GET /api/v1/analytics/funnels?from=…</c>.</returns>
    public static string[] RequestLines(CliHarness cli) =>
        [.. cli.Requests.Select(request =>
            request.Method.Method + " " + request.Uri.AbsolutePath + (request.Uri.Query.Length > 1 ? "?" + Query(request) : string.Empty))];

    /// <summary>Fails when any request carried an <c>Idempotency-Key</c> or was not a <c>GET</c>.</summary>
    /// <param name="cli">The harness.</param>
    public static void AssertOnlyReads(CliHarness cli)
    {
        Assert.All(cli.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
        Assert.DoesNotContain(cli.Requests, request => request.Headers.ContainsKey("Idempotency-Key"));
    }

    /// <summary>Answers a path with a JSON document chosen by the <c>from</c> of the request.</summary>
    /// <param name="cli">The harness.</param>
    /// <param name="path">The path.</param>
    /// <param name="answers">The documents by <c>from</c> as sent (<c>yyyy-MM-ddTHH:mm:ssZ</c>).</param>
    public static void AnswerByFrom(CliHarness cli, string path, IReadOnlyDictionary<string, string> answers) =>
        cli.AnswerWith(
            HttpMethod.Get,
            path,
            request => answers.TryGetValue(Param(request, "from") ?? string.Empty, out string? json)
                ? CliHarness.JsonResponse(HttpStatusCode.OK, json)
                : CliHarness.ProblemResponse(HttpStatusCode.BadRequest, "validation-failed", "Unexpected period in the test."));

    /// <summary>Answers a path with one JSON document for every request.</summary>
    /// <param name="cli">The harness.</param>
    /// <param name="path">The path.</param>
    /// <param name="json">The document.</param>
    public static void AnswerJson(CliHarness cli, string path, string json) => cli.Answer(HttpMethod.Get, path, HttpStatusCode.OK, json);

    /// <summary>Answers a path with the 403 the server writes for a missing role or scope.</summary>
    /// <param name="cli">The harness.</param>
    /// <param name="path">The path.</param>
    public static void Forbid(CliHarness cli, string path) => cli.AnswerStatus(path, HttpStatusCode.Forbidden);

    /// <summary>
    /// A day series of the default period: 31 buckets from 2026-11-05T00:00Z (the first one partial), the clicks of
    /// bucket <c>i</c> <see cref="DayClicks"/>, installs a tenth and conversions a hundredth of them.
    /// </summary>
    /// <param name="totals">The totals the server reports.</param>
    /// <returns>The answer.</returns>
    public static string DaySeries(JsonObject totals) =>
        AnalyticsFixtures.TimeSeries(
            "day",
            Enumerable.Range(0, 31).Select(i => AnalyticsFixtures.PointObject(
                new DateTimeOffset(2026, 11, 5, 0, 0, 0, TimeSpan.Zero).AddDays(i),
                DayClicks(i),
                DayClicks(i) / 10,
                DayClicks(i) / 100)),
            totals);

    /// <summary>The clicks of bucket <c>i</c> of <see cref="DaySeries"/>.</summary>
    /// <param name="i">The bucket.</param>
    /// <returns>The clicks.</returns>
    public static long DayClicks(int i) => 1000 + ((i * 37) % 700);

    /// <summary>A series with buckets of a grain, all with the same counts.</summary>
    /// <param name="grain">The grain.</param>
    /// <param name="first">The first bucket.</param>
    /// <param name="step">The length of a bucket.</param>
    /// <param name="count">The number of buckets.</param>
    /// <param name="totals">The totals.</param>
    /// <returns>The answer.</returns>
    public static string FlatSeries(string grain, DateTimeOffset first, TimeSpan step, int count, JsonObject totals) =>
        AnalyticsFixtures.TimeSeries(
            grain,
            Enumerable.Range(0, count).Select(i => AnalyticsFixtures.PointObject(first + (step * i), 10, 1, 0)),
            totals);

    /// <summary>The totals of the example: 52,431 clicks, 6,523 installs, 5,102 attributed, 812 conversions.</summary>
    /// <returns>The totals.</returns>
    public static JsonObject ExampleTotals() => AnalyticsFixtures.FunnelObject(52431, 6523, 5102, 812, 0.0155m);

    /// <summary>The totals of the example's comparison period.</summary>
    /// <returns>The answer of the funnel.</returns>
    public static string ExamplePrevious() => AnalyticsFixtures.Funnel(46651, 6266, 4980, 837, 0.0179m);

    /// <summary>The attribution quality of the example, with every method.</summary>
    /// <returns>The answer.</returns>
    public static string ExampleQuality() =>
        AnalyticsFixtures.Quality(
            5088,
            913,
            522,
            0.71m,
            AnalyticsFixtures.MatchTypeObject("install_referrer", 3902, 1.00m),
            AnalyticsFixtures.MatchTypeObject("probabilistic", 913, 0.71m),
            AnalyticsFixtures.MatchTypeObject("login", 801, 1.00m),
            AnalyticsFixtures.MatchTypeObject("none", 522, 0.00m),
            AnalyticsFixtures.MatchTypeObject("claim_code", 250, 1.00m),
            AnalyticsFixtures.MatchTypeObject("direct_open", 135, 1.00m));

    /// <summary>A quality with an unknown method, which the server counts as not matched.</summary>
    /// <returns>The answer.</returns>
    public static string QualityWithUnknownMethod() =>
        AnalyticsFixtures.Quality(
            90,
            0,
            10,
            0.00m,
            AnalyticsFixtures.MatchTypeObject("install_referrer", 90, 1.00m),
            AnalyticsFixtures.MatchTypeObject("fingerprint", 10, 0.00m));

    /// <summary>A quality without installs.</summary>
    /// <returns>The answer.</returns>
    public static string EmptyQuality() => AnalyticsFixtures.Quality(0, 0, 0, 0.00m);

    /// <summary>The channel rows of the example: seven channels whose clicks add up to the example's 52,431.</summary>
    /// <returns>The rows.</returns>
    public static JsonObject[] ExampleChannels() =>
    [
        AnalyticsFixtures.RowObject("in_app_ig", 17826, 2198, ("EUR", 1204.5000m), (null, 3.0000m)),
        AnalyticsFixtures.RowObject("browser", 14681, 1900),
        AnalyticsFixtures.RowObject("in_app_fb", 7340, 900),
        AnalyticsFixtures.RowObject("in_app_whatsapp", 4719, 600),
        AnalyticsFixtures.RowObject("in_app_tiktok", 4000, 500),
        AnalyticsFixtures.RowObject("unknown", 2000, 250),
        AnalyticsFixtures.RowObject("in_app_x", 1865, 175),
    ];

    /// <summary>
    /// Answers every read of the default <c>stats summary</c>: the workspace, the example's day series, its
    /// comparison period, its quality and its channels.
    /// </summary>
    /// <param name="cli">The harness.</param>
    public static void AnswerExampleSummary(CliHarness cli)
    {
        cli.AnswerTenant();
        AnswerJson(cli, TimeSeriesPath, DaySeries(ExampleTotals()));
        AnswerJson(cli, FunnelsPath, ExamplePrevious());
        AnswerJson(cli, QualityPath, ExampleQuality());
        AnswerJson(cli, BreakdownPath, AnalyticsFixtures.Breakdown("channel", ExampleChannels()));
    }

    /// <summary>The conversion values of a row, one amount for each currency.</summary>
    /// <param name="amounts">The currency, or <see langword="null"/>, and the sum of each amount.</param>
    /// <returns>The amounts.</returns>
    public static IReadOnlyList<CurrencyAmount> Amounts(params (string? Currency, decimal Value)[] amounts) =>
        [.. amounts.Select(amount => new CurrencyAmount { Currency = amount.Currency, Value = amount.Value })];

    /// <summary>
    /// Rows of a breakdown as texts, for example <c>SK 15 3 [EUR=2.2500]</c>: two rows with equal lists of amounts are not
    /// equal themselves.
    /// </summary>
    /// <param name="rows">The rows.</param>
    /// <returns>The key, the clicks, the installs and the amounts of each row.</returns>
    public static string[] Texts(IEnumerable<BreakdownRow> rows) =>
    [
        .. rows.Select(row => string.Create(
            CultureInfo.InvariantCulture,
            $"{row.Key} {row.Clicks} {row.Installs} [{CurrencyAmount.ToText(row.Values)}]")),
    ];

    /// <summary>Rows of a breakdown by country: <paramref name="count"/> countries, AA first, with falling clicks.</summary>
    /// <param name="count">The number of rows.</param>
    /// <returns>The rows.</returns>
    public static JsonObject[] Countries(int count) =>
    [
        .. Enumerable.Range(0, count).Select(i => AnalyticsFixtures.RowObject(
            CountryKey(i),
            1000 - i,
            100 - (i % 100))),
    ];

    /// <summary>The key of row <c>i</c> of <see cref="Countries"/>: two letters, AA, AB, … BA, ….</summary>
    /// <param name="i">The row.</param>
    /// <returns>The key.</returns>
    public static string CountryKey(int i) =>
        string.Create(CultureInfo.InvariantCulture, $"{(char)('A' + ((i / 26) % 26))}{(char)('A' + (i % 26))}");

    /// <summary>A breakdown page of 5000 rows, which the server may have cut.</summary>
    /// <param name="dimension">The API name of the dimension.</param>
    /// <returns>The answer.</returns>
    public static string FullPage(string dimension) =>
        AnalyticsFixtures.Breakdown(
            dimension,
            [.. Enumerable.Range(0, 5000).Select(i => AnalyticsFixtures.RowObject("k" + i.ToString("D4", CultureInfo.InvariantCulture), 5000 - i, 0))]);

    /// <summary>A time zone by its IANA id, or by its Windows id where the IANA id is not known (invariant globalization on Windows).</summary>
    /// <param name="iana">The IANA id.</param>
    /// <param name="windows">The Windows id.</param>
    /// <returns>The zone.</returns>
    private static TimeZoneInfo Zone(string iana, string windows)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(iana);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById(windows);
        }
    }
}
