using System.Text.Json.Nodes;

namespace Kyberware.Cli.Tests.Commands;

/// <summary>
/// JSON answers of the analytics API for the fake server, shared by the <c>stats</c> and <c>watch</c>
/// tests (part 7): time series, breakdowns, funnels, attribution quality and the snapshots of the live
/// stream, each built as a <see cref="JsonObject"/> a test can change before it is serialized.
/// </summary>
/// <remarks>
/// The shapes are those the server writes with its <c>AnalyticsJsonContext</c>: snake_case member
/// names in the order of the server's records, absent values left out, decimals with their scale
/// (<c>0.1240</c> stays <c>0.1240</c>) and times as ISO 8601 with their offset. Builders that only one
/// area needs live in that area's test folder.
/// </remarks>
internal static class AnalyticsFixtures
{
    /// <summary>The event type of a snapshot on the live stream.</summary>
    public const string SnapshotEvent = "snapshot";

    /// <summary>The event type of a heartbeat on the live stream: nothing changed, the data is empty.</summary>
    public const string HeartbeatEvent = "heartbeat";

    /// <summary>
    /// A funnel summary, the answer of <c>GET /api/v1/analytics/funnels</c> and the <c>totals</c> of a
    /// time series: <c>{"clicks":…,"installs":…,"attributed":…,"conversions":…,"conversion_rate":…}</c>.
    /// </summary>
    /// <param name="clicks">The clicks.</param>
    /// <param name="installs">The installs.</param>
    /// <param name="attributed">The attributed installs.</param>
    /// <param name="conversions">The conversions.</param>
    /// <param name="conversionRate">The conversion rate as the server computed it, written with its scale.</param>
    /// <returns>The object.</returns>
    public static JsonObject FunnelObject(long clicks, long installs, long attributed, long conversions, decimal conversionRate) =>
        new()
        {
            ["clicks"] = clicks,
            ["installs"] = installs,
            ["attributed"] = attributed,
            ["conversions"] = conversions,
            ["conversion_rate"] = conversionRate,
        };

    /// <summary>The answer of <c>GET /api/v1/analytics/funnels</c>.</summary>
    /// <param name="clicks">The clicks.</param>
    /// <param name="installs">The installs.</param>
    /// <param name="attributed">The attributed installs.</param>
    /// <param name="conversions">The conversions.</param>
    /// <param name="conversionRate">The conversion rate, written with its scale.</param>
    /// <returns>The JSON document.</returns>
    public static string Funnel(long clicks, long installs, long attributed, long conversions, decimal conversionRate) =>
        FunnelObject(clicks, installs, attributed, conversions, conversionRate).ToJsonString();

    /// <summary>
    /// The data of a snapshot on <c>GET /api/v1/analytics/stream</c>: the funnel summary of the moving
    /// window, exactly as the server serializes it, the decimal with its scale.
    /// </summary>
    /// <param name="clicks">The clicks.</param>
    /// <param name="installs">The installs.</param>
    /// <param name="attributed">The attributed installs.</param>
    /// <param name="conversions">The conversions.</param>
    /// <param name="conversionRate">The conversion rate, written with its scale.</param>
    /// <returns>The JSON text of the event's data.</returns>
    public static string Snapshot(long clicks, long installs, long attributed, long conversions, decimal conversionRate) =>
        Funnel(clicks, installs, attributed, conversions, conversionRate);

    /// <summary>A snapshot event for <see cref="CliHarness.EventStreamResponse"/> and <see cref="CliHarness.AnswerEventStream"/>.</summary>
    /// <param name="clicks">The clicks.</param>
    /// <param name="installs">The installs.</param>
    /// <param name="attributed">The attributed installs.</param>
    /// <param name="conversions">The conversions.</param>
    /// <param name="conversionRate">The conversion rate, written with its scale.</param>
    /// <returns>The event type <see cref="SnapshotEvent"/> and the <see cref="Snapshot"/> data.</returns>
    public static (string Event, string Data) SnapshotItem(
        long clicks,
        long installs,
        long attributed,
        long conversions,
        decimal conversionRate) =>
        (SnapshotEvent, Snapshot(clicks, installs, attributed, conversions, conversionRate));

    /// <summary>A heartbeat event: the type <see cref="HeartbeatEvent"/> with empty data, as the server sends it.</summary>
    /// <returns>The event.</returns>
    public static (string Event, string Data) HeartbeatItem() => (HeartbeatEvent, string.Empty);

    /// <summary>One bucket of a time series: <c>{"bucket":…,"clicks":…,"installs":…,"conversions":…}</c>.</summary>
    /// <param name="bucket">The start of the bucket.</param>
    /// <param name="clicks">The clicks.</param>
    /// <param name="installs">The installs.</param>
    /// <param name="conversions">The conversions.</param>
    /// <returns>The object.</returns>
    public static JsonObject PointObject(DateTimeOffset bucket, long clicks, long installs, long conversions) =>
        new()
        {
            ["bucket"] = bucket,
            ["clicks"] = clicks,
            ["installs"] = installs,
            ["conversions"] = conversions,
        };

