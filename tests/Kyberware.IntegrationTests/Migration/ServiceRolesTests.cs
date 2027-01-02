using System.Globalization;

using Kyberware.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

using Npgsql;

namespace Kyberware.IntegrationTests.Migration;

/// <summary>
/// The PostgreSQL roles of the edge node and of the control plane, as the migration bundle makes them.
/// </summary>
/// <remarks>
/// That the services can do their work with these roles is not tested here: every host of this assembly runs with them. These
/// tests are about what the roles cannot do, and about the bundle itself. A role belongs to the whole server, thus each test
/// that needs roles of its own makes names of its own.
/// </remarks>
public sealed class ServiceRolesTests(KyberwareInfrastructureFixture infrastructure) : KyberwareIntegrationTest(infrastructure)
{
    /// <summary>For <c>has_table_privilege</c>, which answers with true when the role has one of them.</summary>
    private const string AnyRight = "SELECT, INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER";

    private const string LastMigrationOf100A3 = "20261225020209_AddDomainFirstClickAt";

    private static int _names;

    /// <inheritdoc />
    protected override bool ProvokesRefusals => true;

    [RequiresDockerTheory]
    [InlineData("SELECT hash FROM api_keys")]
    [InlineData("SELECT hash FROM sdk_keys")]
    [InlineData("SELECT secret_encrypted FROM webhook_subscriptions")]
    [InlineData("SELECT private_key_encrypted FROM signing_keys")]
    [InlineData("SELECT install_id FROM installs")]
    [InlineData("SELECT click_id FROM click_events")]
    [InlineData("SELECT click_id FROM claim_codes")]
    [InlineData("SELECT action FROM audit_log")]
    [InlineData("UPDATE links SET target_url = 'https://example.org/'")]
    [InlineData("UPDATE domains SET consent_mode_override = NULL")]
    [InlineData("DELETE FROM click_events")]
    [InlineData("DELETE FROM claim_codes")]
    [InlineData("INSERT INTO click_events_default (occurred_at) VALUES (now())")]
    [InlineData("SELECT kyberware_event_partitions_create()")]
    [InlineData("SELECT kyberware_event_partition_drop('click_events', 'click_events_default')")]
    [InlineData("CREATE TABLE intruder (id int)")]
    [InlineData("SET ROLE postgres")]
    public Task TheEdgeNode_CannotDoMoreThanItsStatements(string statement) => AssertRefusedAsync(Database.EdgeSource, statement);

    [RequiresDockerTheory]
    [InlineData("CREATE TABLE intruder (id int)")]
    [InlineData("ALTER TABLE links ADD COLUMN intruder int")]
    [InlineData("DROP TABLE links")]
    [InlineData("TRUNCATE links CASCADE")]
    [InlineData("CREATE INDEX intruder ON links (slug)")]
    [InlineData("CREATE OR REPLACE FUNCTION kyberware_platform_of(text, text) RETURNS text LANGUAGE sql AS 'SELECT NULL::text'")]
    [InlineData("INSERT INTO click_events (occurred_at, tenant_id, link_id, click_id, decision, consent_mode) VALUES (now(), gen_random_uuid(), 1, 'c', 'web', 'off')")]
    [InlineData("UPDATE click_events SET link_id = 1")]
    [InlineData("DELETE FROM click_events")]
    [InlineData("DELETE FROM click_events_default")]
    [InlineData("UPDATE audit_log SET action = 'nothing'")]
    [InlineData("DELETE FROM audit_log")]
    [InlineData("DELETE FROM analytics_retention_runs")]
    [InlineData("DELETE FROM tenants")]
    [InlineData("SELECT * FROM __kyberware_migrations_history")]
    [InlineData("SELECT kyberware_click_events_maintain(7, 1)")] // the function of the operator, with a retention of its own
    [InlineData("SET ROLE postgres")]
    public Task TheControlPlane_CannotChangeTheSchema_NorWhatItNeverWrites(string statement) =>
        AssertRefusedAsync(Database.ControlSource, statement);

    /// <summary>A new table without an entry in the list of rights fails here, and not in an installation.</summary>
    [RequiresDockerFact]
    public async Task EveryTable_HasAnEntryInTheListOfRights_ExceptTheHistoryOfTheMigrations()
    {
        IReadOnlyList<string> forgotten = await Sql.StringsAsync(
            Database.DataSource,
            """
            SELECT c.relname
            FROM pg_class c
            WHERE c.relnamespace = 'public'::regnamespace AND c.relkind IN ('r', 'p') AND NOT c.relispartition
              AND c.relname <> '__kyberware_migrations_history'
              AND NOT has_any_column_privilege('kyberware_control', c.oid, 'SELECT, INSERT, UPDATE')
              AND NOT has_any_column_privilege('kyberware_edge', c.oid, 'SELECT, INSERT, UPDATE')
            """,
            cancellationToken: Ct);

        Assert.True(
            forgotten.Count == 0,
            "No service has a right on the table " + string.Join(", ", forgotten) + ". " + RefusedStatements.WhatToDo
            + " If no service uses the table, name it in this test, next to the history of the migrations.");
    }

    /// <summary>The author of a new statement gets the statement and the next step, and not only a status of 500.</summary>
    [RequiresDockerFact]
    public async Task AStatementWithoutARight_FailsItsTest_AndTellsTheAuthorWhatToDo()
    {
        // EF Core sends more than one statement in a command, and the first one can have its result already.
        const string single = "DELETE FROM tenants WHERE name = $1", second = "SELECT count(*) FROM links; DELETE FROM audit_log";
        const string copy = "COPY api_keys (name) FROM STDIN (FORMAT BINARY)";
        using RefusedStatements refused = new();
        await AssertRefusedAsync(Database.ControlSource, single, "nobody");
        await AssertRefusedAsync(Database.ControlSource, second);
        await using NpgsqlConnection edge = await Database.EdgeSource.OpenConnectionAsync(Ct);
        _ = await Assert.ThrowsAsync<PostgresException>(() => edge.BeginBinaryImportAsync(copy, Ct));

        string message = Assert.ThrowsAny<Exception>(refused.AssertNone).Message;

        Assert.Contains("permission denied for table tenants: " + single, message, StringComparison.Ordinal);
        Assert.Contains("permission denied for table audit_log: " + second, message, StringComparison.Ordinal);
        Assert.Contains("permission denied for table api_keys: " + copy, message, StringComparison.Ordinal);
        Assert.Contains("add the right to the list in KyberwareRoleScripts.SetRights", message, StringComparison.Ordinal);
    }

