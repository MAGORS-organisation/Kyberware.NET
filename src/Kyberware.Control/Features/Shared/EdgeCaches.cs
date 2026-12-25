namespace Kyberware.Control.Features.Shared;

/// <summary>
/// Drops what the edge nodes hold of a change that is stored.
/// </summary>
/// <remarks>
/// <para>
/// The change is stored by now. So a caller that hangs up must not stop this, and no method takes the token of the
/// request. A cache that does not answer must not turn the answer into an error, which would deny the change, so a
/// failure is only a warning in the log.
/// </para>
/// <para>
/// Each request has an instance of its own, because the instance counts failures. Without Valkey, each call takes
/// seconds to fail, and a tenant can have thousands of hosts. So it gives up after some failures in a row.
/// </para>
/// </remarks>
public sealed partial class EdgeCaches
{
    /// <summary>Failures in a row after which the edge nodes are not told about the rest.</summary>
    private const int MaxFailuresInARow = 3;

    private readonly ILinkCacheInvalidator _invalidator;
    private readonly ILogger<EdgeCaches> _logger;

    private int _failuresInARow;

    /// <summary>Creates the instance of one request.</summary>
    /// <param name="invalidator">Tells the edge nodes.</param>
    /// <param name="logger">Logger.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public EdgeCaches(ILinkCacheInvalidator invalidator, ILogger<EdgeCaches> logger)
    {
        ArgumentNullException.ThrowIfNull(invalidator);
        ArgumentNullException.ThrowIfNull(logger);

        _invalidator = invalidator;
        _logger = logger;
    }

    /// <summary>Drops one short link.</summary>
    /// <param name="host">The host of the link.</param>
    /// <param name="slug">The slug of the link.</param>
    /// <returns>A task that completes when the edge nodes have been told, or when that has failed.</returns>
    public Task DropLinkAsync(string host, string slug) =>
        DropAsync("short link", host + "/" + slug, () => _invalidator.InvalidateLinkAsync(host, slug, CancellationToken.None));

    /// <summary>Drops the configuration, the association files and the short links of a host.</summary>
    /// <param name="host">The host.</param>
    /// <returns>A task that completes when the edge nodes have been told, or when that has failed.</returns>
    public Task DropHostAsync(string host) =>
        DropAsync("host", host, () => _invalidator.InvalidateHostAsync(host, CancellationToken.None));

    /// <summary>Drops the short links and the domain configurations of a tenant. The association files of its hosts stay.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <returns>A task that completes when the edge nodes have been told, or when that has failed.</returns>
    public Task DropTenantAsync(Guid tenantId) =>
        DropAsync("tenant", tenantId.ToString(), () => _invalidator.InvalidateTenantAsync(tenantId, CancellationToken.None));

    private async Task DropAsync(string kind, string id, Func<ValueTask> invalidate)
    {
        if (_failuresInARow == MaxFailuresInARow)
        {
            return;
        }

        try
        {
            await invalidate();
            _failuresInARow = 0;
        }
        catch (Exception exception)
        {
            _failuresInARow++;
            LogNotTold(_logger, exception, kind, id);

            if (_failuresInARow == MaxFailuresInARow)
            {
                LogGaveUp(_logger, MaxFailuresInARow);
            }
        }
    }

    [LoggerMessage(
        EventId = 5902,
        Level = LogLevel.Warning,
        Message = "The change is stored, but the edge nodes could not be told about the {Kind} {Id}. They can use the old "
            + "values until their cached entries expire.")]
    private static partial void LogNotTold(ILogger logger, Exception exception, string kind, string id);

    [LoggerMessage(
        EventId = 5903,
        Level = LogLevel.Warning,
        Message = "The caches failed {Failures} times in a row. If the change reaches more hosts, the edge nodes are not "
            + "told about them.")]
    private static partial void LogGaveUp(ILogger logger, int failures);
}
