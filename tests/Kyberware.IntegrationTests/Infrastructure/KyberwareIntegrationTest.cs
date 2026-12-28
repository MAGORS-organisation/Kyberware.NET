using Kyberware.Control.Configuration;
using Kyberware.Edge.Configuration;

using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.IntegrationTests.Infrastructure;

/// <summary>
/// Base class for every test in this assembly: one database of its own, and the two hosts on top of it.
/// </summary>
/// <remarks>
/// <para>
/// The database is created in <see cref="InitializeAsync"/> and dropped in
/// <see cref="DisposeAsync"/>, so no test can see another's rows. The hosts are created on demand,
/// because most tests need only one of them and starting a host costs more than the query it is
/// there to make.
/// </para>
/// <para>
/// The hosts sign in to PostgreSQL with the roles of their services, as in an installation. A statement for which such a role
/// has no right fails the test (<see cref="RefusedStatements"/>).
/// </para>
/// <para>
/// When there is no container runtime this class does nothing at all: every test method is decorated
/// with <see cref="RequiresDockerFactAttribute"/> and is skipped before it runs, so the fields stay
/// unset and no container is ever asked for.
/// </para>
/// </remarks>
public abstract class KyberwareIntegrationTest : IAsyncLifetime
{
    private readonly List<IAsyncDisposable> _disposables = [];
    private readonly RefusedStatements _refused = new();
    private TestDatabase? _database;

    /// <summary>Creates the test.</summary>
    /// <param name="infrastructure">The assembly-wide containers.</param>
    /// <exception cref="ArgumentNullException"><paramref name="infrastructure"/> is <see langword="null"/>.</exception>
    protected KyberwareIntegrationTest(KyberwareInfrastructureFixture infrastructure)
    {
        ArgumentNullException.ThrowIfNull(infrastructure);

        Infrastructure = infrastructure;
    }

    /// <summary>The assembly-wide PostgreSQL and Valkey instances.</summary>
    protected KyberwareInfrastructureFixture Infrastructure { get; }

    /// <summary>This test's own database.</summary>
    protected TestDatabase Database =>
        _database ?? throw new InvalidOperationException(
            "The test database was never created, which means the infrastructure was not available. "
            + "A test that reaches this should have been skipped by RequiresDockerFactAttribute.");

    /// <summary>Whether the tests of this class make PostgreSQL refuse statements on purpose.</summary>
    protected virtual bool ProvokesRefusals => false;

    /// <summary>The token xUnit cancels when the test is abandoned.</summary>
    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <inheritdoc />
    public virtual async ValueTask InitializeAsync()
    {
        if (!DockerRequirement.ShouldRun)
        {
            // Skipped by the attribute; nothing to prepare and nothing to report.
            return;
        }

        Infrastructure.EnsureReady();

        _database = await Infrastructure.CreateDatabaseAsync(Ct);
        _disposables.Add(_database);
    }

    /// <inheritdoc />
    public virtual async ValueTask DisposeAsync()
    {
        string[] unknownPayloads = await UndocumentedPayloadsAsync();

        // Reverse order: the hosts hold connection pools against the database that is dropped last.
        for (int i = _disposables.Count - 1; i >= 0; i--)
        {
            await _disposables[i].DisposeAsync();
        }

        _disposables.Clear();
        _database = null;
        _refused.Dispose();

        GC.SuppressFinalize(this);

        if (!ProvokesRefusals)
        {
            _refused.AssertNone();
        }

        Assert.True(
            unknownPayloads.Length == 0,
            $"The control plane stored a payload of a webhook that is not as its schema in tests/Kyberware.ContractTests/Contracts says:\n{string.Join('\n', unknownPayloads)}");
    }

    /// <summary>Compares the webhook payloads that the control plane stored with their schemas. A receiver has only the schemas.</summary>
    private async Task<string[]> UndocumentedPayloadsAsync()
    {
        if (_database is null || !_disposables.OfType<KyberwareTestHost<KyberwareControlOptions>>().Any())
        {
            return [];
        }

        // A row that a test itself wrote has the payload {}.
        string? stored = await Sql.ScalarAsync<string>(
            _database.DataSource,
            "SELECT json_agg(DISTINCT jsonb_build_array(event_type, payload::text))::text FROM webhook_deliveries WHERE payload <> '{}'");

        return
        [
            .. from delivery in JsonSerializer.Deserialize<string[][]>(stored ?? "[]")!
               from problem in DocumentedAnswers.ProblemsOfPayload(delivery[0], delivery[1])
               select problem,
        ];
    }

    /// <summary>
    /// Starts the edge data plane against this test's database.
    /// </summary>
    /// <param name="configure">Optional adjustment of the configuration before the host is built.</param>
    /// <param name="valkey">
    /// The L2 connection string. Defaults to the fixture's Valkey; pass
    /// <see cref="KyberwareInfrastructureFixture.UnreachableValkeyConnectionString"/> for the Valkey outage
    /// case, or an empty string for an L1-only host.
    /// </param>
    /// <returns>The host, disposed with the test.</returns>
    protected KyberwareTestHost<EdgeOptions> StartEdge(
        Action<Dictionary<string, string?>>? configure = null,
        string? valkey = null)
    {
        Dictionary<string, string?> settings = KyberwareTestSettings.Edge(
            Database.EdgeConnectionString,
            valkey ?? Infrastructure.ValkeyConnectionString);

        configure?.Invoke(settings);

        KyberwareTestHost<EdgeOptions> host = new(settings);
        _disposables.Add(host);

        return host;
    }

    /// <summary>
    /// Starts the control plane against this test's database.
    /// </summary>
    /// <param name="configure">Optional adjustment of the configuration before the host is built.</param>
    /// <param name="valkey">The L2 connection string; defaults to the fixture's Valkey.</param>
    /// <param name="replaceServices">Replaces services, for example the DNS.</param>
    /// <returns>The host, disposed with the test.</returns>
    protected KyberwareTestHost<KyberwareControlOptions> StartControl(
        Action<Dictionary<string, string?>>? configure = null,
        string? valkey = null,
        Action<IServiceCollection>? replaceServices = null)
    {
        Dictionary<string, string?> settings = KyberwareTestSettings.Control(
            Database.ControlConnectionString,
            valkey ?? Infrastructure.ValkeyConnectionString);

        configure?.Invoke(settings);

        KyberwareTestHost<KyberwareControlOptions> host = new(settings, replaceServices);
        _disposables.Add(host);

        return host;
    }

    /// <summary>Registers something for disposal at the end of the test.</summary>
    /// <param name="disposable">The resource.</param>
    protected void DisposeWithTest(IAsyncDisposable disposable)
    {
        ArgumentNullException.ThrowIfNull(disposable);

        _disposables.Add(disposable);
    }
}
