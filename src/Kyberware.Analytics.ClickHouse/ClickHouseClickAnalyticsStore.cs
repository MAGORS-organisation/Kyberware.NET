using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

using ClickHouse.Client.ADO;

using Microsoft.Extensions.Logging;

namespace Kyberware.Analytics.ClickHouse;

/// <summary>
/// <see cref="IClickAnalyticsStore"/> over ClickHouse — the experimental opt-in analytics provider,
/// intended for installations past roughly fifty million events a
/// month.
/// </summary>
/// <remarks>
/// <para>
/// <c>AddKyberwareAnalytics</c> is wired on <c>Kyberware.Control</c> while <c>Kyberware.Edge</c>
/// writes the click stream to PostgreSQL, making this provider an <b>experimental query-only store
/// over external PostgreSQL-to-ClickHouse CDC</b>.
/// Keep <c>Kyberware:Analytics:Provider</c> set to <c>postgres</c> unless you operate that
/// CDC pipeline.
/// </para>
/// <para>
/// The contract is satisfied identically to the PostgreSQL implementation, which is the whole
/// point of the port: moving provider is an operator decision, not a rewrite. Every query is
/// tenant scoped, every query carries the reported time range so the monthly partitions prune,
/// and crawler traffic is excluded unless <see cref="AnalyticsQuery.IncludeBots"/> is set.
/// </para>
/// <para>
/// Unlike the PostgreSQL provider this one keeps no rollup tables. ClickHouse aggregates raw
/// events fast enough that a second copy would only add a staleness window and a maintenance job.
/// The schema front-loads the one piece of derivation that must not drift between providers:
/// <c>platform</c> is a materialised column computed at insert time by the same rule the
/// PostgreSQL function <c>kyberware_platform_of</c> applies.
/// </para>
/// <para>
/// Kyberware never writes to these tables. A replication from PostgreSQL that the operator runs fills
/// them; the mirror tables in the embedded DDL use <c>ReplacingMergeTree</c> with a version column
/// precisely so a replication stream may re-deliver a row without duplicating it.
/// </para>
/// </remarks>
public sealed partial class ClickHouseClickAnalyticsStore : IClickAnalyticsStore
{
    private readonly IClickHouseConnectionFactory _connections;
    private readonly ILogger<ClickHouseClickAnalyticsStore> _logger;

