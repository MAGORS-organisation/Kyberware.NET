using System.Collections.Concurrent;
using System.Globalization;
using System.Net;

using Kyberware.Control.Configuration;
using Kyberware.Control.Features.Domains;
using Kyberware.Domain.Ports;
using Kyberware.Persistence.Fast.Caching;

using Microsoft.Extensions.DependencyInjection;

namespace Kyberware.IntegrationTests.Control;

/// <summary>One call to the management API, as <see cref="AuditTransactionTests"/> repeats it.</summary>
/// <param name="Method">The HTTP method.</param>
/// <param name="Path">Path and query, relative to the host root.</param>
/// <param name="Json">The body, or <see langword="null"/> for none.</param>
/// <param name="IdempotencyKey">The <c>Idempotency-Key</c> header, or <see langword="null"/> for none.</param>
public sealed record ManagementCall(HttpMethod Method, string Path, string? Json = null, string? IdempotencyKey = null);

/// <summary>
/// One control plane over one database, shared by every case of <see cref="AuditTransactionTests"/>.
/// </summary>
/// <remarks>
/// <para>
/// Shared because the class repeats every administrative operation, and a host per case would cost more
/// than all the cases together. The tests of this assembly run one after the other and each case works on
/// rows of its own, so the state of the whole database can be compared before and after a call.
/// </para>
/// <para>
/// Two seams are replaced. A test network has no DNS in which to prove that a domain is owned, and a probe
/// in front of the link cache reads the database at the moment that the cache is told about a change.
/// </para>
/// </remarks>
public sealed class AuditedControlPlane(KyberwareInfrastructureFixture infrastructure) : IAsyncLifetime
{
    private static readonly string[] AllEvents = ["link.created", "link.updated", "link.quarantined", "link.released"];

    private readonly PublishedTxtRecords _dns = new();
    private readonly RefusedStatements _refused = new();
    private TestDatabase? _database;
    private KyberwareTestHost<KyberwareControlOptions>? _host;
    private HttpClient? _client;
    private ControlCredentials? _key;
    private IReadOnlyList<string>? _tables;
    private int _names;

    /// <summary>The database behind the host.</summary>
    public TestDatabase Database => _database ?? throw NotStarted();

    /// <summary>The operator's tenant, which owns the key every call is made with.</summary>
    public Guid TenantId { get; private set; }

    /// <summary>A domain of the operator's tenant.</summary>
    public Guid DomainId { get; private set; }

    /// <summary>
    /// What the database held each time the link cache was told about a change. A call that fails or is cancelled
    /// tells nobody, so it is not here.
    /// </summary>
    public ConcurrentQueue<IReadOnlyList<string>> Invalidations { get; } = new();

    /// <summary>What happens the next times the link cache is told about a change, one step for each time.</summary>
    public ConcurrentQueue<Func<Task>> DuringInvalidation { get; } = new();

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        if (!DockerRequirement.ShouldRun)
        {
            return;
        }

        infrastructure.EnsureReady();

        _database = await infrastructure.CreateDatabaseAsync();
        (TenantId, DomainId) = await TenantWithDomainAsync();

        Dictionary<string, string?> settings = KyberwareTestSettings.Control(
            _database.ControlConnectionString,
            infrastructure.ValkeyConnectionString);

        settings["Kyberware:Control:InstanceTenantId"] = TenantId.ToString();
        settings["Kyberware:Control:RequireDomainOwnershipVerification"] = "true";
        settings["Kyberware:Abuse:ReportsPerHourPerIp"] = "1000";
        settings["Kyberware:Webhooks:AllowPrivateDestinations"] = "true";
        settings["Kyberware:Webhooks:MaxSubscriptionsPerTenant"] = "1000";

        _host = new KyberwareTestHost<KyberwareControlOptions>(settings, services => services
            .AddSingleton<IDnsTxtResolver>(_dns)
            .AddSingleton<ILinkCacheInvalidator>(provider =>
                new InvalidationProbe(this, ActivatorUtilities.CreateInstance<LinkCacheInvalidator>(provider))));
        _client = _host.CreateDirectClient();
        _key = await IssueKeyAsync(TenantId);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();

        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        if (_database is not null)
        {
            await _database.DisposeAsync();
        }

