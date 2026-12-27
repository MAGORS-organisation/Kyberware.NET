using Kyberware.Control.Configuration;
using Kyberware.Control.Identity;
using Kyberware.Control.Infrastructure;
using Kyberware.Control.Workers;
using Kyberware.Crypto;
using Kyberware.Domain.Entities;
using Kyberware.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using Npgsql;

namespace Kyberware.Control.Features.Bootstrap;

/// <summary>
/// Gives an empty installation its first tenant and its first owner key, and tells the identity module
/// which tenant operates the instance.
/// </summary>
/// <remarks>
/// <para>
/// <b>The secret.</b> The owner key is the one credential nobody can obtain any other way. The intended
/// route is that the operator generates it and hands it in through
/// <see cref="BootstrapOptions.InitialApiKey"/>, so it never has to leave the process at all. A key
/// the engine mints itself leaves by exactly one route: the file named in
/// <see cref="BootstrapOptions.ExportKeyPath"/> when that is set (written owner-only on Unix), or
/// otherwise, only when explicitly allowed, a block on standard output marked
/// <c>KYBERWARE BOOTSTRAP OWNER KEY</c>. With none of the three configured nothing is provisioned. It never goes through
/// <see cref="ILogger"/>: the logging pipeline exports to OTLP collectors and log stores that keep it
/// forever and show it to everybody with dashboard access. The log records only the key's non-secret
/// prefix, so the operator can find and revoke it later.
/// </para>
/// <para>
/// <b>The operator.</b> When <c>Kyberware:Control:InstanceTenantId</c> is not configured, the tenant found
/// under <see cref="BootstrapOptions.DefaultTenantSlug"/> is reported to <see cref="KyberwareInstanceOperator"/>
/// on every start — not only on the start that created it — so the first owner keeps the right to
/// create tenants across restarts and configuration reloads.
/// </para>
/// <para>
/// <b>Several replicas.</b> Two control-plane replicas starting on an empty database both see no
/// tenant. An advisory lock lets one of them provision at a time; the other one then finds the
/// winner's tenant, provisions nothing, prints nothing and does not touch a file with the winner's key.
/// </para>
/// <para>
/// <b>A database that is not ready.</b> When the Helm chart brings its own PostgreSQL, the migration runs after the pods
/// start, and with <c>helm install --wait</c> only after they are ready. So the start-up never waits for the tables, and
/// it waits only some seconds for a PostgreSQL that does not answer. The service then continues in the background, with
/// at most 30 seconds between two tries, until it worked or the host stops. When <see cref="BootstrapOptions.Enabled"/>
/// is off, it creates no tenant, but it still waits for the database: EF Core has to learn the types of the new tables, and
/// the log has to say why the control plane does not work yet.
/// </para>
/// <para>
/// <b>Failures are loud.</b> The log says once that the control plane waits, then every five minutes, and once more at
/// the end. An error that a new try cannot solve ends the tries and is reported at error level with what to do. Nothing
/// is swallowed at debug level, which used to leave a fresh installation with no credential and no explanation.
/// </para>
/// </remarks>
public sealed class ControlBootstrapService : BackgroundService
{
    /// <summary>The marker an operator greps for in the container output.</summary>
    public const string ConsoleMarker = "KYBERWARE BOOTSTRAP OWNER KEY";

    /// <summary>What an operator does after changing the bootstrap configuration.</summary>
    private const string RecreateAdvice =
        "recreate kyberware-control so it reads the new value (Docker Compose: `docker compose up -d`, not "
        + "`restart`; Helm: `helm upgrade`, or `kubectl rollout restart` after editing an existing Secret).";

    private const string UniqueViolation = "23505";

    /// <summary>Key of the advisory lock that a replica holds while it creates the first tenant.</summary>
    private static readonly long ProvisioningLock = PostgresLeaderLock.KeyOf("kyberware.bootstrap");

    /// <summary>The waits between the tries of the start-up, while PostgreSQL does not answer.</summary>
    private static readonly TimeSpan[] RetryDelays =
        [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(6)];