    /// <summary>Creates the store.</summary>
    /// <param name="connections">Factory for ClickHouse connections.</param>
    /// <param name="logger">Logger for query diagnostics.</param>
    public ClickHouseClickAnalyticsStore(
        IClickHouseConnectionFactory connections,
        ILogger<ClickHouseClickAnalyticsStore> logger)
    {
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(logger);

        _connections = connections;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TimeSeriesPoint>> GetTimeSeriesAsync(
        AnalyticsQuery query,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);

        ClickHouseParameterSet parameters = new();
        string bucket = BucketExpression(query.Grain);
        string step = FillStep(query.Grain);
        string clickWhere = BuildClickFilter(query, "e", parameters);
        string installWhere = BuildInstallFilter(query, "i", parameters);
        string conversions = BuildConversions(query, parameters);
        string fillFrom = Bucketed(bucket, "fromUnixTimestamp64Milli({fromMs:Int64}, 'UTC')");

        string sql = $$"""
            SELECT bucket,
                   sum(clicks) AS clicks,
                   sum(installs) AS installs,
                   sum(conversions) AS conversions
            FROM
            (
                SELECT {{Bucketed(bucket, "e.occurred_at")}} AS bucket,
                       toInt64(count()) AS clicks,
                       toInt64(0) AS installs,
                       toInt64(0) AS conversions
                FROM click_events AS e
                WHERE {{clickWhere}}
                GROUP BY bucket
                UNION ALL
                SELECT {{Bucketed(bucket, "i.first_open_at")}} AS bucket,
                       toInt64(0) AS clicks,
                       toInt64(count()) AS installs,
                       toInt64(0) AS conversions
                FROM installs AS i FINAL
                WHERE {{installWhere}}
                GROUP BY bucket
                UNION ALL
                SELECT {{Bucketed(bucket, "s.occurred_at")}} AS bucket,
                       toInt64(0) AS clicks,
                       toInt64(0) AS installs,
                       toInt64(count()) AS conversions
                FROM {{conversions}}
                GROUP BY bucket
            )
            GROUP BY bucket
            ORDER BY bucket ASC
            WITH FILL FROM {{fillFrom}}
                      TO fromUnixTimestamp64Milli({toMs:Int64}, 'UTC')
                      STEP {{step}}
            """;

        IReadOnlyList<TimeSeriesPoint> points = await QueryAsync(
            sql,
            parameters,
            static reader => new TimeSeriesPoint(
                ReadUtc(reader, 0),
                reader.GetInt64(1),
                reader.GetInt64(2),
                reader.GetInt64(3)),
            ct);

        LogTimeSeriesCompleted(points.Count, query.Grain);

        return points;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<BreakdownRow>> GetBreakdownAsync(
        AnalyticsQuery query,
        string dimension,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentException.ThrowIfNullOrWhiteSpace(dimension);

        if (!TryResolveDimension(dimension, out string keyExpression, out bool needsLinkJoin))
        {
            throw new ArgumentOutOfRangeException(
                nameof(dimension),
                dimension,
                "Unsupported analytics breakdown dimension.");
        }

        ClickHouseParameterSet parameters = new();
        parameters.Add("rowLimit", "UInt32", (uint)Math.Clamp(query.Limit, 1, AnalyticsLimits.MaxExportRows));
        parameters.Add("currencies", "Array(String)", CurrencyCodes.Known.ToArray());
        parameters.Add("amountsPerKey", "UInt32", (uint)AnalyticsLimits.MaxAmountsPerKey);
        parameters.Add("amountsPerReport", "UInt32", (uint)AnalyticsLimits.MaxBreakdownAmounts);

        string clickWhere = BuildClickFilter(query, "e", parameters);
        string attributedWhere = BuildClickFilter(query, "ce", parameters);
        string clickJoin = needsLinkJoin ? LinkJoin("e") : string.Empty;
        string attributedJoin = needsLinkJoin ? LinkJoin("ce") : string.Empty;

        // Installs and conversions are counted through the click that produced them, so that every
        // dimension groups by exactly the same expression and the fact sources line up. An
        // install whose click falls outside the reported range is therefore not counted here; the
        // funnel, which counts installs by their own timestamp, is the report that answers that.
        //
        // The amounts go the same way as in the PostgreSQL provider, and they have the same limits: an SDK event names no click, so it
        // belongs to the click of the attribution of its installation. No alias has the name of a
        // column in these tables, because ClickHouse can read the alias in place of the column. A LEFT
        // JOIN fills a missing row with the default of each type: an empty text, and NULL for a Nullable.
        string sql = $$"""
            WITH
            attributed AS
            (
                SELECT {{Keyed(keyExpression, "ce")}} AS key,
                       a.install_id AS attributed_install,
                       ce.occurred_at AS clicked_at
                FROM attributions AS a FINAL
                INNER JOIN click_events AS ce ON ce.click_id = a.click_id
                {{attributedJoin}}
                WHERE {{attributedWhere}}
                  AND a.tenant_id = toUUID({tenantId:String})
                  AND a.match_type != 'none'
                  AND a.click_id != ''
            ),
            ranked AS
            (
                SELECT key,
                       sum(clicks) AS clicks,
                       sum(installs) AS installs
                FROM
                (
                    SELECT {{Keyed(keyExpression, "e")}} AS key,
                           toInt64(count()) AS clicks,
                           toInt64(0) AS installs
                    FROM click_events AS e
                    {{clickJoin}}
                    WHERE {{clickWhere}}
                    GROUP BY key
                    UNION ALL
                    SELECT key,
                           toInt64(0) AS clicks,
                           toInt64(count()) AS installs
                    FROM attributed
                    GROUP BY key
                )
                GROUP BY key
                ORDER BY clicks DESC, key ASC
                LIMIT {rowLimit:UInt32}
            ),
            amounts AS
            (
                SELECT t.key AS amount_key,
                       s.currency AS amount_currency,
                       toNullable(sum(s.value)) AS amount
                FROM attributed AS t
                INNER JOIN installs AS ins FINAL ON ins.id = t.attributed_install
                INNER JOIN sdk_events AS s ON s.app_id = ins.app_id AND s.install_id = ins.install_id
                WHERE ins.tenant_id = toUUID({tenantId:String})
                  AND s.tenant_id = toUUID({tenantId:String})
                  AND s.type = 'conversion'
                  AND isNotNull(s.value)
                  AND s.occurred_at >= fromUnixTimestamp64Milli({fromMs:Int64}, 'UTC')
                  AND s.occurred_at >= t.clicked_at
                GROUP BY amount_key, amount_currency
            ),
            numbered AS
            (
                SELECT amount_key, amount_currency, amount, place, amount_count
                FROM
                (
                    SELECT amount_key,
                           amount_currency,
                           amount,
                           toInt64(row_number() OVER (
                               PARTITION BY amount_key
                               ORDER BY has({currencies:Array(String)}, toString(amount_currency)) DESC, abs(amount) DESC, amount_currency ASC)) AS place,
                           toInt64(count() OVER (PARTITION BY amount_key)) AS amount_count
                    FROM amounts
                )
                WHERE place <= {amountsPerKey:UInt32}
            )
            SELECT key, clicks, installs, amount_currency, amount, amount_count
            FROM
            (
                SELECT r.key AS key,
                       r.clicks AS clicks,
                       r.installs AS installs,
                       v.amount_currency AS amount_currency,
                       v.amount AS amount,
                       v.amount_count AS amount_count
                FROM ranked AS r
                LEFT JOIN numbered AS v ON v.amount_key = r.key
                ORDER BY greatest(v.place, 1) ASC, r.clicks DESC, r.key ASC
                LIMIT {amountsPerReport:UInt32}
            )
            ORDER BY clicks DESC, key ASC
            """;

        return await BreakdownRow.ReadAsync(
            ReadAsync(
                sql,
                parameters,
                static reader => new BreakdownAmount(
                    reader.GetString(0),
                    reader.GetInt64(1),
                    reader.GetInt64(2),
                    reader.GetValue(3) is string { Length: > 0 } currency ? currency : null,
                    reader.IsDBNull(4) ? null : reader.GetDecimal(4),
                    reader.GetInt64(5)),
                ct),
            ct);
    }

    /// <inheritdoc />
    public async Task<FunnelSummary> GetFunnelAsync(AnalyticsQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);

        ClickHouseParameterSet parameters = new();
        string clickWhere = BuildClickFilter(query, "e", parameters);
        string installWhere = BuildInstallFilter(query, "i", parameters);
        string conversions = BuildConversions(query, parameters);

        string sql = $$"""
            SELECT
                (SELECT toInt64(count()) FROM click_events AS e WHERE {{clickWhere}}) AS clicks,
                (SELECT toInt64(count()) FROM installs AS i WHERE {{installWhere}}) AS installs,
                (
                    SELECT toInt64(count())
                    FROM attributions AS a FINAL
                    WHERE a.tenant_id = toUUID({tenantId:String})
                      AND a.match_type != 'none'
                      AND a.install_id IN (SELECT i.id FROM installs AS i FINAL WHERE {{installWhere}})
                ) AS attributed,
                (SELECT toInt64(count()) FROM {{conversions}}) AS conversions
            """;

        IReadOnlyList<FunnelSummary> rows = await QueryAsync(
            sql,
            parameters,
            static reader =>
            {
                long clicks = reader.GetInt64(0);
                long installs = reader.GetInt64(1);
                long attributed = Math.Min(reader.GetInt64(2), installs);
                long conversions = reader.GetInt64(3);

                return new FunnelSummary(
                    clicks,
                    installs,
                    attributed,
                    conversions,
                    ConversionRate(clicks, conversions));
            },
            ct);

        return rows.Count > 0 ? rows[0] : new FunnelSummary(0, 0, 0, 0, 0m);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MatchTypeSummary>> GetMatchTypesAsync(
        AnalyticsQuery query,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);

        ClickHouseParameterSet parameters = new();
        string installWhere = BuildInstallFilter(query, "i", parameters);

        // Installs that carry no attribution row at all are reported as "none" rather than
        // dropped: the unmatched share is the honest half of the attribution-quality dashboard panel.
        string sql = $$"""
            SELECT match_type,
                   toInt64(count()) AS matches,
                   avg(confidence) AS average_confidence
            FROM
            (
                SELECT a.match_type AS match_type, toFloat64(a.confidence) AS confidence
                FROM attributions AS a FINAL
                WHERE a.tenant_id = toUUID({tenantId:String})
                  AND a.install_id IN (SELECT i.id FROM installs AS i WHERE {{installWhere}})
                UNION ALL
                SELECT 'none' AS match_type, toFloat64(0) AS confidence
                FROM installs AS i FINAL
                WHERE {{installWhere}}
                  AND i.id NOT IN
                  (
                      SELECT a.install_id
                      FROM attributions AS a FINAL
                      WHERE a.tenant_id = toUUID({tenantId:String})
                  )
            )
            GROUP BY match_type
            ORDER BY matches DESC, match_type ASC
            """;

        return await QueryAsync(
            sql,
            parameters,
            static reader => new MatchTypeSummary(
                reader.GetString(0),
                reader.GetInt64(1),
                reader.IsDBNull(2)
                    ? 0m
                    : Math.Round((decimal)reader.GetDouble(2), 2, MidpointRounding.AwayFromZero)),
            ct);
    }

