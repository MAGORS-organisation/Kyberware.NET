using System.Text.Json;

using Microsoft.Extensions.Caching.Hybrid;

using StackExchange.Redis;

namespace Kyberware.Persistence.Fast.Caching;

/// <summary>
/// Drops cached link data after a control plane change, using <c>HybridCache</c> tags
/// and broadcasts invalidations across edge nodes via Valkey Pub/Sub.
/// </summary>
public sealed class LinkCacheInvalidator : ILinkCacheInvalidator
{
    /// <summary>The Pub/Sub channel used for cache invalidation events.</summary>
    public const string InvalidationChannel = "kyberware:cache:invalidation";

    private readonly HybridCache _cache;
    private readonly IConnectionMultiplexer? _redis;

    /// <summary>Creates the invalidator.</summary>
    /// <param name="cache">The two-level cache.</param>
    /// <param name="redis">Optional Redis/Valkey connection multiplexer for Pub/Sub invalidations.</param>
    /// <exception cref="ArgumentNullException"><paramref name="cache"/> is <see langword="null"/>.</exception>
    public LinkCacheInvalidator(HybridCache cache, IConnectionMultiplexer? redis = null)
    {
        ArgumentNullException.ThrowIfNull(cache);

        _cache = cache;
        _redis = redis;
    }

    /// <inheritdoc />
    public async ValueTask InvalidateLinkAsync(string host, string slug, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(slug);

        string normalizedHost = NormalizeHost(host);
        string normalizedSlug = SlugPolicy.TryNormalize(slug, out string parsed) ? parsed : slug;

        await _cache.RemoveAsync(LinkCacheKeys.Link(normalizedHost, normalizedSlug), ct);
        await PublishAsync(new CacheInvalidationMessage("link", Host: normalizedHost, Slug: normalizedSlug));
    }

    /// <inheritdoc />
    public async ValueTask InvalidateHostAsync(string host, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);

        string normalizedHost = NormalizeHost(host);

        await RemoveHostAsync(normalizedHost, ct);
        await PublishAsync(new CacheInvalidationMessage("host", Host: normalizedHost));
    }

    /// <inheritdoc />
    public async ValueTask InvalidateTenantAsync(Guid tenantId, CancellationToken ct)
    {
        await _cache.RemoveByTagAsync(LinkCacheKeys.TenantTag(tenantId), ct);
        await PublishAsync(new CacheInvalidationMessage("tenant", TenantId: tenantId));
    }

    private async ValueTask RemoveHostAsync(string host, CancellationToken ct)
    {
        await _cache.RemoveByTagAsync(LinkCacheKeys.HostTag(host), ct);

        await _cache.RemoveAsync(
            [
                LinkCacheKeys.Domain(host),
                LinkCacheKeys.Aasa(host),
                LinkCacheKeys.AssetLinks(host),
            ],
            ct);
    }

    private async ValueTask PublishAsync(CacheInvalidationMessage message)
    {
        if (_redis is null)
        {
            return;
        }

        // Also without a connection: the client then keeps the message until its connection is back, or until its time
        // limit. A failure goes to the caller, because the edge nodes know nothing of the change then.
        string payload = JsonSerializer.Serialize(message, FastPersistenceJsonContext.Default.CacheInvalidationMessage);
        _ = await _redis.GetSubscriber().PublishAsync(RedisChannel.Literal(InvalidationChannel), payload);
    }

    private static string NormalizeHost(string host) =>
        HostNormalizer.TryNormalize(host, out string normalized) ? normalized : host;
}