    /// <summary>How often the log repeats that the bootstrap still waits.</summary>
    private static readonly TimeSpan ReminderInterval = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptionsMonitor<BootstrapOptions> _bootstrapOptions;
    private readonly IOptionsMonitor<KyberwareControlOptions> _controlOptions;
    private readonly KyberwareInstanceOperator _instanceOperator;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ControlBootstrapService> _logger;
    private readonly TextWriter _console;

    /// <summary>What the last try wanted to store, while nobody knows whether PostgreSQL has stored it.</summary>
    private FirstTenant? _unconfirmed;

    /// <summary>Creates the bootstrap service.</summary>
    /// <param name="scopeFactory">Creates the scope the database work runs in.</param>
    /// <param name="bootstrapOptions">Bootstrap configuration.</param>
    /// <param name="controlOptions">Control-plane configuration (the configured operator tenant).</param>
    /// <param name="instanceOperator">Receives the operator tenant the bootstrap provisions or finds.</param>
    /// <param name="timeProvider">Clock of the waits between two tries.</param>
    /// <param name="logger">Logger. Never receives the secret.</param>
    public ControlBootstrapService(
        IServiceScopeFactory scopeFactory,
        IOptionsMonitor<BootstrapOptions> bootstrapOptions,
        IOptionsMonitor<KyberwareControlOptions> controlOptions,
        KyberwareInstanceOperator instanceOperator,
        TimeProvider timeProvider,
        ILogger<ControlBootstrapService> logger)
        : this(scopeFactory, bootstrapOptions, controlOptions, instanceOperator, timeProvider, logger, Console.Out)
    {
    }