    private static string LinkJoin(string alias) =>
        $"LEFT JOIN links AS l FINAL ON l.id = {alias}.link_id AND l.tenant_id = {alias}.tenant_id";

    private static decimal ConversionRate(long clicks, long conversions) => clicks <= 0
        ? 0m
        : Math.Round((decimal)conversions / clicks, 4, MidpointRounding.AwayFromZero);

    private static DateTimeOffset ReadUtc(DbDataReader reader, int ordinal)
    {
        DateTime value = reader.GetDateTime(ordinal);
        return new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }

    /// <summary>
    /// Wraps a timestamp column in the bucket function chosen for the requested grain.
    /// </summary>
    private static string Bucketed(string bucketFunction, string column) =>
        string.Format(CultureInfo.InvariantCulture, bucketFunction, column);

    /// <summary>Binds a dimension key expression to a table alias.</summary>
    private static string Keyed(string keyExpression, string alias) =>
        string.Format(CultureInfo.InvariantCulture, keyExpression, alias);

    /// <summary>
    /// Bucket function per grain, as a composite format string with a single placeholder for the
    /// timestamp column. Every branch yields <c>DateTime64(3, 'UTC')</c>, so the union of the three
    /// fact sources and the <c>WITH FILL</c> bounds all share one type.
    /// </summary>
    private static string BucketExpression(TimeGrain grain) => grain switch
    {
        TimeGrain.Hour => "toDateTime64(toStartOfHour({0}), 3, 'UTC')",
        TimeGrain.Week => "toDateTime64(toStartOfWeek({0}, 1), 3, 'UTC')",
        TimeGrain.Month => "toDateTime64(toStartOfMonth({0}), 3, 'UTC')",
        _ => "toDateTime64(toStartOfDay({0}), 3, 'UTC')",
    };

