using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Net;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Bootstrap;
using Kyberware.Persistence;

using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Npgsql;

namespace Kyberware.IntegrationTests.Control;

/// <summary>
/// The first tenant and its owner key on a database that is not ready when the control plane starts. The bundled
/// PostgreSQL of the Helm chart is always such a database: the migration job runs after the pods are ready.
/// </summary>
[SuppressMessage(
    "Reliability",
    "CA2000:Dispose objects before losing scope",
    Justification = "The hosts and the databases are disposed with the test by KyberwareIntegrationTest.")]
public sealed class BootstrapTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    private const string OwnerKey = "kyberware_F1rstKey_0123456789abcdefghijklmnopqrstuvwxyzABCDEFG";

    /// <summary>Longer than the longest time between two tries.</summary>
    private static readonly TimeSpan NextTry = TimeSpan.FromSeconds(45);

    private static readonly ControlCredentials Owner = ControlCredentials.FromToken(OwnerKey, Guid.Empty);

    /// <summary>Docker Compose starts the control plane after the migration, and scripts sign in at once.</summary>
    [RequiresDockerFact]
    public async Task OnADatabaseThatIsReady_TheFirstRequestCanSignIn()
    {
        BootstrapLog log = new();
        using HttpClient client = StartControl(Database, log).CreateDirectClient();

        Assert.Equal(HttpStatusCode.OK, await SignInAsync(client));
        Assert.DoesNotContain(log.Lines, line => line.Contains("The bootstrap wait", StringComparison.Ordinal));
    }

    [RequiresDockerTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BeforeTheMigration_TheControlPlaneStarts_AndLaterTheFirstKeySignsIn_WithoutARestart(bool databaseExists)
    {
        TestDatabase database = await NewDatabaseAsync(databaseExists);
        BootstrapLog log = new();
        using HttpClient client = StartControl(database, log).CreateDirectClient();

        // `helm install --wait` starts the migration job only when the control plane is ready.
        using (HttpResponseMessage ready = await client.GetAsync(new Uri("/readyz", UriKind.Relative), Ct))
        {
            Assert.Equal(databaseExists ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        }

        Assert.NotEqual(HttpStatusCode.OK, await SignInAsync(client));

        await KyberwareInfrastructureFixture.ApplyMigrationAsync(database.ConnectionString, Ct);

        await Eventually.TrueAsync(
            async () => await SignInAsync(client) == HttpStatusCode.OK, "the first key signs in", Ct, NextTry);

        // Only the instance operator may list the tenants, and nobody configured one.
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, "/api/v1/tenants"));

        await log.HasAsync("The bootstrap waited");
        _ = Assert.Single(log.Lines, line => line.Contains("waits for the database", StringComparison.Ordinal));
        _ = Assert.Single(log.Lines, line => line.Contains("Bootstrap provisioned tenant", StringComparison.Ordinal));
        _ = Assert.Single(log.Lines, line => line.Contains("The bootstrap waited", StringComparison.Ordinal));
        Assert.DoesNotContain(log.Everything, line => line.Contains(OwnerKey[^43..], StringComparison.Ordinal));
    }

    [RequiresDockerFact]
    public async Task TwoReplicasThatWait_CreateOneTenant_AndBothKnowTheInstanceOperator()
    {
        TestDatabase database = await NewDatabaseAsync(exists: true);
        BootstrapLog log = new();
        using HttpClient first = StartControl(database, log).CreateDirectClient();
        using HttpClient second = StartControl(database, log).CreateDirectClient();

        await KyberwareInfrastructureFixture.ApplyMigrationAsync(database.ConnectionString, Ct);

        foreach (HttpClient replica in new[] { first, second })
        {
            await Eventually.TrueAsync(
                async () => await StatusAsync(replica, "/api/v1/tenants") == HttpStatusCode.OK,
                "each replica knows the instance operator",
                Ct,
                NextTry);
        }

        Assert.Equal((1L, 1L), await TenantsAndKeysAsync(database));
        _ = Assert.Single(log.Lines, line => line.Contains("Bootstrap provisioned tenant", StringComparison.Ordinal));

        // EF Core would write this error with a stack trace for each try before the migration.
        Assert.DoesNotContain(log.Everything, line => line.Contains("42P01: relation", StringComparison.Ordinal));
    }

    [RequiresDockerFact]
    public async Task TwoReplicasThatWriteAtTheSameTime_CreateOneTenant_AndTheOtherOneSaysSo()
    {
        BootstrapLog log = new();
        KyberwareTestHost<KyberwareControlOptions>[] replicas = [StartControl(Database, log), StartControl(Database, log)];
        Task<HttpClient>[] starts;

        await using (NpgsqlConnection blocker = await Database.OpenAsync(Ct))
        await using (NpgsqlTransaction transaction = await blocker.BeginTransactionAsync(Ct))
        {
            // Both replicas see that there is no tenant, and none of them can write yet.
            await using (NpgsqlCommand command = new("LOCK TABLE tenants IN SHARE MODE", blocker, transaction))
            {
                _ = await command.ExecuteNonQueryAsync(Ct);
            }

            starts = [.. replicas.Select(static replica => Task.Run(replica.CreateDirectClient, Ct))];
            await Eventually.TrueAsync(
                async () => await Sql.ScalarAsync<long>(
                    Database.DataSource,
                    "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'",
                    cancellationToken: Ct) == replicas.Length,
                "both replicas write",
                Ct,
                NextTry);
            await transaction.CommitAsync(Ct);
        }

        foreach (Task<HttpClient> start in starts)
        {
            using HttpClient client = await start;
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, "/api/v1/tenants"));
        }

        Assert.Equal((1L, 1L), await TenantsAndKeysAsync(Database));
        _ = Assert.Single(log.Lines, line => line.Contains("Bootstrap provisioned tenant", StringComparison.Ordinal));
        _ = Assert.Single(log.Lines, line => line.Contains("Another control-plane replica", StringComparison.Ordinal));
    }

    [RequiresDockerFact]
    public async Task AKeyInAWrongForm_EndsTheTries_WhenTheTablesExist()
    {
        TestDatabase database = await NewDatabaseAsync(exists: true);
        BootstrapLog log = new();
        using HttpClient client = StartControl(
            database, log, settings => settings["Kyberware:Bootstrap:InitialApiKey"] = "kyberware_too_short").CreateDirectClient();

        await KyberwareInfrastructureFixture.ApplyMigrationAsync(database.ConnectionString, Ct);

        await log.HasAsync("The bootstrap waited");
        _ = Assert.Single(log.Lines, line => line.Contains("is not an API key this instance accepts", StringComparison.Ordinal));
        Assert.Equal((0L, 0L), await TenantsAndKeysAsync(database));
    }

    [RequiresDockerFact]
    public async Task AnErrorInTheMiddle_LeavesNoTenantWithoutAKey_AndTheNextTryCreatesBoth()
    {
        BootstrapLog log = new();
        WriteFault refusal = await WriteFault.RefuseInsertsAsync(Database.DataSource, "api_keys", "true", Ct);
        using HttpClient client = StartControl(Database, log).CreateDirectClient();
        await log.HasAsync("waits for the database");
        Assert.Equal((0L, 0L), await TenantsAndKeysAsync(Database));

        await refusal.DisposeAsync();

        await Eventually.TrueAsync(
            async () => await SignInAsync(client) == HttpStatusCode.OK, "the first key signs in", Ct, NextTry);
        Assert.Equal((1L, 1L), await TenantsAndKeysAsync(Database));
    }

    [RequiresDockerFact]
    public async Task AnAnswerThatIsLostAfterTheCommit_DoesNotTakeTheOnlyCopyOfAGeneratedKey()
    {
        string path = Path.Combine(Path.GetTempPath(), "kyberware-owner-" + Guid.NewGuid().ToString("N") + ".key");
        LostAnswer lost = new();

        try
        {
            using HttpClient client = StartControl(
                Database,
                new BootstrapLog(),
                settings =>
                {
                    settings["Kyberware:Bootstrap:InitialApiKey"] = null;
                    settings["Kyberware:Bootstrap:ExportKeyPath"] = path;
                },
                services => services.ConfigureDbContext<KyberwareDbContext>(options => options.AddInterceptors(lost))).CreateDirectClient();

            Assert.True(lost.Commits > 0, "PostgreSQL stored the tenant, and the control plane did not get the answer.");
            Assert.Equal((1L, 1L), await TenantsAndKeysAsync(Database));
            ControlCredentials generated = ControlCredentials.FromToken((await File.ReadAllTextAsync(path, Ct)).Trim(), Guid.Empty);
            Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, "/api/v1/api-keys", generated));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static async Task<HttpStatusCode> SignInAsync(HttpClient client) => await StatusAsync(client, "/api/v1/api-keys");

    private static async Task<HttpStatusCode> StatusAsync(HttpClient client, string path, ControlCredentials? key = null)
    {
        using HttpResponseMessage response = await (key ?? Owner).GetAsync(client, path, Ct);
        return response.StatusCode;
    }

    private static async Task<(long Tenants, long Keys)> TenantsAndKeysAsync(TestDatabase database) => (
        await Sql.ScalarAsync<long>(database.DataSource, "SELECT count(*) FROM tenants", cancellationToken: Ct),
        await Sql.ScalarAsync<long>(database.DataSource, "SELECT count(*) FROM api_keys", cancellationToken: Ct));

    /// <summary>A database without tables, or only the name of one that the migration creates.</summary>
    private async Task<TestDatabase> NewDatabaseAsync(bool exists)
    {
        string name = "kyberware_new_" + Guid.NewGuid().ToString("N");

        if (exists)
        {
            _ = await Sql.ExecuteAsync(Database.DataSource, "CREATE DATABASE " + name + " TEMPLATE template0", cancellationToken: Ct);
        }

        TestDatabase database = new(name, Infrastructure.DatabaseConnectionString(name), Infrastructure.AdminConnectionString);
        DisposeWithTest(database);

        return database;
    }

    private KyberwareTestHost<KyberwareControlOptions> StartControl(
        TestDatabase database,
        BootstrapLog log,
        Action<Dictionary<string, string?>>? configure = null,
        Action<IServiceCollection>? replaceServices = null)
    {
        Dictionary<string, string?> settings = KyberwareTestSettings.Control(
            database.ConnectionString,
            Infrastructure.ValkeyConnectionString);
        settings["Kyberware:Bootstrap:InitialApiKey"] = OwnerKey;
        settings["Logging:LogLevel:" + typeof(ControlBootstrapService).FullName] = "Information";
        configure?.Invoke(settings);

        KyberwareTestHost<KyberwareControlOptions> host = new(settings, services =>
        {
            _ = services.AddSingleton<ILoggerProvider>(log);
            replaceServices?.Invoke(services);
        });
        DisposeWithTest(host);

        return host;
    }

    /// <summary>Breaks the connection when PostgreSQL has stored the first transaction and has not said so yet.</summary>
    private sealed class LostAnswer : DbTransactionInterceptor
    {
        private int _commits;

        internal int Commits => Volatile.Read(ref _commits);

        public override Task TransactionCommittedAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) =>
            Interlocked.Increment(ref _commits) == 1
                ? throw new NpgsqlException("Exception while reading from stream", new IOException("Connection reset by peer"))
                : Task.CompletedTask;
    }

    /// <summary>What the operator reads. <see cref="Lines"/> are the ones of the bootstrap, without their exceptions.</summary>
    private sealed class BootstrapLog : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _lines = new();
        private readonly ConcurrentQueue<string> _everything = new();

        internal IReadOnlyCollection<string> Lines => _lines;

        internal IReadOnlyCollection<string> Everything => _everything;

        internal Task HasAsync(string text) => Eventually.TrueAsync(
            () => Task.FromResult(_lines.Any(line => line.Contains(text, StringComparison.Ordinal))),
            "a line of the log with: " + text,
            Ct,
            NextTry);

        public ILogger CreateLogger(string categoryName) =>
            new Category(this, isBootstrap: categoryName == typeof(ControlBootstrapService).FullName);

        public void Dispose()
        {
        }

        private sealed class Category(BootstrapLog log, bool isBootstrap) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                string line = formatter(state, exception);
                log._everything.Enqueue(line + exception);

                if (isBootstrap)
                {
                    log._lines.Enqueue(line);
                }
            }
        }
    }
}