    /// <summary>Creates the bootstrap service with an explicit standard output, for tests.</summary>
    /// <param name="scopeFactory">Creates the scope the database work runs in.</param>
    /// <param name="bootstrapOptions">Bootstrap configuration.</param>
    /// <param name="controlOptions">Control-plane configuration (the configured operator tenant).</param>
    /// <param name="instanceOperator">Receives the operator tenant the bootstrap provisions or finds.</param>
    /// <param name="timeProvider">Clock of the waits between two tries.</param>
    /// <param name="logger">Logger. Never receives the secret.</param>
    /// <param name="console">Where the one-time key block is written.</param>
    internal ControlBootstrapService(
        IServiceScopeFactory scopeFactory,
        IOptionsMonitor<BootstrapOptions> bootstrapOptions,
        IOptionsMonitor<KyberwareControlOptions> controlOptions,
        KyberwareInstanceOperator instanceOperator,
        TimeProvider timeProvider,
        ILogger<ControlBootstrapService> logger,
        TextWriter console)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _bootstrapOptions = bootstrapOptions ?? throw new ArgumentNullException(nameof(bootstrapOptions));
        _controlOptions = controlOptions ?? throw new ArgumentNullException(nameof(controlOptions));
        _instanceOperator = instanceOperator ?? throw new ArgumentNullException(nameof(instanceOperator));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _console = console ?? throw new ArgumentNullException(nameof(console));
    }

    /// <inheritdoc />
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        BootstrapOptions options = _bootstrapOptions.CurrentValue;

        if (!options.Enabled)
        {
            if (_logger.IsEnabled(LogLevel.Information))
            {
                string source = _instanceOperator.IsConfigured ? "Kyberware:Control:InstanceTenantId" : "not set";
                _logger.LogInformation("Bootstrap provisioning is disabled. The operator tenant is {Source}.", source);
            }

            // Only the look at the database is left, and the start-up does not have to wait for it.
            await base.StartAsync(cancellationToken);
            return;
        }

        for (int attempt = 0; ; attempt++)
        {
            try
            {
                await RunAsync(options, cancellationToken);
                return;
            }
            catch (Exception exception) when (IsTransient(exception) && attempt < RetryDelays.Length
                                              && !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(
                    "The database is not reachable yet (attempt {Attempt}); bootstrap retries in {Delay}.",
                    attempt + 1,
                    RetryDelays[attempt]);

                await Task.Delay(RetryDelays[attempt], _timeProvider, cancellationToken);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                if (FindObstacle(exception) is not { } obstacle)
                {
                    LogFailure(exception);
                    return;
                }

                LogWaiting(obstacle);
                await base.StartAsync(cancellationToken);
                return;
            }
        }
    }

    /// <summary>
    /// Tries again until it worked. Runs only when the database was not ready in the start-up, or when the bootstrap is off.
    /// </summary>
    /// <param name="stoppingToken">Cancelled when the host stops.</param>
    /// <returns>A task that ends without an error in every case.</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        long started = _timeProvider.GetTimestamp();
        long reported = started;

        // With the bootstrap off, the start-up has not looked at the database yet.
        bool waits = _bootstrapOptions.CurrentValue.Enabled;
        int pauses = 0;

        while (true)
        {
            try
            {
                if (waits)
                {
                    await Task.Delay(DatabaseWait.After(pauses++), _timeProvider, stoppingToken);
                }

                await RunAsync(_bootstrapOptions.CurrentValue, stoppingToken);

                if (waits && _logger.IsEnabled(LogLevel.Information))
                {
                    _logger.LogInformation("The bootstrap waited {Elapsed} for the database and has ended.", ElapsedSince(started));
                }

                return;
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                if (FindObstacle(exception) is not { } obstacle)
                {
                    LogFailure(exception);
                    return;
                }

                if (!waits)
                {
                    waits = true;
                    LogWaiting(obstacle);
                }
                else if (_timeProvider.GetElapsedTime(reported) >= ReminderInterval)
                {
                    reported = _timeProvider.GetTimestamp();
                    _logger.LogWarning(
                        "The bootstrap still waits for the database after {Elapsed}: {Reason}. Make sure that PostgreSQL "
                        + "answers and that the migration has ended. The control plane tries again by itself.",
                        ElapsedSince(started),
                        ReasonOf(obstacle));
                }
            }
#pragma warning disable CA1031 // Whatever the stop of the host interrupts is not an error. The next start tries again.
            catch (Exception)
#pragma warning restore CA1031
            {
                if (_unconfirmed?.ExportedTo is { } path)
                {
                    _logger.LogWarning(
                        "The control plane stops before PostgreSQL has confirmed the owner key in {ExportPath}. If the key in "
                        + "this file does not sign in later, another replica has created the first tenant: use its key.",
                        path);
                }

                return;
            }
        }
    }

    /// <summary>Finds out why the database cannot serve the bootstrap yet.</summary>
    /// <param name="exception">The error that ended a try.</param>
    /// <returns>
    /// The error of PostgreSQL or of its connection, or <see langword="null"/> when a new try ends in the same way.
    /// </returns>
    /// <remarks>
    /// Not only a missing table is an obstacle. The server starts, a migration creates a column, an administrator gives
    /// the role its password or its rights: all this changes the database without a restart of the control plane. The
    /// values of the first tenant do not change, so an answer about them (class 22 or 23) is not an obstacle.
    /// </remarks>
    internal static Exception? FindObstacle(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case PostgresException { SqlState: ['2', '2' or '3', ..] }:
                    return null;

                case NpgsqlException or TimeoutException:
                    return current;
            }
        }

        return null;
    }

    /// <summary>Writes the one-time key block in the form the documentation tells operators to grep for.</summary>
    /// <param name="console">Standard output.</param>
    /// <param name="tenantSlug">Slug of the provisioned tenant.</param>
    /// <param name="tenantId">Identifier of the provisioned tenant.</param>
    /// <param name="token">The owner key.</param>
    internal static void WriteKeyBlock(TextWriter console, string tenantSlug, Guid tenantId, string token)
    {
        string rule = new('=', 78);

        console.WriteLine(rule);
        console.WriteLine(ConsoleMarker + " — shown once, store it now");
        console.WriteLine("  tenant: " + tenantSlug + " (" + tenantId.ToString() + ")");
        console.WriteLine("  key:    " + token);
        console.WriteLine("  Sign in with `kyberware login`, create a named owner key for everyday use");
        console.WriteLine("  with `kyberware keys create`, then revoke this one with `kyberware keys revoke`.");
        console.WriteLine(rule);
        console.Flush();
    }

    /// <summary>Writes the key to a file only its owner can read.</summary>
    /// <param name="path">Target path.</param>
    /// <param name="token">The owner key.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the file is written.</returns>
    internal static async Task ExportKeyAsync(string path, string token, CancellationToken cancellationToken)
    {
        string? directory = Path.GetDirectoryName(path);

        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        FileStreamOptions fileOptions = new()
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.None,
        };

        if (!OperatingSystem.IsWindows())
        {
            // Owner-only from the moment it exists, and again if it already existed with a wider mode,
            // so the secret is never in a file anyone else can read.
            fileOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        await using (FileStream stream = new(path, fileOptions))
        await using (StreamWriter writer = new(stream))
        {
            await writer.WriteLineAsync(token.AsMemory(), cancellationToken);
        }

        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private async Task RunAsync(BootstrapOptions options, CancellationToken cancellationToken)
    {
        using IServiceScope scope = _scopeFactory.CreateScope();
        KyberwareDbContext db = scope.ServiceProvider.GetRequiredService<KyberwareDbContext>();
        await CheckDatabaseAsync(db, cancellationToken);

        if (!options.Enabled)
        {
            return;
        }

        string slug = string.IsNullOrWhiteSpace(options.DefaultTenantSlug)
            ? "default"
            : options.DefaultTenantSlug.Trim().ToLowerInvariant();

        if (!await AnyTenantAsync(db, cancellationToken))
        {
            string keyName = scope.ServiceProvider.GetRequiredService<IOptions<CryptoOptions>>().Value.ApiKeyPrefix;
            FirstKeySource source = ResolveFirstKeySource(options, keyName);

            switch (source)
            {
                case FirstKeySource.None:
                    _logger.LogError(
                        "No tenant exists and no first owner key was supplied, so nothing was provisioned and "
                        + "nobody can sign in. Set Kyberware:Bootstrap:InitialApiKey to a key you generated "
                        + "(KYBERWARE_BOOTSTRAP_INITIAL_API_KEY with Docker Compose, secrets.bootstrapOwnerKey in the "
                        + "Helm chart), then " + RecreateAdvice);
                    break;

                case FirstKeySource.Malformed:
                    _logger.LogError(
                        "Kyberware:Bootstrap:InitialApiKey is not an API key this instance accepts: it must be "
                        + "'{KeyName}_', 8 characters from A-Z a-z 0-9, '_' and 43 more from A-Z a-z 0-9. "
                        + "Nothing was provisioned; fix the value, then " + RecreateAdvice,
                        keyName);
                    break;

                default:
                    await ProvisionAsync(scope.ServiceProvider, db, options, source, slug, cancellationToken);
                    break;
            }
        }
        else if (_unconfirmed is { } last)
        {
            await SettleAsync(db, options, last, cancellationToken);
        }

        await DiscoverOperatorAsync(db, slug, cancellationToken);
    }

    private static async Task<bool> AnyTenantAsync(KyberwareDbContext db, CancellationToken cancellationToken)
    {
        using (db.BeginCrossTenantScope("checking whether initial tenant bootstrap is needed"))
        {
            return await db.Tenants.AcrossTenants().AnyAsync(cancellationToken);
        }
    }

    /// <summary>Makes sure that PostgreSQL answers, that the tables exist, and that EF Core knows their types.</summary>
    /// <remarks>
    /// Not through EF Core: it writes two errors with a stack trace for each failure, and it repeats a connection that
    /// fails three times. A database that is not ready is normal here.
    /// </remarks>
    private static async Task CheckDatabaseAsync(KyberwareDbContext db, CancellationToken cancellationToken)
    {
        NpgsqlConnection connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync(cancellationToken);

        try
        {
            await using NpgsqlCommand command = connection.CreateCommand();
            command.CommandText = DatabaseWait.Question;

            // A migration that runs can hold the table, and the start-up must not wait for it.
            command.CommandTimeout = 5;
            _ = await command.ExecuteNonQueryAsync(cancellationToken);

            // Npgsql reads the types of the database when a pool opens its first connection, and then keeps them. The first
            // migration creates the type citext of the slugs and the hosts, and /readyz or a worker can open this pool
            // before it. Without this line, each statement with such a column fails until the next start.
            await connection.ReloadTypesAsync(cancellationToken);
        }
        finally
        {
            await connection.CloseAsync();
        }
    }

    /// <summary>Where the first owner key comes from, decided from configuration alone.</summary>
    /// <param name="options">Bootstrap configuration.</param>
    /// <param name="keyName">
    /// The name field an API key must carry to authenticate, <c>Kyberware:Crypto:ApiKeyPrefix</c>. A key with
    /// another name would be stored and then refused at sign-in, locking the operator out for good.
    /// </param>
    /// <returns>
    /// <see cref="FirstKeySource.Operator"/> for a key this instance would accept at sign-in,
    /// <see cref="FirstKeySource.Malformed"/> for any other non-blank value — a key the operator meant to
    /// supply is never silently replaced by a generated one — <see cref="FirstKeySource.Generated"/> when
    /// a generated key has a way out (an export file or the opted-in console), and
    /// <see cref="FirstKeySource.None"/> otherwise.
    /// </returns>
    internal static FirstKeySource ResolveFirstKeySource(BootstrapOptions options, string keyName)
    {
        ArgumentNullException.ThrowIfNull(options);

        string? preset = options.InitialApiKey?.Trim();

        if (!string.IsNullOrEmpty(preset))
        {
            // The name and the prefix are what authentication parses; the secret is held to the same
            // alphabet, because a character outside it may not survive an HTTP header on the way back.
            if (!KyberwareKeyCredentialReader.TryReadPrefix(preset, keyName, out _))
            {
                return FirstKeySource.Malformed;
            }

            ReadOnlySpan<char> secret = preset.AsSpan(preset.LastIndexOf(ApiKeyHasher.FieldSeparator) + 1);

            foreach (char c in secret)
            {
                if (!Base62.Alphabet.Contains(c, StringComparison.Ordinal))
                {
                    return FirstKeySource.Malformed;
                }
            }

            return FirstKeySource.Operator;
        }

        return !string.IsNullOrWhiteSpace(options.ExportKeyPath) || options.AllowConsoleSecretOutput
            ? FirstKeySource.Generated
            : FirstKeySource.None;
    }

    private async Task ProvisionAsync(
        IServiceProvider services,
        KyberwareDbContext db,
        BootstrapOptions options,
        FirstKeySource source,
        string slug,
        CancellationToken cancellationToken)
    {
        ApiKeyHasher hasher = services.GetRequiredService<ApiKeyHasher>();
        ControlPrivacyOptions privacy = services.GetRequiredService<IOptions<ControlPrivacyOptions>>().Value;

        Guid tenantId = _controlOptions.CurrentValue.InstanceTenantId is Guid configured && configured != Guid.Empty
            ? configured
            : Guid.NewGuid();

        Tenant tenant = new()
        {
            Id = tenantId,
            Slug = slug,
            Name = string.IsNullOrWhiteSpace(options.DefaultTenantName) ? "Default Tenant" : options.DefaultTenantName.Trim(),
            Status = "active",
            ConsentMode = privacy.ConsentMode,
        };

        string? presetToken = options.InitialApiKey?.Trim();
        string presetPrefix = string.Empty;
        bool hasPresetToken = source == FirstKeySource.Operator
            && ApiKeyHasher.TryReadPrefix(presetToken, out presetPrefix);

        // Each try hands out the same generated key: somebody can have read the file after the first one.
        ApiKeyCredential credential =
            hasPresetToken
                ? hasher.CreateWithToken(presetToken!, presetPrefix)
                : _unconfirmed is { IsSupplied: false } last ? last.Credential : hasher.Create();

        ApiKey apiKey = new()
        {
            TenantId = tenant.Id,
            Name = string.IsNullOrWhiteSpace(options.InitialKeyName) ? "root-bootstrap" : options.InitialKeyName.Trim(),
            Prefix = credential.Prefix,
            Hash = credential.Hash,
            Role = KyberwareRoles.Owner,
            Scopes = [],
        };

        // One replica at a time looks for a tenant and creates it, because the replicas can share the file of the key. Without
        // the lock, the one that loses in PostgreSQL has replaced the key of the other one in the file, and then deletes the
        // file. The lock ends with its transaction, thus after the commit of EF Core, or when this connection breaks.
        await using NpgsqlConnection gate =
            await services.GetRequiredService<NpgsqlDataSource>().OpenConnectionAsync(cancellationToken);
        await using NpgsqlTransaction turn = await gate.BeginTransactionAsync(cancellationToken);

        await using (NpgsqlCommand wait = new("SELECT pg_advisory_xact_lock($1)", gate, turn))
        {
            _ = wait.Parameters.Add(new NpgsqlParameter<long> { TypedValue = ProvisioningLock });
            _ = await wait.ExecuteNonQueryAsync(cancellationToken);
        }

        FirstTenant first = new(tenant.Id, tenant.Slug, credential, hasPresetToken, ExportedTo: null);

        if (await AnyTenantAsync(db, cancellationToken))
        {
            await SettleAsync(db, options, _unconfirmed ?? first, cancellationToken);
            return;
        }

        // A minted key is handed out BEFORE anything is stored. Committed first, a failed hand-out
        // would leave a tenant whose only key nobody holds, and no later start would provision again.
        if (!hasPresetToken && !string.IsNullOrWhiteSpace(options.ExportKeyPath))
        {
            try
            {
                await ExportKeyAsync(options.ExportKeyPath, credential.Token, cancellationToken);
                first = first with { ExportedTo = options.ExportKeyPath };
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                if (!options.AllowConsoleSecretOutput)
                {
                    _logger.LogError(
                        exception,
                        "Could not write the bootstrap key to {ExportPath}, and console secret output is disabled. "
                        + "Nothing was provisioned; fix the path or set Kyberware:Bootstrap:InitialApiKey, then "
                        + RecreateAdvice,
                        options.ExportKeyPath);
                    return;
                }

                // Development fallback: allow console emission only when explicitly opted into.
                _logger.LogError(
                    exception,
                    "Could not write the bootstrap key to {ExportPath}; printing it to standard output instead.",
                    options.ExportKeyPath);
            }
        }

        _unconfirmed = first;

        try
        {
            using (db.BeginCrossTenantScope("provisioning initial bootstrap tenant and owner API key"))
            {
                db.Tenants.Add(tenant);
                db.ApiKeys.Add(apiKey);
                await db.SaveChangesAsync(cancellationToken);
            }
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            db.ChangeTracker.Clear();
            await SettleAsync(db, options, first, cancellationToken);
            return;
        }

        Announce(options, first);
    }

    /// <summary>Finds out whose first tenant the database has: the one of this replica, or the one of another replica.</summary>
    /// <remarks>
    /// The connection can break after the commit and before its answer. EF Core then saves the same rows again, or the
    /// next try of the bootstrap finds them. The hash has a random salt, so it also differs between two replicas with the
    /// same supplied key.
    /// </remarks>
    private async Task SettleAsync(
        KyberwareDbContext db,
        BootstrapOptions options,
        FirstTenant first,
        CancellationToken cancellationToken)
    {
        bool stored;
        using (db.BeginCrossTenantScope("looking for the owner key that this replica stored"))
        {
            stored = await db.ApiKeys.AcrossTenants().AnyAsync(k => k.Hash == first.Credential.Hash, cancellationToken);
        }

        if (stored)
        {
            Announce(options, first);
            return;
        }

        // Another replica provisioned the instance. Nothing to print: its key is the key, and a file
        // holding this replica's key would hold one that does not exist.
        _unconfirmed = null;

        if (first.ExportedTo is { } path)
        {
            TryDeleteExportedKey(path, first.Credential.Token);
        }

        _logger.LogInformation("Another control-plane replica provisioned the instance; nothing to do.");
    }

    /// <summary>Says that the tenant exists and where its key is, and prints a key that has no other way out.</summary>
    private void Announce(BootstrapOptions options, FirstTenant first)
    {
        _unconfirmed = null;

        string destination = first.IsSupplied
            ? "supplied by the operator in Kyberware:Bootstrap:InitialApiKey"
            : first.ExportedTo is { } path
                ? "written to " + path
                : "printed once to standard output under '" + ConsoleMarker + "'";

        _logger.LogWarning(
            "Bootstrap provisioned tenant {TenantSlug} ({TenantId}) and owner key {KeyPrefix}. The secret was "
            + "{Destination}; it is not in this log. Revoke that key once a named owner key exists.",
            first.Slug,
            first.Id,
            first.Credential.Prefix,
            destination);

        // The operator already holds a supplied key, and an exported one is in its file: repeating
        // either anywhere would only add a copy.
        if (!first.IsSupplied && first.ExportedTo is null && options.AllowConsoleSecretOutput)
        {
            WriteKeyBlock(_console, first.Slug, first.Id, first.Credential.Token);
        }
    }

    /// <summary>
    /// Removes an exported key that turned out not to be the instance's key, leaving the file
    /// alone when another replica has already replaced it with the winning key.
    /// </summary>
    /// <param name="path">The export path.</param>
    /// <param name="expectedToken">The token this replica wrote.</param>
    private void TryDeleteExportedKey(string path, string expectedToken)
    {
        try
        {
            if (File.Exists(path) && string.Equals(File.ReadAllText(path).Trim(), expectedToken, StringComparison.Ordinal))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(
                exception,
                "Could not delete {ExportPath}, which holds a key that was never stored; delete it by hand.",
                path);
        }
    }

    private async Task DiscoverOperatorAsync(KyberwareDbContext db, string slug, CancellationToken cancellationToken)
    {
        if (_instanceOperator.IsConfigured)
        {
            return;
        }

        Guid? found;
        using (db.BeginCrossTenantScope("discovering the operator tenant provisioned by bootstrap"))
        {
            found = await db.Tenants.AcrossTenants()
                .Where(t => t.Slug == slug)
                .Select(t => (Guid?)t.Id)
                .FirstOrDefaultAsync(cancellationToken);
        }

        if (found is Guid operatorTenant)
        {
            _instanceOperator.Discovered(operatorTenant);

            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation(
                    "Operator tenant is {TenantSlug} ({TenantId}); its owners may manage tenants.",
                    slug,
                    operatorTenant);
            }
        }
        else
        {
            _logger.LogWarning(
                "No tenant with slug {TenantSlug} exists and Kyberware:Control:InstanceTenantId is not set, so no "
                + "tenant may manage other tenants. Set Kyberware:Control:InstanceTenantId to the operator tenant.",
                slug);
        }
    }

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException postgres
        && string.Equals(postgres.SqlState, UniqueViolation, StringComparison.Ordinal);

    private static bool IsTransient(Exception exception) =>
        FindObstacle(exception) is NpgsqlException { IsTransient: true } or TimeoutException;

    /// <summary>The obstacle in one line. Neither PostgreSQL nor Npgsql writes a password into it.</summary>
    private static string ReasonOf(Exception obstacle) => obstacle switch
    {
        PostgresException refusal => refusal.MessageText + " (" + refusal.SqlState + ")",
        { InnerException: { } cause } when cause.Message != obstacle.Message => obstacle.Message + " (" + cause.Message + ")",
        _ => obstacle.Message,
    };

    private TimeSpan ElapsedSince(long started) =>
        TimeSpan.FromSeconds(Math.Floor(_timeProvider.GetElapsedTime(started).TotalSeconds));

    private void LogWaiting(Exception obstacle) =>
        _logger.LogWarning(
            "The bootstrap waits for the database: {Reason}. The control plane tries again by itself until PostgreSQL "
            + "answers and the migration has ended. Restart it only after a change of its configuration.",
            ReasonOf(obstacle));

    private void LogFailure(Exception exception) =>
        _logger.LogError(
            exception,
            "The bootstrap ended with an error that a new try cannot solve. No tenant and no owner key were "
            + "provisioned, and the operator tenant is unknown until the next start. Correct the cause, then restart "
            + "kyberware-control.");

    /// <summary>The first tenant and its key, as one try wants to store them.</summary>
    /// <param name="Id">Identifier of the tenant.</param>
    /// <param name="Slug">Slug of the tenant.</param>
    /// <param name="Credential">The owner key, with the secret.</param>
    /// <param name="IsSupplied">Whether the operator supplied the key.</param>
    /// <param name="ExportedTo">The file with the generated key, or <see langword="null"/> when there is none.</param>
    private sealed record FirstTenant(Guid Id, string Slug, ApiKeyCredential Credential, bool IsSupplied, string? ExportedTo);
}