    private static string FillStep(TimeGrain grain) => grain switch
    {
        TimeGrain.Hour => "INTERVAL 1 HOUR",
        TimeGrain.Week => "INTERVAL 1 WEEK",
        TimeGrain.Month => "INTERVAL 1 MONTH",
        _ => "INTERVAL 1 DAY",
    };

    /// <summary>
    /// Maps a public dimension name to a key expression, as a composite format string whose single
    /// placeholder is the click-event table alias. The allowlist is the whole defence: a dimension
    /// name supplied by a caller never reaches the statement text.
    /// </summary>
    private static bool TryResolveDimension(
        string dimension,
        out string keyExpression,
        out bool needsLinkJoin)
    {
        needsLinkJoin = false;

        switch (dimension.Trim().ToLowerInvariant())
        {
            case "country":
                keyExpression = "if({0}.country = '', 'unknown', {0}.country)";
                return true;
            case "region":
                keyExpression = "if({0}.region = '', 'unknown', {0}.region)";
                return true;
            case "platform":
                keyExpression = "if({0}.platform = '', 'unknown', {0}.platform)";
                return true;
            case "os_family":
                keyExpression = "if({0}.os_family = '', 'unknown', {0}.os_family)";
                return true;
            case "device_class":
                keyExpression = "if({0}.device_class = '', 'unknown', {0}.device_class)";
                return true;
            case "channel":
                keyExpression = "if({0}.channel = '', 'unknown', {0}.channel)";
                return true;
            case "language":
                keyExpression = "if({0}.language = '', 'unknown', {0}.language)";
                return true;
            case "referrer_host":
                keyExpression = "if({0}.referrer_host = '', 'unknown', {0}.referrer_host)";
                return true;
            case "decision":
                keyExpression = "if({0}.decision = '', 'unknown', {0}.decision)";
                return true;
            case "link":
                keyExpression = "toString({0}.link_id)";
                return true;
            case "ab_bucket":
                keyExpression = "if({0}.ab_bucket < 0, 'unknown', toString({0}.ab_bucket))";
                return true;
            case "campaign":
                keyExpression =
                    "if(l.campaign_id = toUUID('00000000-0000-0000-0000-000000000000'), " +
                    "'unknown', toString(l.campaign_id))";
                needsLinkJoin = true;
                return true;
            default:
                keyExpression = string.Empty;
                return false;
        }
    }