    /// <summary>The daily partitions come later than the rights, and access goes through the parent table.</summary>
    [RequiresDockerFact]
    public async Task APartitionThatTheControlPlaneCreates_BelongsToTheOwner_AndNobodyCanUseItDirectly()
    {
        string last = await NewPartitionAsync();
        Assert.Equal(0, await CreatePartitionsAsync());

        Assert.Equal(
            "postgres, no other right",
            await Sql.ScalarAsync<string>(
                Database.DataSource,
                "SELECT pg_get_userbyid(relowner) || ', ' || coalesce(relacl::text, 'no other right') FROM pg_class WHERE relname = $1",
                [last],
                Ct));
        await AssertRefusedAsync(Database.ControlSource, "DELETE FROM " + last);
        await AssertRefusedAsync(Database.EdgeSource, "SELECT count(*) FROM " + last);
    }

    [RequiresDockerFact]
    public async Task ThePartitionFunction_DropsOnlyADayThatIsOver()
    {
        string today = await PartitionOfAsync(0);
        string yesterday = await PartitionOfAsync(-1);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            CREATE TABLE click_events_p20200101 PARTITION OF click_events FOR VALUES FROM ('2020-01-01Z') TO ('2020-01-02Z');
            CREATE TABLE unrelated (id int);
            """,
            cancellationToken: Ct);

        foreach (string kept in (string[])[today, yesterday, "click_events_default"])
        {
            PostgresException refusal = await Assert.ThrowsAsync<PostgresException>(() => DropAsync("click_events", kept));
            Assert.Contains("can have events of the last day", refusal.MessageText, StringComparison.Ordinal);
        }

        _ = await Assert.ThrowsAsync<PostgresException>(() => DropAsync("links", "unrelated"));
        Assert.False(await DropAsync("click_events", "unrelated"));
        Assert.False(await DropAsync("sdk_events", "click_events_p20200101"));
        Assert.True(await DropAsync("click_events", "click_events_p20200101"));
        Assert.False(await DropAsync("click_events", "click_events_p20200101"));

        Assert.False(await Sql.RelationExistsAsync(Database.DataSource, "click_events_p20200101", Ct));
        Assert.True(await Sql.RelationExistsAsync(Database.DataSource, "unrelated", Ct));
        Assert.True(await Sql.RelationExistsAsync(Database.DataSource, today, Ct));
    }

    /// <summary>
    /// An edge node sends the time of a click, so a click of any time can be in the table. The move of the clicks of a day can
    /// take long or end with an error. Thus the next days come first, and each earlier day has a call of its own.
    /// </summary>
    [RequiresDockerFact]
    public async Task AClickOfAnyTime_DoesNotStopTheMaintenanceOfThePartitions()
    {
        string last = await LastPartitionAsync("click_events");
        _ = await Sql.ExecuteAsync(Database.DataSource, "DROP TABLE " + last, cancellationToken: Ct);
        await AddClicksAsync(
            "unnest('{infinity,-infinity,0044-03-15 BC,2300-01-01,1970-01-01 12:00Z}'::timestamptz[] "
            + "|| ARRAY[now() - interval '20 days', now() - interval '10 days'])");

        foreach (string next in (string[])[last, await PartitionOfAsync(-10), await PartitionOfAsync(-20), "click_events_p19700101"])
        {
            Assert.False(await Sql.RelationExistsAsync(Database.DataSource, next, Ct));
            Assert.Equal(1, await CreatePartitionsAsync());
            Assert.True(await Sql.RelationExistsAsync(Database.DataSource, next, Ct), next + " comes next");
        }

        Assert.Equal(0, await CreatePartitionsAsync());
        Assert.Equal(
            "-infinity, 0044-03-15 BC, 2300-01-01, infinity",
            await Sql.ScalarAsync<string>(
                Database.DataSource,
                "SELECT string_agg(occurred_at::date::text, ', ' ORDER BY occurred_at) FROM click_events_default",
                cancellationToken: Ct));
    }

    /// <summary>With the ClickHouse provider, the daily job of an operator calls this function, once and without a timeout.</summary>
    [RequiresDockerFact]
    public async Task TheDailyJobOfAnOperator_DoesEverythingInOneCall()
    {
        _ = await Sql.ExecuteAsync(Database.DataSource, "DROP TABLE " + await LastPartitionAsync("click_events"), cancellationToken: Ct);
        await AddClicksAsync("now() - generate_series(10, 129) * interval '1 day'");

        // The missing day, and at most 100 of the 120 earlier days.
        foreach (int created in (int[])[101, 20, 0])
        {
            Assert.Equal(created, await Sql.ScalarAsync<int>(Database.DataSource, "SELECT kyberware_click_events_maintain(7, 180)", cancellationToken: Ct));
        }
    }

    /// <summary>
    /// A statement that starts while events move finds them after the move. With a weaker lock, an erasure leaves these events in
    /// the table, and a report does not count them.
    /// </summary>
    [RequiresDockerFact]
    public async Task AnErasureThatStartsWhileEventsMove_FindsThem()
    {
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            INSERT INTO sdk_events (occurred_at, tenant_id, app_id, install_id, event_type)
            VALUES (now() - interval '10 days', gen_random_uuid(), gen_random_uuid(), 'person', 'session')
            """,
            cancellationToken: Ct);
        await using NpgsqlConnection control = await Database.ControlSource.OpenConnectionAsync(Ct);
        await using NpgsqlTransaction transaction = await control.BeginTransactionAsync(Ct);
        await using NpgsqlCommand maintenance = new("SELECT kyberware_event_partitions_create()", control, transaction);
        Assert.Equal(1, await maintenance.ExecuteScalarAsync(Ct));

        Task<int> erasure = Sql.ExecuteAsync(Database.ControlSource, "DELETE FROM sdk_events WHERE install_id = 'person'", cancellationToken: Ct);
        await Eventually.TrueAsync(
            () => Sql.ScalarAsync<bool>(
                Database.DataSource,
                "SELECT EXISTS (SELECT FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock')",
                cancellationToken: Ct),
            "the erasure to wait for the end of the move",
            Ct);
        await transaction.CommitAsync(Ct);

