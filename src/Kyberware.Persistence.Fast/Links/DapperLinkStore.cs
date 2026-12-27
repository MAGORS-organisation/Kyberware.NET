using System.Data;
using System.Data.Common;

using Kyberware.Domain.Routing;
using Kyberware.Persistence.Fast.Configuration;
using Kyberware.Persistence.Fast.Data;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kyberware.Persistence.Fast.Links;

/// <summary>
/// The single database round trip on the resolve hot path: host and slug to
/// <see cref="LinkSnapshot"/>.
/// </summary>
/// <remarks>
/// <para>
/// This is the reason <c>Kyberware.Persistence.Fast</c> exists. EF Core spends hundreds of microseconds per
/// operation on entity materialisation and change tracking, which is most of the resolve budget
/// spent before any work is done, and its ahead-of-time support is explicitly experimental,
/// which would rule out an AOT edge resolver altogether. One statement and a hand
/// written reader loop cost neither.
/// </para>
/// <para>
/// Nothing is materialised by reflection: columns are read by ordinal, and the three JSON columns go
/// through <see cref="KyberwareDomainJsonContext"/>, the source generated metadata
/// required on this path.
/// </para>
/// <para>
/// Caching is not this type's job. The store is the miss path behind <c>HybridCache</c>, which supplies
/// the stampede protection: on a cache miss exactly one caller reaches this query and the rest wait for
/// its result.
/// </para>
/// </remarks>
public sealed partial class DapperLinkStore : ILinkStore
{
    // Why the projection is wider than a minimal covering index, and why the index follows it:
    //
    // A minimal ix_links_resolve is (domain_id, slug) INCLUDE (target_url, deeplink_path,
    // routing_rules, og_meta, is_active, starts_at, expires_at, quarantined_at, tenant_id). The
    // statement below also reads id, utm, title, campaign_id and expired_url, and none of the five is
    // optional: id is the click event's link, LinkSnapshot.Utm is required, title feeds the
    // interstitial and Open Graph, campaign_id feeds attribution, and expired_url is what separates
    // the 302-to-a-farewell-page of an expired link from a bare 404. A covering index that leaves one of them
    // out is not covering — the planner falls back to uq_links_domain_slug plus a heap fetch — so the
    // migration's INCLUDE list carries all five, and CoveringIndexTests checks the plan of this exact
    // statement. A column added here has to be added there.
    //
    // The joins are the honest part of the cost. Both consent modes are required to build the snapshot
    // and neither lives on `links`: the tenant's mode is on `tenants` and the domain override on
    // `domains`, and the gate needs both separately, since a domain override may only narrow what the
    // tenant permits. The two lateral joins supply the per-domain application
    // fallbacks — store URL and custom scheme — that RoutingUrlBuilder falls back to when the matched
    // rule carries none. All of it is still one statement and one round trip, which is what the latency
    // budget actually cares about; the result is then cached for L1Seconds/L2Minutes, so the joins are
    // paid on a miss, never on a hit.
    //
    // The ::citext casts are load bearing. citext declares text -> citext as an assignment cast and
    // citext -> text as an implicit one, so `host = @host` with a text parameter resolves to text = text:
    // case sensitive, and unable to use the citext index. Casting the parameter instead keeps the
    // comparison citext = citext.
    //
    // l.slug::text costs nothing, and the statement then also works in a pool that does not know citext. Npgsql
    // reads the types of the database when a pool opens its first connection, and then keeps them. On a new
    // installation with the bundled PostgreSQL of the Helm chart, a request can open the pool before the migration
    // creates the type. Without the cast, that replica would answer 503 for each link until its next start.
    private const string Sql = """
        SELECT l.id,
               l.tenant_id,
               l.domain_id,
               l.slug::text                  AS slug,
               l.target_url,
               l.deeplink_path,
               l.routing_rules,
               l.og_meta,
               l.utm,
               l.title,
               l.campaign_id,
               l.is_active,
               l.starts_at,
               l.expires_at,
               l.expired_url,
               l.quarantined_at,
               t.consent_mode                AS tenant_consent_mode,
               d.consent_mode_override       AS domain_consent_mode,
               ios.custom_scheme             AS ios_custom_scheme,
               ios.store_url                 AS ios_store_url,
               android.custom_scheme         AS android_custom_scheme,
               android.store_url             AS android_store_url
        FROM links l
        JOIN domains d ON d.id = l.domain_id
        JOIN tenants t ON t.id = l.tenant_id
        LEFT JOIN LATERAL (
            SELECT a.custom_scheme, a.store_url
            FROM apps a
            JOIN app_domains ad ON ad.app_id = a.id
            WHERE ad.domain_id = l.domain_id AND lower(a.platform) = 'ios'
            ORDER BY a.created_at
            LIMIT 1
        ) ios ON true
        LEFT JOIN LATERAL (
            SELECT a.custom_scheme, a.store_url
            FROM apps a
            JOIN app_domains ad ON ad.app_id = a.id
            WHERE ad.domain_id = l.domain_id AND lower(a.platform) = 'android'
            ORDER BY a.created_at
            LIMIT 1
        ) android ON true
        WHERE d.host = @host::citext
          AND l.slug = @slug::citext
          AND d.is_active
          AND t.status = 'active'
        """;