    private static string BuildClickFilter(
        AnalyticsQuery query,
        string alias,
        ClickHouseParameterSet parameters)
    {
        AddCommonParameters(query, parameters);

        List<string> clauses =
        [
            $"{alias}.tenant_id = toUUID({{tenantId:String}})",
            $"{alias}.occurred_at >= fromUnixTimestamp64Milli({{fromMs:Int64}}, 'UTC')",
            $"{alias}.occurred_at < fromUnixTimestamp64Milli({{toMs:Int64}}, 'UTC')",
        ];

        if (!query.IncludeBots)
        {
            clauses.Add($"{alias}.is_bot = 0");
        }

        if (query.LinkId is { } linkId)
        {
            parameters.Add("linkId", "Int64", linkId);
            clauses.Add($"{alias}.link_id = {{linkId:Int64}}");
        }

        if (!string.IsNullOrWhiteSpace(query.Country))
        {
            parameters.Add("country", "String", query.Country.Trim().ToUpperInvariant());
            clauses.Add($"{alias}.country = {{country:String}}");
        }

        if (!string.IsNullOrWhiteSpace(query.Platform))
        {
            parameters.Add("platform", "String", query.Platform.Trim().ToLowerInvariant());
            clauses.Add($"{alias}.platform = {{platform:String}}");
        }

        if (query.CampaignId is { } campaignId)
        {
            parameters.Add("campaignId", "String", campaignId.ToString());
            clauses.Add(
                $"{alias}.link_id IN (SELECT id FROM links FINAL " +
                "WHERE tenant_id = toUUID({tenantId:String}) " +
                "AND campaign_id = toUUID({campaignId:String}))");
        }

        return string.Join("\n  AND ", clauses);
    }

    private static string BuildInstallFilter(
        AnalyticsQuery query,
        string alias,
        ClickHouseParameterSet parameters)
    {
        AddCommonParameters(query, parameters);

        List<string> clauses =
        [
            $"{alias}.tenant_id = toUUID({{tenantId:String}})",
            $"{alias}.first_open_at >= fromUnixTimestamp64Milli({{fromMs:Int64}}, 'UTC')",
            $"{alias}.first_open_at < fromUnixTimestamp64Milli({{toMs:Int64}}, 'UTC')",
        ];

        if (!string.IsNullOrWhiteSpace(query.Platform))
        {
            parameters.Add("platform", "String", query.Platform.Trim().ToLowerInvariant());
            clauses.Add($"lower({alias}.platform) = {{platform:String}}");
        }

        if (query.LinkId is { } linkId)
        {
            parameters.Add("linkId", "Int64", linkId);
            clauses.Add(
                $"{alias}.id IN (SELECT install_id FROM attributions FINAL " +
                "WHERE tenant_id = toUUID({tenantId:String}) AND link_id = {linkId:Int64})");
        }

        if (query.CampaignId is { } campaignId)
        {
            parameters.Add("campaignId", "String", campaignId.ToString());
            clauses.Add(
                $"{alias}.id IN (SELECT install_id FROM attributions FINAL " +
                "WHERE tenant_id = toUUID({tenantId:String}) AND link_id IN " +
                "(SELECT id FROM links FINAL WHERE tenant_id = toUUID({tenantId:String}) " +
                "AND campaign_id = toUUID({campaignId:String})))");
        }

        return string.Join("\n  AND ", clauses);
    }

