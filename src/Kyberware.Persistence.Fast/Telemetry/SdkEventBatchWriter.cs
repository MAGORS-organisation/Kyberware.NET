using Kyberware.Persistence.Fast.Data;

namespace Kyberware.Persistence.Fast.Telemetry;

/// <summary>
/// Writes batches of SDK reported events (<c>POST /v1/events</c>). An event with an identifier that is stored already is
/// not stored again.
/// </summary>
/// <remarks>
/// <para>
/// These events matter more than their volume suggests. When an application is already installed, the
/// operating system opens it without ever contacting the edge, so a re-engagement click leaves no trace
/// in the click stream at all; the SDK reporting <c>link_open</c> is the only record of it. Without this
/// path the reporting is systematically wrong in the same direction — the most successful campaigns are
/// the most under-counted.
/// </para>
/// <para>
/// The endpoint answers only after this completes. After an error, or without an answer, the SDK sends the batch again.
/// </para>
/// <para>
/// The column list below is the contract the control plane's migration (<c>KyberwarePostgresScripts</c>) has to match:
/// <c>sdk_events (id uuid, occurred_at timestamptz, tenant_id uuid, app_id uuid, install_id text,
/// event_type text, event_name text, url text, event_value numeric, currency char(3), link_id bigint,
/// click_id text, properties jsonb)</c>, range partitioned by <c>occurred_at</c> like the click stream.
/// <c>event_type</c>, <c>event_name</c> and <c>event_value</c> avoid <c>type</c>, <c>name</c> and
/// <c>value</c>, which read ambiguously in aggregate queries.
/// </para>
/// </remarks>
public sealed class SdkEventBatchWriter : ISdkEventWriter
{
    /// <summary>
    /// The insert statement. Column order is the contract described in the type remarks. An SDK that did not get the answer
    /// sends the same events again, and each of them counts only one time. The order prevents a deadlock of two such requests.
    /// </summary>
    private const string InsertCommand =
        "INSERT INTO sdk_events (id, occurred_at, tenant_id, app_id, install_id, event_type, event_name, " +
        "url, event_value, currency, link_id, click_id, properties) " +
        "SELECT * FROM unnest($1, $2, $3, $4, $5, $6, $7, $8, $9, $10::char(3)[], $11, $12, $13) " +
        "ORDER BY 2, 1 " +
        "ON CONFLICT (occurred_at, id) DO NOTHING";

    private const string EmptyJsonObject = "{}";

    private readonly NpgsqlDataSource _dataSource;

    /// <summary>
    /// Creates the writer.
    /// </summary>
    /// <param name="dataSource">The primary Postgres pool; its command timeout bounds one batch.</param>
    /// <exception cref="ArgumentNullException"><paramref name="dataSource"/> is <see langword="null"/>.</exception>
    public SdkEventBatchWriter(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);

        _dataSource = dataSource;
    }

    /// <inheritdoc />
    public async Task WriteBatchAsync(IReadOnlyList<SdkEvent> batch, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);

        if (batch.Count == 0)
        {
            return;
        }

        await using NpgsqlCommand command = _dataSource.CreateCommand(InsertCommand);
        Add(NpgsqlDbType.Uuid, static item => item.Id);
        Add(NpgsqlDbType.TimestampTz, static item => item.OccurredAt.UtcDateTime);
        Add(NpgsqlDbType.Uuid, static item => item.TenantId);
        Add(NpgsqlDbType.Uuid, static item => item.AppId);
        Add(NpgsqlDbType.Text, static item => item.InstallId);
        Add(NpgsqlDbType.Text, static item => TypeName(item.Type));
        Add(NpgsqlDbType.Text, static item => NullIfEmpty(item.Name));
        Add(NpgsqlDbType.Text, static item => NullIfEmpty(item.Url));
        Add(NpgsqlDbType.Numeric, static item => item.Value);
        Add(NpgsqlDbType.Text, static item => PostgresValues.FixedWidth(item.Currency, 3));
        Add(NpgsqlDbType.Bigint, static item => item.LinkId);
        Add(NpgsqlDbType.Text, static item => NullIfEmpty(item.ClickId));
        Add(NpgsqlDbType.Jsonb, BuildProperties);

        _ = await command.ExecuteNonQueryAsync(ct);

        void Add<T>(NpgsqlDbType type, Func<SdkEvent, T> value) =>
            command.Parameters.Add(new() { Value = batch.Select(value).ToArray(), NpgsqlDbType = NpgsqlDbType.Array | type });
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

    /// <summary>
    /// Maps the event kind to the text stored in <c>event_type</c>.
    /// </summary>
    /// <remarks>
    /// Written out rather than derived from the enum, both because a source generated mapping is the
    /// only reflection-free option and because the stored spelling is a wire contract with every report
    /// and dashboard: renaming a member of <see cref="SdkEventType"/> must not silently change data.
    /// </remarks>
    private static string TypeName(SdkEventType type) => type switch
    {
        SdkEventType.LinkOpen => "link_open",
        SdkEventType.FirstOpen => "first_open",
        SdkEventType.Session => "session",
        SdkEventType.Conversion => "conversion",
        SdkEventType.Custom => "custom",
        _ => "custom",
    };

    /// <summary>Renders <c>properties</c>; the column is <c>jsonb NOT NULL</c>, so absence is an empty object.</summary>
    private static string BuildProperties(SdkEvent item)
    {
        if (item.Properties is null or { Count: 0 })
        {
            return EmptyJsonObject;
        }

        var map = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (KeyValuePair<string, string> pair in item.Properties)
        {
            map[pair.Key] = pair.Value;
        }

        return JsonSerializer.Serialize(map, KyberwareDomainJsonContext.Default.DictionaryStringString);
    }
}
