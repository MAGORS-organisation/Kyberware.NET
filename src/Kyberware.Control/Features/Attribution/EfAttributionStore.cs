using System.Collections.ObjectModel;
using System.Text.Json;

using Kyberware.Domain.Attribution;
using Kyberware.Domain.Entities;
using Kyberware.Domain.Links;
using Kyberware.Domain.Ports;
using Kyberware.Domain.Privacy;
using Kyberware.Domain.Serialization;
using Kyberware.Persistence;
using Kyberware.Persistence.Repositories;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Kyberware.Control.Features.Attribution;

/// <summary>
/// The production <see cref="IAttributionStore"/>: EF Core for the control plane rows, the cached
/// link store for the one lookup that happens per reported open.
/// </summary>
/// <remarks>
/// The two integrity rules live in <see cref="AttributionRepository"/>, with the unique index
/// violations that back them up. This class does not re-implement them. It owns the transaction that
/// ties a decision to the claim code it was presented with, and it exists so the use cases can be
/// exercised without a database and so that the link and claim code reads sit behind the same seam
/// as the writes.
/// </remarks>
public sealed partial class EfAttributionStore : IAttributionStore
{
    private const string DeletedTenantStatus = "deleted";

    private readonly KyberwareDbContext _db;
    private readonly AttributionRepository _attributions;
    private readonly ILinkStore _links;
    private readonly ILogger<EfAttributionStore> _logger;