    /// <summary>The conversions of a query as events: what stands after <c>FROM</c>, with the filters.</summary>
    /// <remarks>
    /// The rules are the ones of the PostgreSQL provider. An SDK event names no link, no click and no platform, so all of
    /// them come from the installation and its attribution. A conversion before the click does not count. Without a stored
    /// click, for example after a direct open, the time of the attribution replaces its time. ClickHouse has no subquery that
    /// reads a column of the outer query, so the installations are a joined table. It has one row for each installation, also
    /// when a click is stored two times. A direct open has an empty click identifier here, and so has each click in the
    /// consent mode <c>off</c>, so the join must leave out these clicks: it would have a row for each pair of them.
    /// </remarks>
    private static string BuildConversions(AnalyticsQuery query, ClickHouseParameterSet parameters)
    {
        AddCommonParameters(query, parameters);

        List<string> clauses =
        [
            "s.tenant_id = toUUID({tenantId:String})",
            "s.occurred_at >= fromUnixTimestamp64Milli({fromMs:Int64}, 'UTC')",
            "s.occurred_at < fromUnixTimestamp64Milli({toMs:Int64}, 'UTC')",
            "s.type = 'conversion'",
        ];
        List<string> installation = ["ins.tenant_id = toUUID({tenantId:String})"];

        if (!string.IsNullOrWhiteSpace(query.Platform))
        {
            parameters.Add("platform", "String", query.Platform.Trim().ToLowerInvariant());
            installation.Add("lower(ins.platform) = {platform:String}");
        }

        if (query.LinkId is null && query.CampaignId is null)
        {
            if (installation.Count > 1)
            {
                clauses.Add(
                    "(s.app_id, s.install_id) IN (SELECT ins.app_id, ins.install_id FROM installs AS ins FINAL " +
                    $"WHERE {string.Join(" AND ", installation)})");
            }

            return "sdk_events AS s\nWHERE " + string.Join("\n  AND ", clauses);
        }

        installation.Add("a.tenant_id = toUUID({tenantId:String})");
        clauses.Add("s.occurred_at >= t.attributed_at");

        if (query.LinkId is { } linkId)
        {
            parameters.Add("linkId", "Int64", linkId);
            installation.Add("a.link_id = {linkId:Int64}");
        }

        if (query.CampaignId is { } campaignId)
        {
            parameters.Add("campaignId", "String", campaignId.ToString());
            installation.Add(
                "a.link_id IN (SELECT id FROM links FINAL WHERE tenant_id = toUUID({tenantId:String}) " +
                "AND campaign_id = toUUID({campaignId:String}))");
        }

        return $"""
            sdk_events AS s
            INNER JOIN
            (
                SELECT ins.app_id AS attributed_app,
                       ins.install_id AS attributed_install,
                       min(if(ce.click_id = '', a.matched_at, ce.occurred_at)) AS attributed_at
                FROM attributions AS a FINAL
                INNER JOIN installs AS ins FINAL ON ins.id = a.install_id
                LEFT JOIN click_events AS ce ON ce.click_id = a.click_id AND ce.tenant_id = a.tenant_id AND ce.click_id != ''
                WHERE {string.Join("\n  AND ", installation)}
                GROUP BY attributed_app, attributed_install
            ) AS t ON t.attributed_app = s.app_id AND t.attributed_install = s.install_id
            WHERE {string.Join("\n  AND ", clauses)}
            """;
    }

    private static void AddCommonParameters(AnalyticsQuery query, ClickHouseParameterSet parameters)
    {
        parameters.Add("tenantId", "String", query.TenantId.ToString());
        parameters.Add("fromMs", "Int64", query.From.ToUnixTimeMilliseconds());
        parameters.Add("toMs", "Int64", query.To.ToUnixTimeMilliseconds());
    }

    private async Task<IReadOnlyList<T>> QueryAsync<T>(
        string sql,
        ClickHouseParameterSet parameters,
        Func<DbDataReader, T> map,
        CancellationToken ct)
    {
        List<T> rows = [];

        await foreach (T row in ReadAsync(sql, parameters, map, ct))
        {
            rows.Add(row);
        }

        return rows;
    }

    private async IAsyncEnumerable<T> ReadAsync<T>(
        string sql,
        ClickHouseParameterSet parameters,
        Func<DbDataReader, T> map,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await using ClickHouseConnection connection = await _connections.OpenAsync(ct);
        using ClickHouseCommand command = connection.CreateCommand();

        command.CommandTimeout = _connections.CommandTimeoutSeconds;
        SetCommandText(command, sql);
        parameters.ApplyTo(command);

        await using DbDataReader reader = await command.ExecuteReaderAsync(ct);

        while (await reader.ReadAsync(ct))
        {
            yield return map(reader);
        }
    }

    [LoggerMessage(
        EventId = 6001,
        Level = LogLevel.Debug,
        Message = "ClickHouse time series returned {BucketCount} buckets at grain {Grain}.")]
    private partial void LogTimeSeriesCompleted(int bucketCount, TimeGrain grain);

    [SuppressMessage(
        "Security",
        "CA2100:Review SQL queries for security vulnerabilities",
        Justification =
            "The statement is assembled from string literals in this file plus fragments taken " +
            "from closed allowlists: the bucket function per TimeGrain, the dimension key " +
            "expression resolved by TryResolveDimension, and fixed table aliases. Every value a " +
            "caller supplies travels as a named ClickHouse server-side parameter through " +
            "ClickHouseParameterSet and is never concatenated into the text.")]
    private static void SetCommandText(ClickHouseCommand command, string sql) =>
        command.CommandText = sql;
}