    /// <summary>
    /// The answer of <c>GET /api/v1/analytics/timeseries</c>:
    /// <c>{"grain":…,"points":[…],"totals":{…}}</c>, <c>totals</c> left out when <see langword="null"/>.
    /// </summary>
    /// <param name="grain">The grain the server applied, for example <c>day</c>.</param>
    /// <param name="points">The buckets, oldest first; each is copied, so a test may reuse it.</param>
    /// <param name="totals">The totals of the window (<see cref="FunnelObject"/>), or <see langword="null"/>.</param>
    /// <returns>The JSON document.</returns>
    public static string TimeSeries(string grain, IEnumerable<JsonObject> points, JsonObject? totals = null)
    {
        ArgumentNullException.ThrowIfNull(points);

        JsonObject series = new()
        {
            ["grain"] = grain,
            ["points"] = CopiesOf(points),
        };
        if (totals is not null)
        {
            series["totals"] = totals.DeepClone();
        }

        return series.ToJsonString();
    }

    /// <summary>
    /// One row of a breakdown: <c>{"key":…,"clicks":…,"installs":…,"values":[{"currency":…,"value":…}]}</c>,
    /// <c>currency</c> left out when <see langword="null"/>.
    /// </summary>
    /// <param name="key">The value of the dimension, for example a country code or a link id.</param>
    /// <param name="clicks">The clicks.</param>
    /// <param name="installs">The installs.</param>
    /// <param name="values">The conversion values for each currency, written with their scale, in the order of the server.</param>
    /// <returns>The object.</returns>
    public static JsonObject RowObject(string key, long clicks, long installs, params (string? Currency, decimal Value)[] values) =>
        new()
        {
            ["key"] = key,
            ["clicks"] = clicks,
            ["installs"] = installs,
            ["values"] = CopiesOf(values.Select(amount => amount.Currency is null
                ? new JsonObject { ["value"] = amount.Value }
                : new JsonObject { ["currency"] = amount.Currency, ["value"] = amount.Value })),
        };

    /// <summary>The answer of <c>GET /api/v1/analytics/breakdown</c>: <c>{"dimension":…,"rows":[…]}</c>.</summary>
    /// <param name="dimension">The dimension the server grouped by, for example <c>country</c>.</param>
    /// <param name="rows">The rows (<see cref="RowObject"/>), most significant first; each is copied.</param>
    /// <returns>The JSON document.</returns>
    public static string Breakdown(string dimension, params JsonObject[] rows) =>
        new JsonObject
        {
            ["dimension"] = dimension,
            ["rows"] = CopiesOf(rows),
        }.ToJsonString();

    /// <summary>
    /// One matching method of the attribution quality:
    /// <c>{"match_type":…,"count":…,"average_confidence":…}</c>.
    /// </summary>
    /// <param name="matchType">The method, for example <c>deterministic_token</c>.</param>
    /// <param name="count">The installs matched this way.</param>
    /// <param name="averageConfidence">The mean confidence, written with its scale.</param>
    /// <returns>The object.</returns>
    public static JsonObject MatchTypeObject(string matchType, long count, decimal averageConfidence) =>
        new()
        {
            ["match_type"] = matchType,
            ["count"] = count,
            ["average_confidence"] = averageConfidence,
        };

    /// <summary>
    /// The answer of <c>GET /api/v1/analytics/attribution-quality</c>:
    /// <c>{"deterministic":…,"probabilistic":…,"unmatched":…,"average_probabilistic_confidence":…,"by_match_type":[…]}</c>.
    /// </summary>
    /// <param name="deterministic">The installs matched with certainty.</param>
    /// <param name="probabilistic">The installs matched by estimate.</param>
    /// <param name="unmatched">The installs not matched.</param>
    /// <param name="averageProbabilisticConfidence">The mean confidence of the estimates, written with its scale.</param>
    /// <param name="byMatchType">The methods (<see cref="MatchTypeObject"/>); each is copied.</param>
    /// <returns>The JSON document.</returns>
    public static string Quality(
        long deterministic,
        long probabilistic,
        long unmatched,
        decimal averageProbabilisticConfidence,
        params JsonObject[] byMatchType) =>
        new JsonObject
        {
            ["deterministic"] = deterministic,
            ["probabilistic"] = probabilistic,
            ["unmatched"] = unmatched,
            ["average_probabilistic_confidence"] = averageProbabilisticConfidence,
            ["by_match_type"] = CopiesOf(byMatchType),
        }.ToJsonString();

    /// <summary>A JSON array of copies of the objects, so one object may appear in several documents.</summary>
    /// <param name="items">The objects.</param>
    /// <returns>The array.</returns>
    private static JsonArray CopiesOf(IEnumerable<JsonObject> items) =>
        new(items.Select(item => item.DeepClone()).ToArray());
}
