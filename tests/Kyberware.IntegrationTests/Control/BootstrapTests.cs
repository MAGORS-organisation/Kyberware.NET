using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics.CodeAnalysis;
using System.Net;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Bootstrap;
using Kyberware.Control.Identity;
using Kyberware.Control.Workers;
using Kyberware.Persistence;

using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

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

    /// <summary>The bundle gives the roles of the services their rights after the last migration. A look at the tables between
    /// the two is refused.</summary>
    protected override bool ProvokesRefusals => true;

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
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(database, log);
        using HttpClient client = host.CreateDirectClient();

        // `helm install --wait` starts the migration job only when the control plane is ready.
        Assert.Equal(databaseExists ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, await VisitAsync(client, "/readyz"));
        Assert.NotEqual(HttpStatusCode.OK, await SignInAsync(client));

        await MigrateAsync(database);

        await Eventually.TrueAsync(
            async () => await SignInAsync(client) == HttpStatusCode.OK, "the first key signs in", Ct, NextTry);

        // Only the instance operator may list the tenants, and nobody configured one.
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, "/api/v1/tenants"));

        await log.HasAsync("The bootstrap waited");
        await TheTriesEndAsync(host);
        _ = Assert.Single(log.Lines, line => line.Contains("waits for the database", StringComparison.Ordinal));
        _ = Assert.Single(log.Lines, line => line.Contains("Bootstrap provisioned tenant", StringComparison.Ordinal));
        _ = Assert.Single(log.Lines, line => line.Contains("The bootstrap waited", StringComparison.Ordinal));
        Assert.DoesNotContain(log.Everything, line => line.Contains(OwnerKey[^43..], StringComparison.Ordinal));
    }

    /// <summary>
    /// Npgsql reads the types of a database when a pool opens its first connection, and then keeps them. A probe, a worker or
    /// a request can open each pool before the migration creates citext, the type of each host and each slug.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ServicesThatConnectBeforeTheMigration_ServeTheFirstLinkAfterIt_WithoutARestart(bool bootstrap)
    {
        TestDatabase database = await NewDatabaseAsync(exists: true);
        BootstrapLog log = new();
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(
            database, log, settings => settings["Kyberware:Bootstrap:Enabled"] = bootstrap ? "true" : "false");
        using HttpClient control = host.CreateDirectClient();
        using HttpClient edge = StartEdge(settings => settings["ConnectionStrings:Postgres"] = database.EdgeConnectionString)
            .CreateDirectClient();

        // Each of the three opens a pool of its own: EF Core, the plain statements of the control plane, and the edge node.
        // The second one also needs a table, so its answer is an error for now.
        Assert.Equal(HttpStatusCode.OK, await VisitAsync(control, "/readyz"));
        _ = await VisitAsync(control, "/.well-known/jwks.json");
        Assert.Equal(HttpStatusCode.OK, await VisitAsync(edge, "/readyz"));

        await log.HasAsync("waits for the database: relation \"tenants\" does not exist");
        await MigrateAsync(database);

        // Without the bootstrap, the operator brings the tenant and its key.
        ControlCredentials owner = bootstrap
            ? Owner
            : await ControlCredentials.IssueApiKeyAsync(
                host, database, await TestSeed.TenantAsync(database, "default", cancellationToken: Ct), KyberwareRoles.Owner, Ct);
        await Eventually.TrueAsync(
            async () => await StatusAsync(control, "/api/v1/domains", owner) == HttpStatusCode.OK, "the owner reads the domains", Ct, NextTry);

        string linkHost = TestSeed.UniqueHost("first-link");
        using (HttpResponseMessage created = await owner.PostRawAsync(
            control, "/api/v1/domains", $$"""{"host": "{{linkHost}}"}""", Ct))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, await StatusAsync(control, "/api/v1/domains", owner));

        Guid domainId = await Sql.ScalarAsync<Guid>(database.DataSource, "SELECT id FROM domains", cancellationToken: Ct);
        Guid tenantId = await Sql.ScalarAsync<Guid>(database.DataSource, "SELECT id FROM tenants", cancellationToken: Ct);
        Guid appId = await TestSeed.AppAsync(database, tenantId, domainId, "ios", "sk.example.app", "TEAM123456", cancellationToken: Ct);
        _ = await TestSeed.LinkAsync(
            database,
            tenantId,
            domainId,
            "promo",
            "https://example.test/landing",
            TestRules.IosAppOrStore("https://apps.apple.com/app/id123456789", "/promo"),
            cancellationToken: Ct);
        ControlCredentials app = await ControlCredentials.IssueSdkKeyAsync(host, database, tenantId, appId, Ct);

        using HttpResponseMessage opened = await app.PostRawAsync(
            control,
            "/v1/resolve-link",
            $$"""{"url": "https://{{linkHost}}/promo", "install_id": "install-1", "platform": "ios"}""",
            Ct);

        // An app opens the link, a visitor follows it, and somebody prints its QR code.
        Assert.Equal(
            (HttpStatusCode.OK, HttpStatusCode.Redirect, HttpStatusCode.OK),
            (opened.StatusCode, await VisitAsync(edge, "/promo", linkHost), await VisitAsync(edge, "/promo/qr", linkHost)));
        Assert.Contains("\"matched\":true", await opened.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    /// <summary>
    /// Without the wait, the first pass fails and the next one comes after the interval: six hours for the retention, and for
    /// the first download of the GeoIP database.
    /// </summary>
    [RequiresDockerFact]
    public async Task TheFirstPassOfEachWorker_ComesSoonAfterTheMigration_AndNoErrorBeforeIt()
    {
        string[] jobs = [RollupWorker.Job, RetentionWorker.Job, WebhookDispatchWorker.Job, KeyRotationWorker.Job];
        TestDatabase database = await NewDatabaseAsync(exists: false);
        BootstrapLog log = new();
        using HttpClient client = StartControl(
            database,
            log,
            static settings =>
            {
                settings["Kyberware:Workers:Enabled"] = "true";
                settings["Kyberware:Workers:StartupJitterSeconds"] = "0";
            }).CreateDirectClient();
        await Eventually.TrueAsync(() => EachWorker("waits for the database"), "each worker waits", Ct);

        // The copy has the tables of all migrations at once. Otherwise a pass can come between two of them.
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "CREATE DATABASE " + database.Name + " TEMPLATE " + KyberwareInfrastructureFixture.TemplateDatabase,
            cancellationToken: Ct);

        await Eventually.TrueAsync(() => EachWorker("completed a pass"), "the first pass of each worker", Ct, NextTry);
        Assert.DoesNotContain(log.Everything, line => line.Contains("failed a pass", StringComparison.Ordinal));
        Assert.DoesNotContain(log.Everything, line => line.Contains("this pass is skipped", StringComparison.Ordinal));

        // The first report reads the state of the roll-up, and the second one needs a function of the same script.
        await Eventually.TrueAsync(
            async () => await SignInAsync(client) == HttpStatusCode.OK, "the first key signs in", Ct, NextTry);
        Assert.Equal(
            (HttpStatusCode.OK, HttpStatusCode.OK),
            (await StatusAsync(client, "/api/v1/analytics/timeseries?from=2026-12-01T00:00:00Z&to=2026-12-20T00:00:00Z"),
                await StatusAsync(client, "/api/v1/analytics/breakdown?dimension=platform")));

        Task<bool> EachWorker(string text) => Task.FromResult(
            jobs.All(job => log.Everything.Any(line => line.Contains("Worker " + job + " " + text, StringComparison.Ordinal))));
    }

    [RequiresDockerFact]
    public async Task TwoReplicasThatWait_CreateOneTenant_AndBothKnowTheInstanceOperator()
    {
        TestDatabase database = await NewDatabaseAsync(exists: true);
        BootstrapLog log = new();
        using HttpClient first = StartControl(database, log).CreateDirectClient();
        using HttpClient second = StartControl(database, log).CreateDirectClient();

        await MigrateAsync(database);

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

    /// <summary>
    /// The replicas can share the file of a generated key. The second one must not replace the key of the first one in it, lose
    /// in PostgreSQL, and then delete the only copy.
    /// </summary>
    [RequiresDockerFact]
    public async Task TwoReplicasThatSeeNoTenant_CreateOne_AndTheFileThatTheyShareHasItsKey()
    {
        await using KeyFile file = new();
        BootstrapLog log = new();
        List<Task<HttpClient>> starts = [];

        await using (NpgsqlConnection blocker = await Database.OpenAsync(Ct))
        await using (NpgsqlTransaction transaction = await blocker.BeginTransactionAsync(Ct))
        {
            // The first replica writes its file and its tenant, and then it waits before its key. The second one sees no tenant.
            await using (NpgsqlCommand command = new("LOCK TABLE api_keys IN SHARE MODE", blocker, transaction))
            {
                _ = await command.ExecuteNonQueryAsync(Ct);
            }

            for (int replicas = 1; replicas <= 2; replicas++)
            {
                KyberwareTestHost<KyberwareControlOptions> replica = StartControl(Database, log, file.Configure);
                starts.Add(Task.Run(replica.CreateDirectClient, Ct));
                await Eventually.TrueAsync(
                    async () => await Sql.ScalarAsync<long>(
                        Database.DataSource,
                        "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'",
                        cancellationToken: Ct) == replicas,
                    "the replica waits",
                    Ct,
                    NextTry);
            }

            await transaction.CommitAsync(Ct);
        }

        foreach (HttpClient client in await Task.WhenAll(starts))
        {
            using (client)
            {
                Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, "/api/v1/tenants", await file.ReadAsync()));
            }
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
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(
            database, log, settings => settings["Kyberware:Bootstrap:InitialApiKey"] = "kyberware_too_short");
        using HttpClient client = host.CreateDirectClient();

        await MigrateAsync(database);

        await log.HasAsync("The bootstrap waited");
        await TheTriesEndAsync(host);
        _ = Assert.Single(log.Lines, line => line.Contains("is not an API key this instance accepts", StringComparison.Ordinal));
        Assert.Equal((0L, 0L), await TenantsAndKeysAsync(database));
    }

    [RequiresDockerFact]
    public async Task AnErrorInTheMiddle_LeavesNoTenantWithoutAKey_AndTheNextTryCreatesBoth()
    {
        await using KeyFile file = new();
        BootstrapLog log = new();
        WriteFault refusal = await WriteFault.RefuseInsertsAsync(Database.DataSource, "api_keys", "true", Ct);
        using HttpClient client = StartControl(Database, log, file.Configure).CreateDirectClient();
        await log.HasAsync("waits for the database");
        Assert.Equal((0L, 0L), await TenantsAndKeysAsync(Database));

        // A script can read the file as soon as it exists, so the next try must not hand out a different key.
        ControlCredentials generated = await file.ReadAsync();
        await refusal.DisposeAsync();

        await Eventually.TrueAsync(
            async () => await StatusAsync(client, "/api/v1/api-keys", generated) == HttpStatusCode.OK,
            "the key of the first try signs in",
            Ct,
            NextTry);
        Assert.Equal((1L, 1L), await TenantsAndKeysAsync(Database));
    }

    [RequiresDockerFact]
    public async Task AnAnswerThatIsLostAfterTheCommit_DoesNotTakeTheOnlyCopyOfAGeneratedKey()
    {
        await using KeyFile file = new();
        LostAnswer lost = new();

        using HttpClient client = StartControl(
            Database,
            new BootstrapLog(),
            file.Configure,
            services => services.ConfigureDbContext<KyberwareDbContext>(options => options.AddInterceptors(lost))).CreateDirectClient();

        Assert.True(lost.Commits > 0, "PostgreSQL stored the tenant, and the control plane did not get the answer.");
        Assert.Equal((1L, 1L), await TenantsAndKeysAsync(Database));
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, "/api/v1/api-keys", await file.ReadAsync()));
    }

    /// <summary>Without a repetition by EF Core, only the next try of the bootstrap finds out that the key was stored.</summary>
    [RequiresDockerFact]
    public async Task AKeyThatWasStoredWithoutAnAnswer_IsStillHandedOut_ByTheNextTry()
    {
        LostAnswer lost = new();
        BootstrapLog log = new();
        await using StringWriter console = new();

        using HttpClient client = StartControl(
            Database,
            log,
            settings =>
            {
                settings["Kyberware:Bootstrap:InitialApiKey"] = null;
                settings["Kyberware:Bootstrap:AllowConsoleSecretOutput"] = "true";
                settings["Kyberware:Persistence:MaxRetryCount"] = "0";
            },
            services =>
            {
                _ = services.ConfigureDbContext<KyberwareDbContext>(options => options.AddInterceptors(lost));
                _ = services.Remove(services.Single(service => service.ImplementationType == typeof(ControlBootstrapService)));
                _ = services.AddHostedService(provider => new ControlBootstrapService(
                    provider.GetRequiredService<IServiceScopeFactory>(),
                    provider.GetRequiredService<IOptionsMonitor<BootstrapOptions>>(),
                    provider.GetRequiredService<IOptionsMonitor<KyberwareControlOptions>>(),
                    provider.GetRequiredService<KyberwareInstanceOperator>(),
                    TimeProvider.System,
                    provider.GetRequiredService<ILogger<ControlBootstrapService>>(),
                    console));
            }).CreateDirectClient();

        Assert.Equal(1, lost.Commits);
        Assert.Equal((1L, 1L), await TenantsAndKeysAsync(Database));
        _ = Assert.Single(log.Lines, line => line.Contains("Bootstrap provisioned tenant", StringComparison.Ordinal));
        string printed = Assert.Single(console.ToString().Split('\n'), line => line.Contains("  key:", StringComparison.Ordinal));
        ControlCredentials generated = ControlCredentials.FromToken(printed.Split(':')[1].Trim(), Guid.Empty);
        Assert.Equal(HttpStatusCode.OK, await StatusAsync(client, "/api/v1/api-keys", generated));
    }

    /// <summary>The replicas can have a file each. The one that loses must not keep a key that opens nothing.</summary>
    [RequiresDockerFact]
    public async Task AKeyThatWasNotStored_LeavesNoFile_WhenAnotherReplicaCreatesTheTenantFirst()
    {
        await using KeyFile file = new();
        BootstrapLog log = new();
        await using WriteFault refusal = await WriteFault.RefuseInsertsAsync(Database.DataSource, "api_keys", "true", Ct);
        using HttpClient client = StartControl(Database, log, file.Configure).CreateDirectClient();
        await log.HasAsync("waits for the database");
        Assert.True(File.Exists(file.Path), "The key goes to its file before PostgreSQL stores it.");

        // The other replica, whose key was not refused.
        _ = await TestSeed.TenantAsync(Database, "default", cancellationToken: Ct);

        await log.HasAsync("The bootstrap waited");
        Assert.False(File.Exists(file.Path), "The key in the file was never stored.");
        _ = Assert.Single(log.Lines, line => line.Contains("Another control-plane replica", StringComparison.Ordinal));
    }

    /// <summary>The next start knows only that there is a tenant. It cannot say that the key in the file is not the right one.</summary>
    [RequiresDockerFact]
    public async Task AControlPlaneThatStopsBeforeItsKeyIsStored_SaysWhichFileCanHaveADeadKey()
    {
        await using KeyFile file = new();
        BootstrapLog log = new();
        await using WriteFault refusal = await WriteFault.RefuseInsertsAsync(Database.DataSource, "api_keys", "true", Ct);
        KyberwareTestHost<KyberwareControlOptions> host = StartControl(Database, log, file.Configure);
        using HttpClient client = host.CreateDirectClient();
        await log.HasAsync("waits for the database");

        await host.DisposeAsync();

        Assert.True(File.Exists(file.Path), "The key can be the only one: PostgreSQL can have stored it without an answer.");
        _ = Assert.Single(
            log.Lines,
            line => line.Contains("stops before PostgreSQL has confirmed the owner key in " + file.Path, StringComparison.Ordinal));
    }

    /// <summary>
    /// Applies the migrations as the migration job does: from another process. Without a pool of its own, EF Core would also
    /// refresh the types that the pool of the control plane knows. A job cannot do that, and the tests would not see it.
    /// </summary>
    private static Task MigrateAsync(TestDatabase database) => KyberwareInfrastructureFixture.ApplyMigrationAsync(
        new NpgsqlConnectionStringBuilder(database.ConnectionString) { Pooling = false }.ConnectionString,
        KyberwareInfrastructureFixture.Login("kyberware_control"),
        KyberwareInfrastructureFixture.Login("kyberware_edge"),
        Ct);

    /// <summary>The last line of the log does not prove that no further try comes.</summary>
    private static Task TheTriesEndAsync(KyberwareTestHost<KyberwareControlOptions> host) =>
        host.Services.GetServices<IHostedService>().OfType<ControlBootstrapService>().Single()
            .ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10), Ct);

    /// <summary>A request without a key, as a probe or a visitor sends it.</summary>
    private static async Task<HttpStatusCode> VisitAsync(HttpClient client, string path, string? host = null)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, new Uri(path, UriKind.Relative));
        request.Headers.Host = host;
        request.Headers.UserAgent.ParseAdd(UserAgents.DesktopChrome);

        using HttpResponseMessage response = await client.SendAsync(request, Ct);
        return response.StatusCode;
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

        TestDatabase database = Infrastructure.OpenDatabase(name);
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
            database.ControlConnectionString,
            Infrastructure.ValkeyConnectionString);
        settings["Kyberware:Bootstrap:InitialApiKey"] = OwnerKey;
        settings["Logging:LogLevel:Kyberware.Control"] = "Information";
        configure?.Invoke(settings);

        KyberwareTestHost<KyberwareControlOptions> host = new(settings, services =>
        {
            _ = services.AddSingleton<ILoggerProvider>(log);
            replaceServices?.Invoke(services);
        });
        DisposeWithTest(host);

        return host;
    }

    /// <summary>The file of a key that the control plane generates.</summary>
    private sealed class KeyFile : IAsyncDisposable
    {
        internal string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "kyberware-owner-" + Guid.NewGuid().ToString("N") + ".key");

        public ValueTask DisposeAsync()
        {
            File.Delete(Path);
            return ValueTask.CompletedTask;
        }

        internal void Configure(Dictionary<string, string?> settings)
        {
            settings["Kyberware:Bootstrap:InitialApiKey"] = null;
            settings["Kyberware:Bootstrap:ExportKeyPath"] = Path;
        }

        internal async Task<ControlCredentials> ReadAsync() =>
            ControlCredentials.FromToken((await File.ReadAllTextAsync(Path, Ct)).Trim(), Guid.Empty);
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