    /// <summary>
    /// Creates the store.
    /// </summary>
    /// <param name="db">The control plane context.</param>
    /// <param name="attributions">Repository owning the attribution invariants.</param>
    /// <param name="links">Cached link lookup, used for reported opens.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public EfAttributionStore(
        KyberwareDbContext db,
        AttributionRepository attributions,
        ILinkStore links,
        ILogger<EfAttributionStore> logger)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(attributions);
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(logger);

        _db = db;
        _attributions = attributions;
        _links = links;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<ConsentMode> GetTenantConsentModeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        string? mode = await _db.Tenants
            .AsNoTracking()
            .Where(t => t.Id == tenantId && t.Status != DeletedTenantStatus)
            .Select(t => t.ConsentMode)
            .FirstOrDefaultAsync(cancellationToken);

        return ParseConsentMode(mode);
    }

    /// <inheritdoc />
    public Task<Install> GetOrCreateInstallAsync(Install candidate, CancellationToken cancellationToken) =>
        _attributions.GetOrCreateInstallAsync(candidate, cancellationToken);

    /// <inheritdoc />
    public async Task RecordLoginKeyAsync(Guid installRowId, byte[] loginKeyHash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(loginKeyHash);

        Install? install = await _db.Installs
            .FirstOrDefaultAsync(i => i.Id == installRowId, cancellationToken);

        if (install is null || (install.LoginKeyHash is { } existing && existing.AsSpan().SequenceEqual(loginKeyHash)))
        {
            return;
        }

        install.LoginKeyHash = loginKeyHash;
        _ = await _db.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task BackfillInstallAsync(
        Guid installRowId,
        string? platform,
        string? appVersion,
        string? rawReferrer,
        CancellationToken cancellationToken)
    {
        Install? install = await _db.Installs
            .FirstOrDefaultAsync(i => i.Id == installRowId, cancellationToken);

        if (install is null)
        {
            return;
        }

        bool changed = false;
        if ((string.IsNullOrWhiteSpace(install.Platform) || string.Equals(install.Platform, "unknown", StringComparison.Ordinal))
            && !string.IsNullOrWhiteSpace(platform)
            && !string.Equals(platform, "unknown", StringComparison.Ordinal))
        {
            install.Platform = platform;
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(install.AppVersion) && !string.IsNullOrWhiteSpace(appVersion))
        {
            install.AppVersion = appVersion;
            changed = true;
        }

        if (string.IsNullOrWhiteSpace(install.RawReferrer) && !string.IsNullOrWhiteSpace(rawReferrer))
        {
            install.RawReferrer = rawReferrer;
            changed = true;
        }

        if (changed)
        {
            _ = await _db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <inheritdoc />
    public Task<AttributionRecord?> FindAttributionByInstallAsync(Guid installRowId, CancellationToken cancellationToken) =>
        _attributions.FindByInstallAsync(installRowId, cancellationToken);

    /// <inheritdoc />
    public Task<AttributionCommitResult> TryCreateAttributionAtomicAsync(
        AttributionRecord record,
        AttributionRecord? refusal,
        ClaimCodeRecord? claimCode,
        string eventType,
        DateTimeOffset now,
        Func<AttributionRecord, string>? buildOutboxPayloadJson,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);

        return DecideAsync(
            token => _attributions.TryCreateAsync(record, Announce(eventType, buildOutboxPayloadJson), token),
            refusal,
            claimCode,
            now,
            cancellationToken);
    }

    /// <inheritdoc />
    public Task<AttributionCommitResult> TryUpgradeNoneAttributionAtomicAsync(
        AttributionRecord replacement,
        ClaimCodeRecord? claimCode,
        string eventType,
        DateTimeOffset now,
        Func<AttributionRecord, string>? buildOutboxPayloadJson,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(replacement);

        return DecideAsync(
            token => _attributions.TryReplaceNoneAsync(replacement, Announce(eventType, buildOutboxPayloadJson), token),
            refusal: null,
            claimCode,
            now,
            cancellationToken);
    }

    /// <summary>
    /// Makes one attribution decision and spends the claim code it was presented with, in one
    /// transaction.
    /// </summary>
    /// <param name="write">Writes the attribution inside the transaction.</param>
    /// <param name="refusal">The decision to store when the click is already claimed, if any.</param>
    /// <param name="claimCode">The presented claim code, if any.</param>
    /// <param name="now">The instant of the decision.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What happened to the attribution and to the claim code.</returns>
    private async Task<AttributionCommitResult> DecideAsync(
        Func<CancellationToken, Task<AttributionWriteResult>> write,
        AttributionRecord? refusal,
        ClaimCodeRecord? claimCode,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        return await _db.InTransactionAsync(
            async token =>
            {
                bool spent = claimCode is not null && await SpendClaimCodeAsync(claimCode.Id, now, token);

                // A code that somebody else spent after it was inspected buys nothing.
                AttributionWriteResult result = claimCode is null || spent
                    ? await write(token)
                    : new AttributionWriteResult(AttributionOutcome.ClickAlreadyClaimed, Record: null);

                if (result.Outcome == AttributionOutcome.ClickAlreadyClaimed && refusal is not null)
                {
                    AttributionWriteResult refused = await _attributions.TryCreateAsync(refusal, announce: null, token);

                    // Another call for the same installation decided first, and its decision stands.
                    if (refused.Outcome == AttributionOutcome.AlreadyAttributed)
                    {
                        result = refused;
                    }
                }

                // Every outcome commits, because the code is spent even when it bought nothing: left
                // outstanding it could only still be guessed. A failure on the way here leaves the
                // code, the decision and the event as they were.
                return new AttributionCommitResult(result, spent);
            },
            cancellationToken);
    }

    private static Func<AttributionRecord, OutboxEvent>? Announce(
        string eventType,
        Func<AttributionRecord, string>? buildOutboxPayloadJson) =>
        buildOutboxPayloadJson is null
            ? null
            : stored => new OutboxEvent(eventType, buildOutboxPayloadJson(stored));

    /// <summary>Marks a claim code as spent, unless it already is.</summary>
    /// <param name="claimCodeId">The code row.</param>
    /// <param name="consumedAt">The instant of redemption.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="false"/> when a concurrent redemption spent the code first.</returns>
    /// <remarks>
    /// Private on purpose. Spending a code is part of the decision it was presented for, so it is
    /// reachable only from <see cref="DecideAsync"/>, inside its transaction.
    /// </remarks>
    private async Task<bool> SpendClaimCodeAsync(Guid claimCodeId, DateTimeOffset consumedAt, CancellationToken cancellationToken)
    {
        int changed = await _db.ClaimCodes
            .Where(c => c.Id == claimCodeId && c.ConsumedAt == null)
            .ExecuteUpdateAsync(c => c.SetProperty(x => x.ConsumedAt, consumedAt), cancellationToken);

        return changed == 1;
    }

    /// <inheritdoc />
    public async Task<ClaimCodeRecord?> FindClaimCodeAsync(byte[] codeHash, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(codeHash);

        return await _db.ClaimCodes
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.CodeHash == codeHash, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ClaimCodeRecord> AddClaimCodeAsync(ClaimCodeRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);

        _ = _db.ClaimCodes.Add(record);
        _ = await _db.SaveChangesAsync(cancellationToken);

        return record;
    }

    /// <inheritdoc />
    public async Task<bool> TryAddClaimCodeAsync(ClaimCodeRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);

        if (record.Id == Guid.Empty)
        {
            record.Id = Guid.CreateVersion7();
        }

        if (!_db.Database.IsRelational())
        {
            ClaimCodeRecord? existing = await _db.ClaimCodes
                .FirstOrDefaultAsync(c => c.TenantId == record.TenantId && c.CodeHash == record.CodeHash, cancellationToken);

            if (existing is not null)
            {
                if (existing.ConsumedAt is null && existing.ExpiresAt > record.CreatedAt)
                {
                    return false;
                }

                existing.ClickId = record.ClickId;
                existing.LinkId = record.LinkId;
                existing.ExpiresAt = record.ExpiresAt;
                existing.CreatedAt = record.CreatedAt;
                existing.ConsumedAt = null;
            }
            else
            {
                _ = _db.ClaimCodes.Add(record);
            }

            _ = await _db.SaveChangesAsync(cancellationToken);
            return true;
        }

        const string insertSql = """
            INSERT INTO claim_codes (id, tenant_id, code_hash, click_id, link_id, expires_at, created_at)
            VALUES (@id, @tenant_id, @code_hash, @click_id, @link_id, @expires_at, @created_at)
            ON CONFLICT (tenant_id, code_hash) DO UPDATE
                SET click_id = EXCLUDED.click_id,
                    link_id = EXCLUDED.link_id,
                    expires_at = EXCLUDED.expires_at,
                    created_at = EXCLUDED.created_at,
                    consumed_at = NULL
              WHERE claim_codes.consumed_at IS NOT NULL
                 OR claim_codes.expires_at <= EXCLUDED.created_at
            """;

        int written = await _db.Database.ExecuteSqlRawAsync(
            insertSql,
            [
                new Npgsql.NpgsqlParameter("id", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = record.Id },
                new Npgsql.NpgsqlParameter("tenant_id", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = record.TenantId },
                new Npgsql.NpgsqlParameter("code_hash", NpgsqlTypes.NpgsqlDbType.Bytea) { Value = record.CodeHash },
                new Npgsql.NpgsqlParameter("click_id", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)record.ClickId ?? DBNull.Value },
                new Npgsql.NpgsqlParameter("link_id", NpgsqlTypes.NpgsqlDbType.Bigint) { Value = (object?)record.LinkId ?? DBNull.Value },
                new Npgsql.NpgsqlParameter("expires_at", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = record.ExpiresAt },
                new Npgsql.NpgsqlParameter("created_at", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = record.CreatedAt },
            ],
            cancellationToken);

        return written == 1;
    }

    /// <inheritdoc />
    public async Task<AttributedLink?> FindLinkAsync(long linkId, CancellationToken cancellationToken)
    {
        var row = await _db.Links
            .AsNoTracking()
            .Where(l => l.Id == linkId)
            .Select(l => new
            {
                l.Id,
                l.TenantId,
                l.DeeplinkPath,
                l.Title,
                l.Utm,
                l.RoutingRules,
                Campaign = _db.Campaigns
                    .Where(c => c.Id == l.CampaignId)
                    .Select(c => c.Name)
                    .FirstOrDefault(),
                DomainConsentMode = _db.Domains
                    .Where(d => d.Id == l.DomainId)
                    .Select(d => d.ConsentModeOverride)
                    .FirstOrDefault(),
            })
            .FirstOrDefaultAsync(cancellationToken);

        return row is null
            ? null
            : new AttributedLink(
                row.Id,
                row.TenantId,
                row.DeeplinkPath,
                row.Campaign,
                row.Title,
                ReadParameters(row.Utm),
                ReadRoutingRules(row.RoutingRules),
                DomainConsentMode: ParseNullableConsentMode(row.DomainConsentMode));
    }

    /// <inheritdoc />
    public async Task<ConsentMode?> GetStrictestDomainConsentModeAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        List<string> overrides = await _db.Domains
            .AsNoTracking()
            .Where(d => d.TenantId == tenantId && d.ConsentModeOverride != null)
            .Select(d => d.ConsentModeOverride!)
            .Distinct()
            .ToListAsync(cancellationToken);

        return overrides.Count == 0
            ? null
            : overrides.Select(ParseConsentMode).Min();
    }

    /// <inheritdoc />
    public async Task<OwnDomain?> FindDomainAsync(Guid tenantId, string host, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);

        var row = await _db.Domains
            .AsNoTracking()
            .Where(d => d.TenantId == tenantId && d.Host == host)
            .Select(d => new { d.ConsentModeOverride, d.IsActive })
            .FirstOrDefaultAsync(cancellationToken);

        return row is null ? null : new OwnDomain(ParseNullableConsentMode(row.ConsentModeOverride), row.IsActive);
    }

    /// <inheritdoc />
    public async Task<AttributedLink?> FindLinkByHostAndSlugAsync(string host, string slug, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);

        LinkSnapshot? snapshot = await _links.FindAsync(host, slug, cancellationToken);

        return snapshot is null
            ? null
            : new AttributedLink(
                snapshot.Id,
                snapshot.TenantId,
                snapshot.DeeplinkPath,
                Campaign: null,
                snapshot.Title,
                snapshot.Utm,
                snapshot.RoutingRules,
                snapshot.IsServable(DateTimeOffset.UtcNow),
                snapshot.DomainConsentMode,
                snapshot.CampaignId);
    }

    /// <inheritdoc />
    public Task<string?> FindCampaignNameAsync(Guid campaignId, CancellationToken cancellationToken) =>
        _db.Campaigns
            .AsNoTracking()
            .Where(c => c.Id == campaignId)
            .Select(c => c.Name)
            .FirstOrDefaultAsync(cancellationToken);

    private static Kyberware.Domain.Routing.RoutingRule[] ReadRoutingRules(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize(json, KyberwareDomainJsonContext.Default.RoutingRuleArray) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>Maps an optional stored domain consent override onto the enumeration, failing closed.</summary>
    private static ConsentMode? ParseNullableConsentMode(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : ParseConsentMode(value);

    /// <summary>Maps the stored consent mode text onto the enumeration, failing closed.</summary>
    private static ConsentMode ParseConsentMode(string? value) => value switch
    {
        "full" => ConsentMode.Full,
        "aggregate_only" => ConsentMode.AggregateOnly,
        _ => ConsentMode.Off,
    };

    /// <summary>
    /// Decodes the UTM document of a link. A document that is not a flat string map degrades to no
    /// parameters rather than failing the attribution; the match is still correct, only poorer.
    /// </summary>
    private ReadOnlyDictionary<string, string> ReadParameters(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return ReadOnlyDictionary<string, string>.Empty;
        }

        try
        {
            Dictionary<string, string>? values =
                JsonSerializer.Deserialize(json, KyberwareDomainJsonContext.Default.DictionaryStringString);

            return values is null || values.Count == 0
                ? ReadOnlyDictionary<string, string>.Empty
                : new ReadOnlyDictionary<string, string>(values);
        }
        catch (JsonException exception)
        {
            LogMalformedUtm(_logger, exception);
            return ReadOnlyDictionary<string, string>.Empty;
        }
    }

    [LoggerMessage(
        EventId = 5201,
        Level = LogLevel.Warning,
        Message = "A links.utm document is not a flat string map and was ignored.")]
    private static partial void LogMalformedUtm(ILogger logger, Exception exception);
}