        _refused.Dispose();
        _refused.AssertNone();
    }

    /// <summary>A name no other case uses.</summary>
    /// <param name="prefix">What it names.</param>
    /// <returns>The name.</returns>
    public string Unique(string prefix) =>
        prefix + "-" + Interlocked.Increment(ref _names).ToString(CultureInfo.InvariantCulture);

    /// <summary>Makes a call as the owner of the operator's tenant.</summary>
    /// <param name="call">The call.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The response.</returns>
    public Task<HttpResponseMessage> SendAsync(ManagementCall call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(call);

        Dictionary<string, string>? headers = call.IdempotencyKey is null
            ? null
            : new(StringComparer.Ordinal) { ["Idempotency-Key"] = call.IdempotencyKey };

        return Key.SendRawAsync(Client, call.Method, call.Path, call.Json, headers, cancellationToken);
    }

    /// <summary>Sends a prepared request as it is.</summary>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The response, as soon as its headers are there.</returns>
    public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

    /// <summary>The credential every call is made with.</summary>
    public ControlCredentials Key => _key ?? throw NotStarted();

    /// <summary>Issues an owner key for a tenant.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <returns>The credential.</returns>
    public Task<ControlCredentials> IssueKeyAsync(Guid tenantId) =>
        ControlCredentials.IssueApiKeyAsync(_host ?? throw NotStarted(), Database, tenantId, "owner", CancellationToken.None);

    /// <summary>Reads the tenant of a key, which every key that is accepted may do.</summary>
    /// <param name="key">The credential.</param>
    /// <returns>The status of the answer.</returns>
    public async Task<HttpStatusCode> ReadOwnTenantAsync(ControlCredentials key)
    {
        ArgumentNullException.ThrowIfNull(key);

        using HttpResponseMessage response = await key.GetAsync(Client, "/api/v1/tenants/me", CancellationToken.None);

        return response.StatusCode;
    }

    /// <summary>Runs an insert that returns the identifier of the new row.</summary>
    /// <param name="sql">The statement, with <c>RETURNING id</c>.</param>
    /// <param name="parameters">Its parameters.</param>
    /// <returns>The identifier.</returns>
    public Task<Guid> InsertAsync(string sql, params object?[] parameters) =>
        Sql.ScalarAsync<Guid>(Database.DataSource, sql, parameters);

    /// <summary>
    /// Inserts a tenant with a domain and a webhook subscription to every link event, so that the outbox
    /// is part of what is compared.
    /// </summary>
    /// <returns>The tenant and its domain.</returns>
    public async Task<(Guid TenantId, Guid DomainId)> TenantWithDomainAsync()
    {
        string name = Unique("audited");
        Guid tenantId = await TestSeed.TenantAsync(Database, name);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost(name));
        _ = await SubscriptionAsync(tenantId);

        return (tenantId, domainId);
    }

    /// <summary>Inserts a webhook subscription to every link event.</summary>
    /// <param name="tenantId">Its owner.</param>
    /// <returns>The subscription.</returns>
    public Task<Guid> SubscriptionAsync(Guid tenantId) =>
        InsertAsync(
            """
            INSERT INTO webhook_subscriptions (tenant_id, url, secret_encrypted, event_types)
            VALUES ($1, 'https://example.com/hook', '\x00', $2)
            RETURNING id
            """,
            tenantId,
            AllEvents);

    /// <summary>Publishes the TXT record that proves a domain is owned by a tenant.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="host">The host of the domain.</param>
    public void PublishOwnership(Guid tenantId, string host) =>
        _ = _dns.Publish((_host ?? throw NotStarted()).Services, tenantId, host);

    /// <summary>
    /// Fingerprints every table except the audit log, one line for each table, so that a failed
    /// comparison names the table that changed.
    /// </summary>
    /// <returns>The lines, by table name.</returns>
    /// <remarks>
    /// Left out are the block of slug numbers a replica reserves for itself, and <c>last_used_at</c> of an
    /// API key. Both move on their own and are not part of any operation.
    /// </remarks>
    public Task<IReadOnlyList<string>> StateAsync() =>
        PerTableAsync(
            static table => table is not ("audit_log" or "slug_sequences"),
            "count(*) || ' rows, ' || coalesce(md5(string_agg(line, '|' ORDER BY line)), 'none')");

    /// <summary>Counts the rows of every table, the audit log included.</summary>
    /// <returns>One line for each table, by table name.</returns>
    public Task<IReadOnlyList<string>> RowsAsync() =>
        PerTableAsync(static table => table is not "slug_sequences", "count(*)");

    /// <summary>Counts the entries of the audit log for one action.</summary>
    /// <param name="action">The action.</param>
    /// <returns>The number of entries.</returns>
    public Task<long> EntriesAsync(string action) =>
        Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM audit_log WHERE action = $1", [action]);

    private HttpClient Client => _client ?? throw NotStarted();

    private async Task<IReadOnlyList<string>> PerTableAsync(Func<string, bool> included, string summary)
    {
        _tables ??= await Sql.StringsAsync(
            Database.DataSource,
            """
            SELECT c.relname
            FROM pg_class c
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relkind IN ('r', 'p') AND NOT c.relispartition
            """);

        IEnumerable<string> tables = _tables.Where(included).Select(table =>
            "SELECT '" + table + ": ' || " + summary
            + " FROM (SELECT (to_jsonb(t) - 'last_used_at')::text AS line FROM \"" + table + "\" t) AS lines");

        return await Sql.StringsAsync(Database.DataSource, string.Join(" UNION ALL ", tables) + " ORDER BY 1");
    }

    private static InvalidOperationException NotStarted() =>
        new("The audited control plane was never started, because there is no container runtime.");

    /// <summary>Looks at the database, and then passes the call on with its token, so that the product decides what it does.</summary>
    private sealed class InvalidationProbe(AuditedControlPlane owner, LinkCacheInvalidator product) : ILinkCacheInvalidator
    {
        public ValueTask InvalidateLinkAsync(string host, string slug, CancellationToken ct) =>
            LookAsync(() => product.InvalidateLinkAsync(host, slug, ct));

        public ValueTask InvalidateHostAsync(string host, CancellationToken ct) =>
            LookAsync(() => product.InvalidateHostAsync(host, ct));

        public ValueTask InvalidateTenantAsync(Guid tenantId, CancellationToken ct) =>
            LookAsync(() => product.InvalidateTenantAsync(tenantId, ct));

        private async ValueTask LookAsync(Func<ValueTask> tell)
        {
            IReadOnlyList<string> state = await owner.StateAsync();

            if (owner.DuringInvalidation.TryDequeue(out Func<Task>? happens))
            {
                await happens();
            }

            await tell();
            owner.Invalidations.Enqueue(state);
        }
    }
}
