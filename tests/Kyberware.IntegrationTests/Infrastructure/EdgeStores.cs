using Kyberware.Domain.Ports;
using Kyberware.Persistence.Fast.Attribution;
using Kyberware.Persistence.Fast.Configuration;
using Kyberware.Persistence.Fast.Data;
using Kyberware.Persistence.Fast.Links;
using Kyberware.Persistence.Fast.Telemetry;
using Kyberware.Persistence.Fast.WellKnown;

using Microsoft.Extensions.Logging.Abstractions;

using Npgsql;

namespace Kyberware.IntegrationTests.Infrastructure;

/// <summary>
/// The hot-path stores of <c>Kyberware.Persistence.Fast</c>, built directly over a test database.
/// </summary>
/// <remarks>
/// These are the three types the resolve and attribution paths actually query through, so a test
/// that wants to assert on the SQL — the <c>citext</c> casts, the lateral joins, the partition
/// pruning hints — goes through them rather than through a copy of the query. Starting a whole edge
/// host for that would be an order of magnitude more expensive and would prove less: the host would
/// answer from cache.
/// </remarks>
public sealed class EdgeStores : IAsyncDisposable
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly NpgsqlDataSource _controlDataSource;
    private readonly KyberwareReadDataSource _readDataSource;

    private EdgeStores(NpgsqlDataSource dataSource, NpgsqlDataSource controlDataSource, FastPersistenceOptions options)
    {
        _dataSource = dataSource;
        _controlDataSource = controlDataSource;
        _readDataSource = new KyberwareReadDataSource(dataSource, isReplica: false);

        Links = new DapperLinkStore(_readDataSource, options);
        Domains = new DapperDomainConfigStore(_readDataSource, options);

        // Only the control plane looks a click up again. The role of the edge node cannot read the click events.
        Clicks = new DapperClickLookup(controlDataSource, options, NullLogger<DapperClickLookup>.Instance);
        ClickWriter = new CopyClickEventWriter(dataSource);
    }

    /// <summary>The single query behind the resolve path.</summary>
    public ILinkStore Links { get; }

    /// <summary>Per-host configuration and the two association documents.</summary>
    public IDomainConfigStore Domains { get; }

    /// <summary>Click lookups for attribution, with their partition pruning hints.</summary>
    public IClickLookup Clicks { get; }

    /// <summary>The binary <c>COPY</c> click event writer.</summary>
    public IClickEventWriter ClickWriter { get; }

    /// <summary>Opens the stores over a test database.</summary>
    /// <param name="database">The test database.</param>
    /// <param name="options">Hot-path options; the shipped defaults when omitted.</param>
    /// <returns>The stores.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="database"/> is <see langword="null"/>.</exception>
    public static EdgeStores Open(TestDatabase database, FastPersistenceOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(database);

        return new EdgeStores(
            NpgsqlDataSource.Create(database.EdgeConnectionString),
            NpgsqlDataSource.Create(database.ControlConnectionString),
            options ?? new FastPersistenceOptions());
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _readDataSource.DisposeAsync();
        await _dataSource.DisposeAsync();
        await _controlDataSource.DisposeAsync();
    }
}