    private readonly KyberwareReadDataSource _readDataSource;
    private readonly int _commandTimeoutSeconds;
    private readonly ILogger<DapperLinkStore> _logger;

    /// <summary>
    /// Creates the store.
    /// </summary>
    /// <param name="readDataSource">The read pool, which is a replica when one is configured.</param>
    /// <param name="options">Hot-path persistence options; supplies the command timeout.</param>
    /// <param name="logger">Optional logger; reports a stored rule set that cannot be read.</param>
    /// <exception cref="ArgumentNullException"><paramref name="readDataSource"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    public DapperLinkStore(
        KyberwareReadDataSource readDataSource,
        FastPersistenceOptions options,
        ILogger<DapperLinkStore>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(readDataSource);
        ArgumentNullException.ThrowIfNull(options);

        _readDataSource = readDataSource;
        _commandTimeoutSeconds = options.CommandTimeoutSeconds;
        _logger = logger ?? NullLogger<DapperLinkStore>.Instance;
    }

    /// <inheritdoc />
    public async ValueTask<LinkSnapshot?> FindAsync(string host, string slug, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);

        await using NpgsqlCommand command = _readDataSource.DataSource.CreateCommand(Sql);
        command.CommandTimeout = _commandTimeoutSeconds;
        command.Parameters.Add(new NpgsqlParameter<string>("host", host));
        command.Parameters.Add(new NpgsqlParameter<string>("slug", slug));

        await using NpgsqlDataReader reader = await command.ExecuteReaderAsync(CommandBehavior.SingleRow, ct);

        return await reader.ReadAsync(ct) ? Map(reader) : null;
    }

    /// <summary>
    /// Builds the snapshot from the current row. Ordinals mirror the projection above, in order.
    /// </summary>
    private LinkSnapshot Map(DbDataReader reader)
    {
        long id = reader.GetInt64(0);

        return new LinkSnapshot
        {
            Id = id,
            TenantId = reader.GetGuid(1),
            DomainId = reader.GetGuid(2),
            Slug = reader.GetString(3),
            TargetUrl = reader.GetString(4),
            DeeplinkPath = PostgresValues.String(reader, 5),
            RoutingRules = reader.IsDBNull(6) ? [] : DecodeRoutingRules(reader.GetString(6), id, _logger),
            Og = ReadOgMeta(reader, 7),
            Utm = ReadUtm(reader, 8),
            Title = PostgresValues.String(reader, 9),
            CampaignId = PostgresValues.Uuid(reader, 10),
            IsActive = reader.GetBoolean(11),
            StartsAt = PostgresValues.Timestamp(reader, 12),
            ExpiresAt = PostgresValues.Timestamp(reader, 13),
            ExpiredUrl = PostgresValues.String(reader, 14),
            QuarantinedAt = PostgresValues.Timestamp(reader, 15),
            TenantConsentMode = PostgresValues.ParseConsentMode(PostgresValues.String(reader, 16), ConsentMode.Off),
            DomainConsentMode = ReadOptionalConsentMode(reader, 17),
            IosCustomScheme = PostgresValues.String(reader, 18),
            IosStoreUrl = PostgresValues.String(reader, 19),
            AndroidCustomScheme = PostgresValues.String(reader, 20),
            AndroidStoreUrl = PostgresValues.String(reader, 21),
        };
    }

    /// <summary>
    /// Decodes the <c>routing_rules</c> JSON document.
    /// </summary>
    /// <param name="json">The stored document.</param>
    /// <param name="linkId">The link the document belongs to, for the log.</param>
    /// <param name="logger">Receives the warning when the document cannot be read.</param>
    /// <returns>The rules, in author order; empty when the document cannot be read.</returns>
    /// <remarks>
    /// <para>
    /// A malformed document yields an empty rule set rather than an exception. The routing engine turns
    /// that into <c>DecisionKind.NotFound</c>, which is the ordinary 404 for one link. Letting the
    /// exception escape would instead make the edge answer 503 for that link on every request, and
    /// never cache the answer, because a failed lookup is not a result. The snapshot carrying the empty
    /// set is cached like any other link that does not serve — an inactive one, say — so the broken row
    /// costs one query per cache window rather than one per click, and the next write of the link
    /// through the control plane invalidates it.
    /// </para>
    /// <para>
    /// Such a document can only come from outside the product: the control plane validates rules with
    /// <c>RoutingRuleValidator</c> before storing them and writes them through the same serializer
    /// context. The warning names the link so that whoever edited the row can find it.
    /// </para>
    /// </remarks>
    internal static RoutingRule[] DecodeRoutingRules(string json, long linkId, ILogger logger)
    {
        try
        {
            return JsonSerializer.Deserialize(json, KyberwareDomainJsonContext.Default.RoutingRuleArray) ?? [];
        }
        catch (JsonException exception)
        {
            LogUnreadableRoutingRules(logger, linkId, exception);
            return [];
        }
        catch (NotSupportedException exception)
        {
            // A value that cannot be converted to a declared member type; the same failure as above.
            LogUnreadableRoutingRules(logger, linkId, exception);
            return [];
        }
    }

    [LoggerMessage(
        EventId = 4001,
        Level = LogLevel.Warning,
        Message = "The routing_rules document of link {LinkId} cannot be read; the link is answered 404 until its rules are rewritten.")]
    private static partial void LogUnreadableRoutingRules(ILogger logger, long linkId, Exception exception);

    /// <summary>Decodes the <c>og_meta</c> JSON document, falling back to the format defaults.</summary>
    private static OgMeta ReadOgMeta(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return OgMeta.Empty;
        }

        OgMeta? meta = JsonSerializer.Deserialize(reader.GetString(ordinal), KyberwareDomainJsonContext.Default.OgMeta);

        return meta is null ? OgMeta.Empty : meta.MergeWith(OgMeta.Empty);
    }

    /// <summary>
    /// Decodes the <c>utm</c> JSON document, without the parameters that have no value. The control plane stored such a
    /// parameter until <c>1.0.0-a3</c>, and the SDKs for iOS and Android cannot read an answer that has it.
    /// </summary>
    private static IReadOnlyDictionary<string, string> ReadUtm(DbDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
        {
            return ReadOnlyDictionary<string, string>.Empty;
        }

        Dictionary<string, string>? utm =
            JsonSerializer.Deserialize(reader.GetString(ordinal), KyberwareDomainJsonContext.Default.DictionaryStringString);

        if (utm is null)
        {
            return ReadOnlyDictionary<string, string>.Empty;
        }

        foreach (KeyValuePair<string, string> parameter in utm)
        {
            if (parameter.Value is null)
            {
                _ = utm.Remove(parameter.Key);
            }
        }

        return utm.Count == 0 ? ReadOnlyDictionary<string, string>.Empty : utm;
    }

    /// <summary>Decodes the optional per-domain consent override.</summary>
    private static ConsentMode? ReadOptionalConsentMode(DbDataReader reader, int ordinal)
    {
        string? raw = PostgresValues.String(reader, ordinal);

        return raw is null ? null : PostgresValues.ParseConsentMode(raw, ConsentMode.Off);
    }
}
