using System.Globalization;

using Kyberware.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

namespace Kyberware.IntegrationTests.Migration;

/// <summary>
/// The first time <c>InitialSchema</c> meets a live PostgreSQL server.
/// </summary>
/// <remarks>
/// Most of this migration is scaffolded and would fail loudly if it were wrong. Four parts are not:
/// the <c>kyberware_uuidv7()</c> shim, the declaratively partitioned <c>click_events</c> table, the
/// pg_partman handover with its fallback, and the per-table autovacuum setting on <c>links</c>.
/// Those are hand written SQL that no compiler checks, and every one of them fails silently rather
/// than loudly — a partitioned table with no partitions rejects inserts, an unset autovacuum
/// threshold quietly costs the index-only scan the resolve latency budget depends on.
/// </remarks>
public sealed class InitialSchemaMigrationTests(KyberwareInfrastructureFixture infrastructure)
    : KyberwareIntegrationTest(infrastructure)
{
    /// <summary>
    /// Every table the product reads or writes, and therefore every table the migration owes.
    /// </summary>
    /// <remarks>
    /// <c>sdk_events</c> is on the list because <c>SdkEventBatchWriter</c> copies into it on the
    /// <c>POST /v1/events</c> path and <c>PostgresClickAnalyticsStore</c> reads it for the funnel and
    /// the time series. A table a shipped code path writes to has to exist
    /// after the schema migration; there is nowhere else for it to come from.
    /// </remarks>
    private static readonly string[] RequiredTables =
    [
        "tenants",
        "domains",
        "apps",
        "app_domains",
        "campaigns",
        "links",
        "link_versions",
        "api_keys",
        "sdk_keys",
        "webhook_subscriptions",
        "webhook_deliveries",
        "installs",
        "attributions",
        "claim_codes",
        "abuse_reports",
        "audit_log",
        "signing_keys",
        "domain_verifications",
        "slug_sequences",
        "idempotency_records",
        "click_events",
        "sdk_events",
    ];

    /// <summary>
    /// The tables of the analytics module. They stay after a rollback: up to <c>1.0.0-a3</c>, the control plane creates them
    /// itself, and they have the statistics of days whose events are deleted.
    /// </summary>
    private static readonly string[] AnalyticsTables =
    [
        "click_rollup_hourly",
        "click_rollup_daily",
        "install_rollup_hourly",
        "install_rollup_daily",
        "attribution_quality_daily",
        "analytics_rollup_state",
        "analytics_retention_runs",
    ];

    /// <summary>The columns <c>ix_links_resolve</c> must carry as included columns.</summary>
    private static readonly string[] ResolveIndexIncludedColumns =
    [
        "target_url",
        "deeplink_path",
        "routing_rules",
        "og_meta",
        "is_active",
        "starts_at",
        "expires_at",
        "quarantined_at",
        "tenant_id",
        // Beyond the base list: what DapperLinkStore's resolve statement additionally reads.
        "id",
        "utm",
        "title",
        "campaign_id",
        "expired_url",
    ];

    [RequiresDockerFact]
    public async Task Migration_AppliedToAnEmptyServer_CreatesEveryTableTheProductWritesTo()
    {
        List<string> missing = [];

        foreach (string table in (string[])[.. RequiredTables, .. AnalyticsTables])
        {
            if (!await Sql.RelationExistsAsync(Database.DataSource, table, Ct))
            {
                missing.Add(table);
            }
        }

        Assert.True(
            missing.Count == 0,
            "The migrations did not create every table the product reads and writes. "
            + "Missing: " + string.Join(", ", missing) + ". A table a shipped code path writes to "
            + "has to exist after the schema migration.");
    }

    [RequiresDockerFact]
    public async Task Migration_CreatesCitextExtension_AndUsesItForSlugAndHost()
    {
        Assert.True(
            await Sql.ScalarAsync<bool>(
                Database.DataSource,
                "SELECT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'citext')",
                cancellationToken: Ct),
            "citext is what makes slug and host comparisons case insensitive without a functional index.");

        Assert.Equal("citext", await ColumnTypeAsync("links", "slug"));
        Assert.Equal("citext", await ColumnTypeAsync("domains", "host"));
        Assert.Equal("citext", await ColumnTypeAsync("tenants", "slug"));
    }

    [RequiresDockerFact]
    public async Task Migration_KyberwareUuidV7_ReturnsVersionSevenIdentifiers()
    {
        // Character 15 of the canonical text form is the version nibble: 8-4-4-4-12 puts it at the
        // start of the third group.
        IReadOnlyList<string> versions = await Sql.StringsAsync(
            Database.DataSource,
            "SELECT substring(kyberware_uuidv7()::text from 15 for 1) FROM generate_series(1, 32)",
            cancellationToken: Ct);

        Assert.Equal(32, versions.Count);
        Assert.All(versions, version => Assert.Equal("7", version));
    }

    [RequiresDockerFact]
    public async Task Migration_KyberwareUuidV7_ProducesTimeOrderedIdentifiers()
    {
        // The whole reason for the shim: a time ordered key turns random B-tree page splits into
        // appends and makes the BRIN index on the event tables usable at all.
        IReadOnlyList<string> generated = await Sql.StringsAsync(
            Database.DataSource,
            """
            SELECT id::text
            FROM (
                SELECT kyberware_uuidv7() AS id, pg_sleep(0.01)
                FROM generate_series(1, 8)
            ) s
            """,
            cancellationToken: Ct);

        Assert.Equal(8, generated.Count);

        // The first twelve hex characters are the Unix millisecond timestamp, most significant
        // first, so lexicographic order over them is chronological order.
        List<string> timestamps = [.. generated.Select(id => id.Replace("-", string.Empty, StringComparison.Ordinal)[..12])];

        Assert.Equal(timestamps.Order(StringComparer.Ordinal), timestamps);
    }

    [RequiresDockerFact]
    public async Task Migration_ClickEvents_IsRangePartitionedByOccurredAt()
    {
        string? strategy = await Sql.ScalarAsync<string>(
            Database.DataSource,
            """
            SELECT pt.partstrat::text
            FROM pg_partitioned_table pt
            JOIN pg_class c ON c.oid = pt.partrelid
            WHERE c.relname = 'click_events'
            """,
            cancellationToken: Ct);

        Assert.Equal("r", strategy);

        string? key = await Sql.ScalarAsync<string>(
            Database.DataSource,
            "SELECT pg_get_partkeydef('click_events'::regclass)",
            cancellationToken: Ct);

        Assert.Equal("RANGE (occurred_at)", key);
    }

    [RequiresDockerFact]
    public async Task Migration_ClickEvents_HasPartitionsSoThatAnInsertSucceeds()
    {
        // A partitioned table with no partitions rejects every insert. pg_partman is not in a stock
        // image, so the migration's fallback maintenance function has to have run — this asserts it
        // did, by the only means that matters.
        long partitions = await Sql.ScalarAsync<long>(
            Database.DataSource,
            """
            SELECT count(*)
            FROM pg_inherits
            JOIN pg_class parent ON parent.oid = pg_inherits.inhparent
            WHERE parent.relname = 'click_events'
            """,
            cancellationToken: Ct);

        Assert.True(
            partitions > 0,
            "click_events has no partitions, so every click event insert would fail. The migration's "
            + "pg_partman handover is supposed to fall back to kyberware_click_events_maintain(7, 180).");

        Guid tenantId = await TestSeed.TenantAsync(Database, "partition-probe", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("partition"), cancellationToken: Ct);
        long linkId = await TestSeed.LinkAsync(Database, tenantId, domainId, "probe", "https://example.test/", cancellationToken: Ct);

        // The server's clock, not the test process's: the partitions were created by the migration
        // against the server's idea of today, and on a machine whose clock differs by a day the
        // insert would land in the default partition and prove nothing.
        DateTime serverNow = await Sql.ScalarAsync<DateTime>(
            Database.DataSource,
            "SELECT (now() AT TIME ZONE 'UTC')",
            cancellationToken: Ct);

        await TestSeed.ClickEventAsync(
            Database,
            tenantId,
            linkId,
            "probe-click",
            new DateTimeOffset(serverNow, TimeSpan.Zero),
            cancellationToken: Ct);

        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM click_events WHERE click_id = $1",
                ["probe-click"],
                Ct));
    }

    [RequiresDockerFact]
    public async Task Migration_SdkEvents_IsPartitionedLikeTheClickStreamAndAcceptsAnInsert()
    {
        // The SDK event stream is easy to overlook next to the click stream, but the batch writer
        // copies into it and the funnel queries join it, so it has to exist with the writer's column
        // list, be range partitioned the same way and — the part that bites — actually have partitions.
        string? key = await Sql.ScalarAsync<string>(
            Database.DataSource,
            "SELECT pg_get_partkeydef('sdk_events'::regclass)",
            cancellationToken: Ct);

        Assert.Equal("RANGE (occurred_at)", key);

        long partitions = await Sql.ScalarAsync<long>(
            Database.DataSource,
            """
            SELECT count(*)
            FROM pg_inherits
            JOIN pg_class parent ON parent.oid = pg_inherits.inhparent
            WHERE parent.relname = 'sdk_events'
            """,
            cancellationToken: Ct);

        Assert.True(
            partitions > 0,
            "sdk_events has no partitions, so every SDK event insert would fail. The migration's "
            + "pg_partman handover is supposed to fall back to kyberware_sdk_events_maintain(7, 180).");

        Guid tenantId = await TestSeed.TenantAsync(Database, "sdk-partition-probe", cancellationToken: Ct);

        // The writer's column list, verbatim (SdkEventBatchWriter): a rename on either side has to
        // fail here rather than as a 500 on POST /v1/events.
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            INSERT INTO sdk_events (occurred_at, tenant_id, app_id, install_id, event_type, event_name,
                                    url, event_value, currency, link_id, click_id, properties)
            VALUES (now(), $1, $2, 'install-probe', 'conversion', 'purchase',
                    NULL, 12.5000, 'EUR', NULL, NULL, '{}'::jsonb)
            """,
            [tenantId, Guid.CreateVersion7()],
            Ct);

        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM sdk_events WHERE tenant_id = $1 AND event_type = 'conversion'",
                [tenantId],
                Ct));
    }

    [RequiresDockerFact]
    public async Task PartitionMaintenance_AdoptsADayWhoseRowsLandedInTheDefaultPartition()
    {
        // A day that arrives before its partition exists goes to the default partition, and
        // PostgreSQL then refuses to create that day's partition while the rows sit there. The
        // maintenance function has to move them, or it wedges on that day forever and every
        // later day joins it in the default partition, out of reach of retention.
        Guid tenantId = await TestSeed.TenantAsync(Database, "partition-adopt", cancellationToken: Ct);

        string stranded = (await Sql.ScalarAsync<string>(
            Database.DataSource,
            "SELECT to_char((now() AT TIME ZONE 'UTC')::date + 30, 'YYYYMMDD')",
            cancellationToken: Ct))!;

        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            INSERT INTO sdk_events (occurred_at, tenant_id, app_id, install_id, event_type, properties)
            VALUES ((to_date($2, 'YYYYMMDD')::timestamp AT TIME ZONE 'UTC') + interval '12 hours',
                    $1, $3, 'install-adopt', 'session', '{}'::jsonb)
            """,
            [tenantId, stranded, Guid.CreateVersion7()],
            Ct);

        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM sdk_events_default", cancellationToken: Ct));

        // As the daily job of an operator. Without a retention, a call moves the rows of one day only.
        int created = await Sql.ScalarAsync<int>(
            Database.DataSource,
            "SELECT kyberware_sdk_events_maintain(40, 180)",
            cancellationToken: Ct);

        Assert.True(created > 0, "the maintenance function created no partition");
        Assert.True(
            await Sql.RelationExistsAsync(Database.DataSource, "sdk_events_p" + stranded, Ct),
            "the stranded day's partition was not created");
        Assert.Equal(
            0L,
            await Sql.ScalarAsync<long>(Database.DataSource, "SELECT count(*) FROM sdk_events_default", cancellationToken: Ct));
        Assert.Equal(
            1L,
            await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM sdk_events WHERE tenant_id = $1 AND install_id = 'install-adopt'",
                [tenantId],
                Ct));

        // Idempotent: a second run has nothing to do and nothing to complain about.
        Assert.Equal(
            0,
            await Sql.ScalarAsync<int>(Database.DataSource, "SELECT kyberware_sdk_events_maintain(40, 180)", cancellationToken: Ct));
    }

    [RequiresDockerFact]
    public async Task Migration_ClickEvents_HasTheBrinAndBtreeIndexes()
    {
        IReadOnlyList<string> definitions = await Sql.StringsAsync(
            Database.DataSource,
            """
            SELECT indexdef
            FROM pg_indexes
            WHERE schemaname = 'public' AND tablename = 'click_events'
            ORDER BY indexname
            """,
            cancellationToken: Ct);

        string all = string.Join("\n", definitions);

        Assert.Contains("USING brin (occurred_at)", all, StringComparison.Ordinal);
        Assert.Contains("ix_click_events_clickid", all, StringComparison.Ordinal);
        Assert.Contains("ix_click_events_link", all, StringComparison.Ordinal);
    }

    [RequiresDockerFact]
    public async Task Migration_LinksAutovacuum_IsTunedSoTheVisibilityMapStaysFresh()
    {
        IReadOnlyList<string> options = await Sql.StringsAsync(
            Database.DataSource,
            """
            SELECT unnest(reloptions)
            FROM pg_class
            WHERE relname = 'links' AND relkind = 'r'
            """,
            cancellationToken: Ct);

        Assert.Contains("autovacuum_vacuum_scale_factor=0.02", options, StringComparer.Ordinal);
    }

    [RequiresDockerFact]
    public async Task Migration_LinksResolveIndex_IncludesEveryRequiredColumn()
    {
        string? definition = await Sql.ScalarAsync<string>(
            Database.DataSource,
            "SELECT indexdef FROM pg_indexes WHERE schemaname = 'public' AND indexname = 'ix_links_resolve'",
            cancellationToken: Ct);

        Assert.NotNull(definition);
        Assert.Contains("(domain_id, slug)", definition, StringComparison.Ordinal);

        foreach (string column in ResolveIndexIncludedColumns)
        {
            Assert.Contains(column, definition, StringComparison.Ordinal);
        }
    }

    [RequiresDockerFact]
    public async Task Migration_UniqueIndexes_AreCreatedWithTheirPartialFilters()
    {
        string? attributionsByClick = await Sql.ScalarAsync<string>(
            Database.DataSource,
            "SELECT indexdef FROM pg_indexes WHERE indexname = 'uq_attributions_click'",
            cancellationToken: Ct);

        Assert.NotNull(attributionsByClick);
        Assert.Contains("UNIQUE", attributionsByClick, StringComparison.Ordinal);
        Assert.Contains("WHERE (click_id IS NOT NULL)", attributionsByClick, StringComparison.Ordinal);

        string? attributionsByInstall = await Sql.ScalarAsync<string>(
            Database.DataSource,
            "SELECT indexdef FROM pg_indexes WHERE indexname = 'uq_attributions_install'",
            cancellationToken: Ct);

        Assert.NotNull(attributionsByInstall);
        Assert.Contains("UNIQUE", attributionsByInstall, StringComparison.Ordinal);
    }

    [RequiresDockerFact]
    public async Task Migration_AbuseReports_HasTheIndexForTheListOfOneTenant()
    {
        // The queue of the operator has an index by status. Without this one, the list of each tenant reads the whole table.
        string? definition = await Sql.ScalarAsync<string>(
            Database.DataSource,
            "SELECT indexdef FROM pg_indexes WHERE schemaname = 'public' AND indexname = 'ix_abuse_reports_tenant_created'",
            cancellationToken: Ct);

        Assert.EndsWith("ON public.abuse_reports USING btree (tenant_id, created_at)", definition, StringComparison.Ordinal);
    }

    [RequiresDockerFact]
    public async Task Migration_RolledBack_RemovesEveryObjectItCreated()
    {
        // Migrations are tested including the rollback. A Down that
        // leaves the partitioned table or the identifier function behind makes the next Up fail on
        // a database an operator has already rolled back once.
        await using ControlPlaneScope scope = ControlPlaneScope.OpenAsOwner(Database);

        IMigrator migrator = scope.Db.GetInfrastructure().GetRequiredService<IMigrator>();

        await migrator.MigrateAsync(Microsoft.EntityFrameworkCore.Migrations.Migration.InitialDatabase, Ct);

        foreach (string table in RequiredTables)
        {
            Assert.False(
                await Sql.RelationExistsAsync(Database.DataSource, table, Ct),
                string.Create(CultureInfo.InvariantCulture, $"Table {table} survived the rollback."));
        }

        Assert.False(
            await Sql.ScalarAsync<bool>(
                Database.DataSource,
                "SELECT EXISTS (SELECT 1 FROM pg_proc WHERE proname = 'kyberware_uuidv7')",
                cancellationToken: Ct),
            "kyberware_uuidv7() survived the rollback, so a second Up would fail on CREATE OR REPLACE of a "
            + "function whose dependent defaults are gone.");

        Assert.False(
            await Sql.ScalarAsync<bool>(
                Database.DataSource,
                "SELECT EXISTS (SELECT 1 FROM pg_proc WHERE proname = 'kyberware_click_events_maintain')",
                cancellationToken: Ct),
            "kyberware_click_events_maintain() survived the rollback.");

        foreach (string table in AnalyticsTables)
        {
            Assert.True(await Sql.RelationExistsAsync(Database.DataSource, table, Ct), "The rollback dropped " + table);
        }

        await migrator.MigrateAsync(cancellationToken: Ct);
        Assert.True(await Sql.RelationExistsAsync(Database.DataSource, "links", Ct));
    }

    [RequiresDockerFact]
    public async Task Migration_OfTheFirstClickMark_GoesDownAndUp_WithoutLosingADomain()
    {
        const string before = "20261115134631_AddDomainOwnershipAndLoginHints";
        Guid tenantId = await TestSeed.TenantAsync(Database, "first-click-mark", cancellationToken: Ct);
        Guid domainId = await TestSeed.DomainAsync(Database, tenantId, TestSeed.UniqueHost("first-click-mark"), cancellationToken: Ct);
        await using ControlPlaneScope scope = ControlPlaneScope.OpenAsOwner(Database);
        IMigrator migrator = scope.Db.GetInfrastructure().GetRequiredService<IMigrator>();

        // Up to 1.0.0-a3, the control plane creates the table of the watermarks when it starts. Here it never started.
        _ = await Sql.ExecuteAsync(Database.DataSource, "DROP TABLE analytics_rollup_state", cancellationToken: Ct);
        await migrator.MigrateAsync(before, Ct);
        Assert.Null(await ColumnTypeAsync("domains", "first_click_at"));
        await migrator.MigrateAsync(cancellationToken: Ct);
        Assert.Equal("timestamp with time zone", await ColumnTypeAsync("domains", "first_click_at"));

        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            INSERT INTO analytics_rollup_state (name, covered_through, updated_at)
            VALUES ('click_rollup_hourly', now(), now()), ('domain_first_click', now(), now())
            """,
            cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(Database.DataSource, "UPDATE domains SET first_click_at = now()", cancellationToken: Ct);

        await migrator.MigrateAsync(before, Ct);

        // Without its watermark, the marks are computed again after the next upgrade. The reports keep theirs.
        Assert.Equal(
            ["click_rollup_hourly"],
            await Sql.StringsAsync(Database.DataSource, "SELECT name FROM analytics_rollup_state", cancellationToken: Ct));

        await migrator.MigrateAsync(cancellationToken: Ct);

        Assert.Equal(
            [domainId.ToString()],
            await Sql.StringsAsync(Database.DataSource, "SELECT id::text FROM domains WHERE first_click_at IS NULL", cancellationToken: Ct));
    }

    /// <summary>
    /// The edge node of the previous release can serve while the migration runs. Each lookup that is not in a cache reads
    /// <c>domains</c>, and it waits behind an <c>ALTER TABLE</c> that waits for another transaction.
    /// </summary>
    [RequiresDockerFact]
    public async Task Migration_OfTheFirstClickMark_GivesUpBeforeAShortLinkDoes()
    {
        await using ControlPlaneScope scope = ControlPlaneScope.OpenAsOwner(Database);
        await scope.Db.GetInfrastructure().GetRequiredService<IMigrator>()
            .MigrateAsync("20261115134631_AddDomainOwnershipAndLoginHints", Ct);

        await using NpgsqlConnection reader = await Database.OpenAsync(Ct);
        await using NpgsqlTransaction open = await reader.BeginTransactionAsync(Ct);
        await using (NpgsqlCommand read = new("SELECT count(*) FROM domains", reader, open))
        {
            _ = await read.ExecuteScalarAsync(Ct);
        }

        await using KyberwareDbContext bundle = OpenAsTheBundle();
        Task migration = bundle.Database.MigrateAsync(Ct);
        await Eventually.TrueAsync(
            async () => await Sql.ScalarAsync<long>(
                Database.DataSource,
                "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'",
                cancellationToken: Ct) == 1,
            "the migration to wait for the open transaction",
            Ct);

        // The edge node ends a lookup after 5 seconds, and the visitor gets a 503.
        await using NpgsqlCommand lookup = Database.DataSource.CreateCommand("SELECT count(*) FROM domains");
        lookup.CommandTimeout = 5;
        Assert.Equal(0L, await lookup.ExecuteScalarAsync(Ct));

        PostgresException refusal = await Assert.ThrowsAsync<PostgresException>(() => migration);
        Assert.Equal(PostgresErrorCodes.LockNotAvailable, refusal.SqlState);
        Assert.Null(await ColumnTypeAsync("domains", "first_click_at"));

        // Nothing is left behind, so the next run applies it.
        await open.CommitAsync(Ct);
        await bundle.Database.MigrateAsync(Ct);
        Assert.Equal("timestamp with time zone", await ColumnTypeAsync("domains", "first_click_at"));
    }

    /// <summary>Opens the context that the migration bundle uses, with its settings.</summary>
    private KyberwareDbContext OpenAsTheBundle() =>
        KyberwareDesignTimeDbContextFactory.CreateDbContext(Database.ConnectionString, null, null, TextWriter.Null);

    /// <summary>Reads the PostgreSQL type of one column.</summary>
    private async Task<string?> ColumnTypeAsync(string table, string column) =>
        await Sql.ScalarAsync<string>(
            Database.DataSource,
            """
            SELECT format_type(a.atttypid, a.atttypmod)
            FROM pg_attribute a
            JOIN pg_class c ON c.oid = a.attrelid
            JOIN pg_namespace n ON n.oid = c.relnamespace
            WHERE n.nspname = 'public' AND c.relname = $1 AND a.attname = $2
            """,
            [table, column],
            Ct);
}