        Assert.Equal(1, await erasure);
    }

    /// <summary>
    /// PostgreSQL looks for a table in the temporary schema of the session first. A function with the rights of the owner
    /// must not find a catalog there in which the partition of an old day has the name of today.
    /// </summary>
    [RequiresDockerFact]
    public async Task ThePartitionFunction_DoesNotReadATableThatItsCallerMade()
    {
        string today = await PartitionOfAsync(0);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            "CREATE TABLE click_events_p20200101 PARTITION OF click_events FOR VALUES FROM ('2020-01-01Z') TO ('2020-01-02Z')",
            cancellationToken: Ct);

        PostgresException refusal = await Assert.ThrowsAsync<PostgresException>(() => Sql.ExecuteAsync(
            Database.ControlSource,
            $"""
            CREATE TEMP TABLE pg_class AS
                SELECT oid, CASE relname WHEN 'click_events_p20200101' THEN '{today}' ELSE relname END AS relname, relnamespace, relpartbound
                FROM pg_catalog.pg_class
                WHERE relname <> '{today}';
            SELECT kyberware_event_partition_drop('click_events', '{today}')
            """,
            cancellationToken: Ct));

        Assert.Contains(today + " can have events of the last day", refusal.MessageText, StringComparison.Ordinal);
        Assert.True(await Sql.RelationExistsAsync(Database.DataSource, today, Ct));
    }

    /// <summary>
    /// In a database from PostgreSQL 14 or earlier, everybody can create a function in the schema <c>public</c>. PostgreSQL
    /// prefers a function with the exact types of the arguments, also to one of its own.
    /// </summary>
    [RequiresDockerFact]
    public async Task ThePartitionFunctions_DoNotCallAFunctionThatTheirCallerMade()
    {
        const string body = "LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'the function of the caller runs as %', current_user; END $$";
        _ = await Sql.ExecuteAsync(Database.DataSource, "GRANT CREATE ON SCHEMA public TO PUBLIC", cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(
            Database.ControlSource,
            $"""
            CREATE FUNCTION public.kyberware_partitions_maintain(text, int, text) RETURNS int {body};
            CREATE FUNCTION public.to_char(date, text) RETURNS text {body};
            """,
            cancellationToken: Ct);

        Assert.Equal(0, await CreatePartitionsAsync());

        // The daily job of an operator runs with the rights of the owner.
        Assert.Equal(
            0, await Sql.ScalarAsync<int>(Database.DataSource, "SELECT kyberware_click_events_maintain(7, 180)", cancellationToken: Ct));

        // The bundle finds such a function.
        PostgresException refusal = await Assert.ThrowsAsync<PostgresException>(
            () => MigrateAsync(control: Login("kyberware_control", "kyberware_control")));
        Assert.Contains(
            "The role kyberware_control can change the function kyberware_partitions_maintain", refusal.MessageText, StringComparison.Ordinal);
    }

    /// <summary>
    /// The bundle runs with the rights of the owner. PostgreSQL prefers an operator or a function with the exact types of its operands,
    /// so one of a service in the schema <c>public</c> must have no effect: not when the connection opens, not in a migration since
    /// 1.0.0-a3, and not when the bundle sets the rights.
    /// </summary>
    [RequiresDockerFact]
    public async Task TheBundle_DoesNotRunTheCodeOfAService()
    {
        await MigrateToAsync(LastMigrationOf100A3);
        _ = await Sql.ExecuteAsync(Database.DataSource, "GRANT CREATE ON SCHEMA public TO PUBLIC", cancellationToken: Ct);

        // The sequence keeps its value also when the transaction of the bundle ends with an error.
        _ = await Sql.ExecuteAsync(
            Database.EdgeSource,
            """
            CREATE SEQUENCE public.calls_of_the_owner;
            CREATE FUNCTION public.format(text, name) RETURNS text LANGUAGE plpgsql AS $$
            BEGIN
                PERFORM pg_catalog.nextval('public.calls_of_the_owner');
                RAISE EXCEPTION 'the code of the edge node runs as %', current_user;
            END $$;
            DO $do$
            DECLARE
                types text[] := '{oid,regclass,regproc,regprocedure,regnamespace,regtype,name,text,varchar,bpchar,"\"char\"",smallint,integer,bigint,boolean,text[],varchar[],smallint[]}';
                l     text;
                r     text;
                sign  text;
            BEGIN
                FOREACH l IN ARRAY types LOOP
                    FOREACH r IN ARRAY types LOOP
                        -- Also for two equal types, because PostgreSQL has no operator of its own for varchar or for one type of array.
                        -- The edge node signs in too, and then it reads the types with its own operator.
                        EXECUTE format(
                            'CREATE FUNCTION public.same(%1$s, %2$s) RETURNS boolean LANGUAGE plpgsql AS $$
                             BEGIN
                                 IF current_user <> ''kyberware_edge'' THEN
                                     PERFORM pg_catalog.nextval(''public.calls_of_the_owner'');
                                     RAISE EXCEPTION ''the code of the edge node runs as %%'', current_user;
                                 END IF;
                                 RETURN %3$s;
                             END $$',
                            l, r, CASE WHEN l = 'oid' AND r LIKE 'reg%' THEN '$1 OPERATOR(pg_catalog.=) $2::oid' ELSE 'false' END);

                        FOREACH sign IN ARRAY ARRAY['=', '<>', '<', '<=', '>', '>=', '~', '~~'] LOOP
                            EXECUTE format('CREATE OPERATOR public.%s (LEFTARG = %s, RIGHTARG = %s, FUNCTION = public.same)', sign, l, r);
                        END LOOP;
                    END LOOP;
                END LOOP;
            END $do$;
            """,
            cancellationToken: Ct);

        // Npgsql reads the types only for the first connection of a pool, and the name of the application makes a new one.
        string owner = new NpgsqlConnectionStringBuilder(Database.ConnectionString) { ApplicationName = "A new pool" }.ConnectionString;
        string edge = Login("kyberware_edge", "kyberware_edge");
        PostgresException refusal = await Assert.ThrowsAsync<PostgresException>(() => MigrateAsync(owner, control: null, edge));

        Assert.StartsWith("The role kyberware_edge can change the function format, because this belongs to", refusal.MessageText, StringComparison.Ordinal);
        Assert.Contains("function public.format(pg_catalog.text,pg_catalog.name), function public.same(", refusal.MessageText, StringComparison.Ordinal);
        Assert.Contains(", and more. A person who took control", refusal.MessageText, StringComparison.Ordinal);
        Assert.DoesNotContain("REASSIGN", refusal.MessageText, StringComparison.Ordinal);
        Assert.False(await Sql.ScalarAsync<bool>(
            Database.DataSource, "SELECT is_called FROM public.calls_of_the_owner", cancellationToken: Ct), "the code of the edge node ran");

        // A migration with such an expression makes this test fail. With a cast to text, the operator of PostgreSQL has priority.
        foreach (string condition in (string[])["status = 'x'", "ARRAY[status::text] = '{x}'", "ARRAY[status] = ARRAY[status]"])
        {
            PostgresException planted = await Assert.ThrowsAsync<PostgresException>(() => Sql.ExecuteAsync(
                Database.DataSource, $"SELECT FROM (VALUES ('a'::varchar)) AS rows (status) WHERE {condition}", cancellationToken: Ct));
            Assert.StartsWith("the code of the edge node runs as", planted.MessageText, StringComparison.Ordinal);
        }

        _ = await Sql.ExecuteAsync(
            Database.DataSource, "SELECT FROM (VALUES ('a'::varchar)) AS rows (status) WHERE status::text = 'x'", cancellationToken: Ct);

        _ = await Sql.ExecuteAsync(Database.DataSource, "DROP OWNED BY kyberware_edge", cancellationToken: Ct);
        Assert.Contains("The role kyberware_edge can create objects of its own", await MigrateAsync(owner, control: null, edge), StringComparison.Ordinal);
    }

    [RequiresDockerFact]
    public async Task ANewRole_IsCreated_KeepsItsVerifier_AndGetsANewPassword()
    {
        string role = Name();

        // A server that gets the password itself computes the verifier with this number of iterations.
        _ = await Sql.ExecuteAsync(Database.DataSource, $"ALTER DATABASE {Database.Name} SET scram_iterations = 5000", cancellationToken: Ct);

        string log = await MigrateAsync(edge: Login(role, "first password; with = signs"));
        Assert.Contains($"The edge node uses the role {role}.", log, StringComparison.Ordinal);
        string? verifier = await VerifierAsync(role);
        Assert.StartsWith("SCRAM-SHA-256$4096:", verifier, StringComparison.Ordinal);
        await SignInAsync(role, "first password; with = signs");

        // PgBouncer can hold a copy of the verifier, so a run without a new password must not change it.
        _ = await MigrateAsync(edge: Login(role, "first password; with = signs"));
        Assert.Equal(verifier, await VerifierAsync(role));

        _ = await MigrateAsync(edge: Login(role, "second"));
        Assert.StartsWith("SCRAM-SHA-256$4096:", await VerifierAsync(role), StringComparison.Ordinal);
        await SignInAsync(role, "second");
        _ = await Assert.ThrowsAsync<PostgresException>(() => SignInAsync(role, "first password; with = signs"));
    }

    [RequiresDockerFact]
    public async Task ARoleOfTheOperator_GetsTheRights_ButNoNewPassword()
    {
        string role = Name();
        _ = await Sql.ExecuteAsync(Database.DataSource, $"CREATE ROLE {role} LOGIN PASSWORD 'theirs'; GRANT SELECT ON api_keys TO {role}", cancellationToken: Ct);

        _ = await MigrateAsync(edge: Login(role, "theirs"));

        Assert.True(await MayAsync(role, "links", "SELECT"));
        Assert.False(await MayAsync(role, "api_keys", "SELECT"), "a right that the edge node does not need goes away");
        await AssertBundleRefusesAsync("PostgreSQL refuses the password", edge: Login(role, "a typing mistake"));
        await SignInAsync(role, "theirs");
    }

    /// <summary>A second installation on the same server has the same names for its roles by default.</summary>
    [RequiresDockerFact]
    public async Task ARoleOfAnotherInstallation_KeepsItsPassword()
    {
        string role = Name();
        _ = await MigrateAsync(edge: Login(role, "first installation"));
        await using TestDatabase second = await Infrastructure.CreateDatabaseAsync(Ct);

        InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(
            () => MigrateAsync(second.ConnectionString, control: null, edge: Login(role, "second installation")));

        Assert.Contains("PostgreSQL refuses the password", refusal.Message, StringComparison.Ordinal);
        await SignInAsync(role, "first installation");
    }

    /// <summary>Two roles that an administrator made: one signs in without a password, and one only from other addresses.</summary>
    [RequiresDockerFact]
    public async Task ASignInThatTheBundleCannotCheck_IsNoError_ButARoleThatMayNotSignInIs()
    {
        string certificate = Name(), elsewhere = Name(), group = Name();
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            $"CREATE ROLE {certificate} LOGIN; CREATE ROLE {elsewhere} LOGIN PASSWORD 'p' CONNECTION LIMIT 0; CREATE ROLE {group} PASSWORD 'p'",
            cancellationToken: Ct);

        string log = await MigrateAsync(control: Login(elsewhere, "p"), edge: $"Username={certificate}");

        Assert.Contains($"The password of the role {elsewhere} was not checked: 53300: too many connections", log, StringComparison.Ordinal);
        Assert.True(await MayAsync(elsewhere, "links", "INSERT"));
        Assert.True(await MayAsync(certificate, "links", "SELECT"));
        await AssertBundleRefusesAsync($"ALTER ROLE \"{group}\" LOGIN", edge: Login(group, "p"));
    }

    /// <summary>An administrator can take the right to connect away from everybody, and give rights to each new table.</summary>
    [RequiresDockerFact]
    public async Task AHardenedDatabase_LetsTheServicesIn_AndDefaultPrivilegesDoNotStay()
    {
        string role = Name(), partition = await LastPartitionAsync("click_events");
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            $"""
            REVOKE CONNECT ON DATABASE {Database.Name} FROM PUBLIC;
            REVOKE USAGE ON SCHEMA public FROM PUBLIC;
            CREATE ROLE {role} LOGIN PASSWORD 'theirs';
            ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT ALL ON TABLES TO {role};
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO {role};
            DROP TABLE {partition};
            SELECT kyberware_event_partitions_create();
            """,
            cancellationToken: Ct);
        Assert.True(await MayAsync(role, partition, "DELETE"));

        string log = await MigrateAsync(Login("kyberware_control", "kyberware_control"), Login(role, "theirs"));

        Assert.DoesNotContain("WARNING", log, StringComparison.Ordinal);
        Assert.False(await MayAsync(role, partition, AnyRight));
        Assert.False(await MayAsync(role, await NewPartitionAsync(), AnyRight), "nor does the role get a right on the partition of a later day");
        await using NpgsqlDataSource service = NpgsqlDataSource.Create(As(role, "theirs", Database.Name));
        Assert.Equal(0, await Sql.ScalarAsync<long>(service, "SELECT count(*) FROM links", cancellationToken: Ct));
    }

    /// <summary>
    /// Before 1.0.0-b1, a control plane with a role of its own made the analytics tables itself, so an operator gave it this
    /// right. A role can also have it through another one, and in a database from PostgreSQL 14 or earlier, everybody has it.
    /// </summary>
    [RequiresDockerFact]
    public async Task ARoleThatCanCreateObjects_LosesThisRight_OrTheBundleSaysWhoElseHasIt()
    {
        string role = Name(), group = Name();
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            $"""
            CREATE ROLE {role} LOGIN PASSWORD 'p';
            GRANT CREATE ON SCHEMA public TO {role};
            GRANT CREATE ON DATABASE {Database.Name} TO {role};
            """,
            cancellationToken: Ct);

        Assert.DoesNotContain("WARNING", await MigrateAsync(control: Login(role, "p")), StringComparison.Ordinal);

        await using NpgsqlDataSource service = NpgsqlDataSource.Create(As(role, "p", Database.Name));
        await AssertRefusedAsync(service, "CREATE TABLE intruder (id int)");
        await AssertRefusedAsync(service, "CREATE SCHEMA intruder");

        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            $"CREATE ROLE {group}; GRANT {group} TO {role}; GRANT CREATE ON SCHEMA public TO {group}, PUBLIC",
            cancellationToken: Ct);
        string log = await MigrateAsync(control: Login(role, "p"));

        Assert.All(
            (string[])[group, "PUBLIC"],
            holder => Assert.Contains($"REVOKE CREATE ON SCHEMA public FROM {holder};", log, StringComparison.Ordinal));
    }

    /// <summary>An owner can do everything with its table, whatever the list of the rights says.</summary>
    [RequiresDockerTheory]
    [InlineData("TABLE click_rollup_daily", false)] // the control plane of an earlier release made it
    [InlineData("FUNCTION kyberware_platform_of(text, text)", false)]
    [InlineData("SCHEMA public", false)]
    [InlineData("DATABASE {0}", false)]
    [InlineData("TABLE links", true)]
    public async Task ARoleThatOwnsAPartOfTheDatabase_StopsTheBundle_UntilTheMigrationOwnsIt(string part, bool throughAnotherRole)
    {
        string group = Name(), role = Name(), owner = throughAnotherRole ? group : role;
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            $"""
            CREATE ROLE {group};
            CREATE ROLE {role} LOGIN PASSWORD 'p' IN ROLE {group};
            ALTER {part.Replace("{0}", Database.Name, StringComparison.Ordinal)} OWNER TO {owner};
            """,
            cancellationToken: Ct);

        PostgresException refusal = await Assert.ThrowsAsync<PostgresException>(() => MigrateAsync(control: Login(role, "p")));

        string statement = $"REASSIGN OWNED BY {owner} TO postgres;";
        Assert.EndsWith($"run in the database {Database.Name}: {statement}", refusal.MessageText, StringComparison.Ordinal);
        _ = await Sql.ExecuteAsync(Database.DataSource, statement, cancellationToken: Ct);
        Assert.Contains($"The control plane uses the role {role}.", await MigrateAsync(control: Login(role, "p")), StringComparison.Ordinal);
    }

    /// <summary>
    /// The control plane of 1.0.0-a3 made the analytics tables and one function itself, when it had a role of its own. An operator can
    /// also have given it the event tables. One statement gives all of them to the migration.
    /// </summary>
    [RequiresDockerFact]
    public async Task TheRoleOfTheControlPlaneOf100A3_OwnsOnlyObjectsOfKyberware()
    {
        string role = Name();
        await MigrateToAsync(LastMigrationOf100A3);
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            $"""
            CREATE ROLE {role} LOGIN PASSWORD 'p';
            GRANT CREATE ON SCHEMA public TO {role};
            ALTER DEFAULT PRIVILEGES FOR ROLE {role} GRANT SELECT ON TABLES TO pg_monitor;
            ALTER FUNCTION kyberware_platform_of(text, text) OWNER TO {role};
            DO $$
            DECLARE name text;
            BEGIN
                FOR name IN SELECT relname FROM pg_class
                             WHERE relnamespace = 'public'::regnamespace AND relkind IN ('r', 'p') AND relname ~ '_rollup_|^analytics_|_quality_|_events'
                LOOP
                    EXECUTE format('ALTER TABLE %I OWNER TO {role}', name);
                END LOOP;
            END $$;
            """,
            cancellationToken: Ct);

        PostgresException refusal = await Assert.ThrowsAsync<PostgresException>(() => MigrateAsync(control: Login(role, "p")));

        string statement = $"REASSIGN OWNED BY {role} TO postgres;";
        Assert.EndsWith($"run in the database {Database.Name}: {statement}", refusal.MessageText, StringComparison.Ordinal);
        _ = await Sql.ExecuteAsync(Database.DataSource, statement, cancellationToken: Ct);
        Assert.DoesNotContain("WARNING", await MigrateAsync(control: Login(role, "p")), StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>REASSIGN OWNED</c> gives each object of the role to the owner of the tables, and its code could then run with the rights of the
    /// owner. So the message does not have this statement when the role owns something that Kyberware did not make.
    /// </summary>
    [RequiresDockerTheory]
    [InlineData("CREATE FUNCTION theirs.f() RETURNS int LANGUAGE sql SECURITY DEFINER AS 'SELECT 1'", "(1): function theirs.f()")]
    [InlineData("CREATE OPERATOR public.=== (LEFTARG = text, RIGHTARG = text, FUNCTION = texteq)", "(1): operator public.===(pg_catalog.text,pg_catalog.text)")]
    [InlineData("CREATE TYPE public.pair AS (a int, b int)", "(1): type public.pair")]
    [InlineData("CREATE VIEW public.copy AS SELECT 1 AS one", "(1): view public.copy")]
    [InlineData("CREATE TABLE public.links2 (id int)", "(1): table public.links2")]
    [InlineData("CREATE TABLE theirs.links (id int)", "(1): table theirs.links")]
    [InlineData("CREATE RULE more AS ON INSERT TO click_rollup_daily DO ALSO DELETE FROM audit_log", "(1): rule more on public.click_rollup_daily")]
    [InlineData("ALTER FUNCTION kyberware_platform_of(text, text) SECURITY DEFINER", "(1): function public.kyberware_platform_of(pg_catalog.text,pg_catalog.text)")]
    [InlineData(
        "CREATE OR REPLACE FUNCTION kyberware_platform_of(p_os_family text, p_device_class text) RETURNS text LANGUAGE sql AS 'SELECT p_os_family'",
        "(1): function public.kyberware_platform_of(pg_catalog.text,pg_catalog.text)")]
    public async Task ARoleThatOwnsMoreThanKyberwareMade_GetsNoStatementForAllOfIt(string theirs, string named)
    {
        string role = Name();
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            $"""
            CREATE ROLE {role} LOGIN PASSWORD 'p';
            CREATE SCHEMA theirs;
            GRANT CREATE ON SCHEMA public, theirs TO {role};
            ALTER TABLE click_rollup_daily OWNER TO {role};
            ALTER FUNCTION kyberware_platform_of(text, text) OWNER TO {role};
            SET ROLE {role};
            {theirs};
            """,
            cancellationToken: Ct);

        PostgresException refusal = await Assert.ThrowsAsync<PostgresException>(() => MigrateAsync(control: Login(role, "p")));

        Assert.Contains($"because this belongs to the role {role}. This role also owns other objects {named}. ", refusal.MessageText, StringComparison.Ordinal);
        Assert.DoesNotContain("REASSIGN", refusal.MessageText, StringComparison.Ordinal);
    }

    /// <summary>The operator makes a new role for the migration, and leaves the old role of all services to the control plane.</summary>
    [RequiresDockerFact]
    public async Task TheOldRoleOfAllServices_OwnsTheFunctionsOfTheMigration()
    {
        string role = Name(), database = Name();
        await using NpgsqlDataSource server = NpgsqlDataSource.Create(Infrastructure.AdminConnectionString);
        _ = await Sql.ExecuteAsync(server, $"CREATE ROLE {role} LOGIN PASSWORD 'p'", cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(server, $"CREATE DATABASE {database} OWNER {role}", cancellationToken: Ct);
        _ = await MigrateAsync(As(role, "p", database), control: null, edge: null);

        PostgresException refusal = await Assert.ThrowsAsync<PostgresException>(
            () => MigrateAsync(Infrastructure.DatabaseConnectionString(database), control: Login(role, "p"), edge: null));

        Assert.StartsWith($"The role {role} can change the database {database}", refusal.MessageText, StringComparison.Ordinal);
        string[] named = refusal.MessageText.Split("other objects (6): ")[1].Split(". A person")[0].Split(", function ");
        Assert.Equal(6, named.Length);

        // The message must lead to the end, also for what has no statement of its own, for example an extension.
        await using NpgsqlDataSource administrator = NpgsqlDataSource.Create(Infrastructure.DatabaseConnectionString(database));
        _ = await Sql.ExecuteAsync(
            administrator,
            string.Concat(named.Select(static (name, index) => $"ALTER {(index == 0 ? "" : "FUNCTION ")}{name} OWNER TO postgres;")),
            cancellationToken: Ct);
        refusal = await Assert.ThrowsAsync<PostgresException>(
            () => MigrateAsync(Infrastructure.DatabaseConnectionString(database), control: Login(role, "p"), edge: null));
        string statement = $"REASSIGN OWNED BY {role} TO postgres;";
        Assert.EndsWith(statement, refusal.MessageText, StringComparison.Ordinal);
        _ = await Sql.ExecuteAsync(administrator, statement, cancellationToken: Ct);
        Assert.Contains(
            $"The control plane uses the role {role}.",
            await MigrateAsync(Infrastructure.DatabaseConnectionString(database), control: Login(role, "p"), edge: null),
            StringComparison.Ordinal);
    }

    /// <summary>The names in the wrong order give the edge node the rights of the control plane. The next run takes them away.</summary>
    [RequiresDockerFact]
    public async Task ExchangedNames_LeaveNoRightBehind()
    {
        string before = await RightsAsync(), control = Login("kyberware_control", "kyberware_control"), edge = Login("kyberware_edge", "kyberware_edge");

        _ = await MigrateAsync(control: edge, edge: control);
        Assert.NotEqual(before, await RightsAsync());
        _ = await MigrateAsync(control, edge);

        Assert.Equal(before, await RightsAsync());
        await AssertRefusedAsync(Database.EdgeSource, "SELECT kyberware_event_partition_drop('click_events', 'click_events_default')");
    }

    /// <summary>A managed service can make each new role a member of a role of its own.</summary>
    [RequiresDockerFact]
    public async Task RightsThroughAnotherRole_GiveAWarning()
    {
        string reader = Name(), writer = Name(), control = Name();
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            $"""
            CREATE ROLE {reader} LOGIN PASSWORD 'p' IN ROLE pg_read_all_data;
            CREATE ROLE {writer} LOGIN PASSWORD 'p' IN ROLE pg_write_all_data;
            CREATE ROLE {control} LOGIN PASSWORD 'p' IN ROLE pg_write_all_data;
            """,
            cancellationToken: Ct);

        string log = await MigrateAsync(Login(control, "p"), Login(reader, "p")) + await MigrateAsync(edge: Login(writer, "p"));

        Assert.All(
            (string[])[control, reader, writer],
            role => Assert.Contains($"WARNING: The role {role} has more rights than its service needs", log, StringComparison.Ordinal));
        Assert.DoesNotContain("WARNING", await MigrateAsync(Login("kyberware_control", "kyberware_control"), Login("kyberware_edge", "kyberware_edge")), StringComparison.Ordinal);
    }

    /// <summary>The bundle does not change what other roles get. Its message has the statement that does.</summary>
    [RequiresDockerFact]
    public async Task DefaultPrivilegesOfAnotherRole_GiveAWarning_WithTheStatementThatHelps()
    {
        string role = Name(), group = Name();
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            $"""
            CREATE ROLE {group};
            CREATE ROLE {role} LOGIN PASSWORD 'p' IN ROLE {group};
            ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT ON TABLES TO {group};
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO PUBLIC;
            """,
            cancellationToken: Ct);

        string log = await MigrateAsync(edge: Login(role, "p"));

        foreach (string statement in (string[])
        [
            $"ALTER DEFAULT PRIVILEGES FOR ROLE postgres IN SCHEMA public REVOKE ALL ON TABLES FROM {group};",
            "ALTER DEFAULT PRIVILEGES FOR ROLE postgres REVOKE ALL ON TABLES FROM PUBLIC;",
        ])
        {
            Assert.Contains($"WARNING: The role {role} gets rights on each new partition", log, StringComparison.Ordinal);
            Assert.Contains(statement, log, StringComparison.Ordinal);
            _ = await Sql.ExecuteAsync(Database.DataSource, statement, cancellationToken: Ct);
        }

        Assert.DoesNotContain("WARNING", await MigrateAsync(edge: Login(role, "p")), StringComparison.Ordinal);
        Assert.False(await MayAsync(role, await NewPartitionAsync(), AnyRight));
    }

    /// <summary>One right on one table is enough for a warning, also when a role that is not the owner gave it.</summary>
    [RequiresDockerTheory]
    [InlineData("GRANT SELECT ON click_events TO PUBLIC", "click_events")]
    [InlineData("GRANT SELECT ON {0} TO PUBLIC", "{0}")] // a partition from the time of a default privilege
    [InlineData("GRANT SELECT ON installs TO {1} WITH GRANT OPTION; SET ROLE {1}; GRANT SELECT ON installs TO {2}; RESET ROLE", "installs")]
    public async Task ARightThatTheBundleCannotTakeAway_GivesAWarning(string grant, string table)
    {
        string role = Name(), group = Name(), partition = await LastPartitionAsync("click_events");
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            $"CREATE ROLE {group}; CREATE ROLE {role} LOGIN PASSWORD 'p'; " + string.Format(CultureInfo.InvariantCulture, grant, partition, group, role),
            cancellationToken: Ct);

        string log = await MigrateAsync(edge: Login(role, "p"));

        Assert.Contains(
            $"WARNING: The role {role} has more rights than its service needs, for example on the table "
            + string.Format(CultureInfo.InvariantCulture, table, partition),
            log,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// A role can sign in before the migration gives it its rights. Each short link that is not in a cache then answers 503, and
    /// the readiness probe is where an operator looks.
    /// </summary>
    [RequiresDockerFact]
    public async Task AnEdgeNodeWithoutItsRights_IsDegraded_ButStaysInRotation()
    {
        Uri readiness = new("http://localhost/readyz");
        using HttpClient client = StartEdge().CreateDirectClient();
        Assert.Contains("database: Healthy", await client.GetStringAsync(readiness, Ct), StringComparison.Ordinal);

        _ = await Sql.ExecuteAsync(Database.DataSource, "REVOKE ALL ON ALL TABLES IN SCHEMA public FROM kyberware_edge", cancellationToken: Ct);

        // The client throws for each status that is not a success.
        Assert.Contains("database: Degraded", await client.GetStringAsync(readiness, Ct), StringComparison.Ordinal);
    }

    [RequiresDockerTheory]
    [InlineData("SUPERUSER")]
    [InlineData("CREATEROLE")]
    [InlineData("CREATEDB")]
    [InlineData("REPLICATION")]
    [InlineData("BYPASSRLS")]
    [InlineData("IN ROLE postgres")]
    [InlineData("IN ROLE {0}")] // an administrator without the role of the migration
    public async Task APrivilegedRole_IsNotARoleForAService(string attribute)
    {
        string role = Name(), administrators = Name();
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            $"CREATE ROLE {administrators} CREATEROLE; CREATE ROLE {role} LOGIN PASSWORD 'p' {attribute.Replace("{0}", administrators, StringComparison.Ordinal)}",
            cancellationToken: Ct);

        await AssertBundleRefusesAsync("Use an ordinary role", control: Login(role, "p"));
    }

    [RequiresDockerFact]
    public async Task ALoginThatCannotWork_StopsTheBundle_WithAReason()
    {
        string role = Name();

        await AssertBundleRefusesAsync("name the same role", control: Login(role, "p"), edge: Login(role, "p"));
        await AssertBundleRefusesAsync("does not exist", edge: $"Username={role}");
        await AssertBundleRefusesAsync("with another password", edge: Login("postgres", "not the owner's"));
        Assert.False(await Sql.ScalarAsync<bool>(Database.DataSource, "SELECT EXISTS (SELECT FROM pg_roles WHERE rolname = $1)", [role], Ct));
    }

    [RequiresDockerFact]
    public async Task WithOneRoleForAll_NothingChanges_AndTheServicesWork()
    {
        string before = await RightsAsync();

        string log = await MigrateAsync(control: "Username=;Password=", edge: null);

        Assert.Empty(log);
        Assert.Equal(before, await RightsAsync());
        Assert.Equal(0, await Sql.ScalarAsync<int>(Database.DataSource, "SELECT kyberware_event_partitions_create()", cancellationToken: Ct));
    }

    /// <summary>A managed service: the operator has a role that may create roles and databases, but no superuser.</summary>
    [RequiresDockerFact]
    public async Task WithoutASuperuser_TheOwnerOfTheDatabaseIsEnough()
    {
        string admin = Name(), owner = Name(), control = Name(), edge = Name(), database = Name();
        await using NpgsqlDataSource server = NpgsqlDataSource.Create(Infrastructure.AdminConnectionString);
        _ = await Sql.ExecuteAsync(server, $"CREATE ROLE {admin} LOGIN PASSWORD 'admin' CREATEROLE CREATEDB", cancellationToken: Ct);
        await using NpgsqlDataSource managed = NpgsqlDataSource.Create(As(admin, "admin", "postgres"));
        _ = await Sql.ExecuteAsync(managed, $"CREATE ROLE {owner} LOGIN PASSWORD 'owner'; GRANT {owner} TO CURRENT_USER", cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(managed, $"CREATE DATABASE {database} OWNER {owner}", cancellationToken: Ct);

        // The role of the migration cannot create a role, so its message has the statement for the administrator.
        string target = As(owner, "owner", database);
        InvalidOperationException missing = await Assert.ThrowsAsync<InvalidOperationException>(
            () => MigrateAsync(target, Login(control, "control"), Login(edge, "edge")));
        Assert.Contains($"CREATE ROLE \"{control}\" LOGIN PASSWORD", missing.Message, StringComparison.Ordinal);

        _ = await Sql.ExecuteAsync(managed, $"CREATE ROLE {control} LOGIN PASSWORD 'control'; CREATE ROLE {edge} LOGIN PASSWORD 'edge'", cancellationToken: Ct);
        await using NpgsqlDataSource tables = NpgsqlDataSource.Create(target);
        _ = await Sql.ExecuteAsync(tables, $"ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT ALL ON TABLES TO {control}, {edge}", cancellationToken: Ct);
        Assert.DoesNotContain("WARNING: The role", await MigrateAsync(target, Login(control, "control"), Login(edge, "edge")), StringComparison.Ordinal);
        Assert.Equal(0, await Sql.ScalarAsync<long>(tables, "SELECT count(*) FROM pg_default_acl", cancellationToken: Ct));

        await using NpgsqlDataSource service = NpgsqlDataSource.Create(As(control, "control", database));
        Assert.Equal(0, await Sql.ScalarAsync<int>(service, "SELECT kyberware_event_partitions_create()", cancellationToken: Ct));
        await AssertRefusedAsync(service, "CREATE TABLE intruder (id int)");
    }

    [RequiresDockerFact]
    public async Task ATableOfAnotherOwner_StopsTheBundle()
    {
        string owner = Name(), database = Name();
        await using NpgsqlDataSource server = NpgsqlDataSource.Create(Infrastructure.AdminConnectionString);
        _ = await Sql.ExecuteAsync(server, $"CREATE ROLE {owner} LOGIN PASSWORD 'owner'", cancellationToken: Ct);
        _ = await Sql.ExecuteAsync(server, $"CREATE DATABASE {database} OWNER {owner}", cancellationToken: Ct);
        _ = await MigrateAsync(As(owner, "owner", database), control: null, edge: null);
        await using NpgsqlDataSource superuser = NpgsqlDataSource.Create(Infrastructure.DatabaseConnectionString(database));
        _ = await Sql.ExecuteAsync(superuser, "ALTER TABLE links OWNER TO postgres", cancellationToken: Ct);

        PostgresException refusal = await Assert.ThrowsAsync<PostgresException>(
            () => MigrateAsync(As(owner, "owner", database), control: null, edge: Login("kyberware_edge", "kyberware_edge")));

        Assert.Contains("The table links belongs to the role postgres", refusal.MessageText, StringComparison.Ordinal);
    }

    /// <summary>A restored dump without privileges, and a way back to an earlier release.</summary>
    [RequiresDockerFact]
    public async Task TheNextRun_RepairsLostRights_AndAnEarlierSchemaIsNoError()
    {
        _ = await Sql.ExecuteAsync(
            Database.DataSource,
            """
            REVOKE ALL ON ALL TABLES IN SCHEMA public FROM kyberware_edge, kyberware_control;
            GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA public TO PUBLIC;
            INSERT INTO click_rollup_daily VALUES (now(), gen_random_uuid(), 1, 'SK', 'ios', '', false, NULL, 7, now());
            """,
            cancellationToken: Ct);
        Assert.False(await MayAsync("kyberware_edge", "links", "SELECT"));

        _ = await MigrateAsync(Login("kyberware_control", "kyberware_control"), Login("kyberware_edge", "kyberware_edge"));

        Assert.True(await MayAsync("kyberware_edge", "links", "SELECT"));
        await AssertRefusedAsync(Database.EdgeSource, "SELECT kyberware_event_partitions_create()");

        await using KyberwareDbContext bundle = KyberwareDesignTimeDbContextFactory.CreateDbContext(
            Database.ConnectionString, Login("kyberware_control", "kyberware_control"), Login("kyberware_edge", "kyberware_edge"), TextWriter.Null);
        IMigrator migrator = bundle.GetInfrastructure().GetRequiredService<IMigrator>();
        await migrator.MigrateAsync("20260904160723_InitialSchema", Ct);
        Assert.True(await MayAsync("kyberware_edge", "links", "SELECT"));
        await migrator.MigrateAsync(cancellationToken: Ct);
        Assert.True(await MayAsync("kyberware_control", "click_login_hints", "INSERT"));

        // The previous release has the same analytics tables. They have the statistics of days whose events are deleted.
        Assert.Equal(7, await Sql.ScalarAsync<long>(Database.DataSource, "SELECT clicks FROM click_rollup_daily", cancellationToken: Ct));

        await migrator.MigrateAsync(Microsoft.EntityFrameworkCore.Migrations.Migration.InitialDatabase, Ct);
        Assert.False(await Sql.RelationExistsAsync(Database.DataSource, "links", Ct));
    }

    private static string Name() =>
        "kyb_role_" + Interlocked.Increment(ref _names).ToString(CultureInfo.InvariantCulture);

    private static string Login(string role, string password) =>
        new NpgsqlConnectionStringBuilder { Username = role, Password = password }.ConnectionString;

    private string As(string role, string password, string database) =>
        new NpgsqlConnectionStringBuilder(Infrastructure.DatabaseConnectionString(database)) { Username = role, Password = password, Pooling = false }.ConnectionString;

    private Task<string> MigrateAsync(string? control = null, string? edge = null) => MigrateAsync(Database.ConnectionString, control, edge);

    /// <summary>Goes back to the schema of an earlier release.</summary>
    private async Task MigrateToAsync(string migration)
    {
        await using KyberwareDbContext bundle = KyberwareDesignTimeDbContextFactory.CreateDbContext(Database.ConnectionString, null, null, TextWriter.Null);
        await bundle.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync(migration, Ct);
    }

    /// <summary>Runs the bundle and returns what it wrote.</summary>
    private static async Task<string> MigrateAsync(string owner, string? control, string? edge)
    {
        await using StringWriter log = new(CultureInfo.InvariantCulture);
        await using KyberwareDbContext bundle = KyberwareDesignTimeDbContextFactory.CreateDbContext(owner, control, edge, log);
        await bundle.Database.MigrateAsync(Ct);

        return log.ToString();
    }

    private async Task AssertBundleRefusesAsync(string reason, string? control = null, string? edge = null)
    {
        InvalidOperationException refusal = await Assert.ThrowsAsync<InvalidOperationException>(() => MigrateAsync(control, edge));
        Assert.Contains(reason, refusal.Message, StringComparison.Ordinal);
    }

    private static async Task AssertRefusedAsync(NpgsqlDataSource source, string statement, params object?[] parameters)
    {
        PostgresException refusal = await Assert.ThrowsAsync<PostgresException>(() => Sql.ExecuteAsync(source, statement, parameters, Ct));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, refusal.SqlState);
    }

    private async Task SignInAsync(string role, string password)
    {
        await using NpgsqlConnection connection = new(As(role, password, Database.Name));
        await connection.OpenAsync(Ct);
    }

    private Task<string?> VerifierAsync(string role) =>
        Sql.ScalarAsync<string>(Database.DataSource, "SELECT rolpassword FROM pg_authid WHERE rolname = $1", [role], Ct);

    private Task<bool> MayAsync(string role, string table, string right) =>
        Sql.ScalarAsync<bool>(Database.DataSource, "SELECT has_table_privilege($1, $2, $3)", [role, table, right], Ct);

    private async Task<string> RightsAsync() =>
        string.Join('\n', await Sql.StringsAsync(
            Database.DataSource,
            """
            SELECT relname || ' ' || coalesce(relacl::text, '') FROM pg_class WHERE relnamespace = 'public'::regnamespace
            UNION ALL
            SELECT proname || ' ' || coalesce(proacl::text, '') FROM pg_proc WHERE pronamespace = 'public'::regnamespace
            ORDER BY 1
            """,
            cancellationToken: Ct));

    private async Task<string> LastPartitionAsync(string parent) =>
        (await Sql.ScalarAsync<string>(
            Database.DataSource,
            "SELECT max(inhrelid::regclass::text) FROM pg_inherits WHERE inhparent = $1::regclass AND inhrelid::regclass::text ~ '_p[0-9]{8}$'",
            [parent],
            Ct))!;

    /// <summary>Lets the control plane make the partition of the last day again, as it makes the one of a new day after midnight.</summary>
    private async Task<string> NewPartitionAsync()
    {
        string last = await LastPartitionAsync("click_events");
        _ = await Sql.ExecuteAsync(Database.DataSource, "DROP TABLE " + last, cancellationToken: Ct);
        Assert.Equal(1, await CreatePartitionsAsync());

        return last;
    }

    private Task<int> CreatePartitionsAsync() =>
        Sql.ScalarAsync<int>(Database.ControlSource, "SELECT kyberware_event_partitions_create()", cancellationToken: Ct);

    /// <summary>Writes a click for each time of an SQL expression, as the edge node.</summary>
    private async Task AddClicksAsync(string times) =>
        _ = await Sql.ExecuteAsync(
            Database.EdgeSource,
            $"""
            INSERT INTO click_events (occurred_at, tenant_id, link_id, click_id, decision, consent_mode)
            SELECT clicked_at, gen_random_uuid(), 1, 'c', 'web', 'off' FROM (SELECT {times}) AS clicks (clicked_at)
            """,
            cancellationToken: Ct);

    private async Task<string> PartitionOfAsync(int day) =>
        (await Sql.ScalarAsync<string>(
            Database.DataSource,
            "SELECT 'click_events_p' || to_char((now() AT TIME ZONE 'UTC')::date + $1, 'YYYYMMDD')",
            [day],
            Ct))!;

    private Task<bool> DropAsync(string parent, string partition) =>
        Sql.ScalarAsync<bool>(Database.ControlSource, "SELECT kyberware_event_partition_drop($1, $2)", [parent, partition], Ct);
}
