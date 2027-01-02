namespace Kyberware.Persistence.Sql;

/// <summary>
/// The parts of the schema EF Core cannot express, kept as SQL and executed from the migration.
/// </summary>
/// <remarks>
/// <para>
/// Declarative partitioning, BRIN indexes, per-table autovacuum settings and a version-dependent
/// identifier default have no model level equivalent, and inventing one would only obscure what
/// actually reaches the database. They live here instead, next to the migration that runs them,
/// where they can be read as SQL and diffed as SQL.
/// </para>
/// <para>
/// Every script is idempotent: running the migration twice, or running it against a database an
/// operator has already partly prepared by hand, must not fail.
/// </para>
/// </remarks>
internal static class KyberwarePostgresScripts
{
    /// <summary>
    /// Creates <c>kyberware_uuidv7()</c>, the identifier default for every uuid primary key.
    /// </summary>
    /// <remarks>
    /// PostgreSQL 18 has a native <c>uuidv7()</c>; the project floor is 16, which does not.
    /// The function therefore dispatches on the server version at call time and falls back to an
    /// RFC 9562 conformant construction: the top 48 bits are the Unix millisecond timestamp, the
    /// version nibble is forced to 7, and everything else stays the randomness
    /// <c>gen_random_uuid()</c> already produced — including the variant bits, which version 4 and
    /// version 7 share. Time ordered keys are the point: they turn random B-tree page splits into
    /// appends and make BRIN indexes usable on the event tables.
    /// </remarks>
    internal const string CreateUuidV7Function = """
        CREATE OR REPLACE FUNCTION kyberware_uuidv7() RETURNS uuid
        LANGUAGE plpgsql
        VOLATILE
        AS $kyberware_fn$
        DECLARE
            native uuid;
        BEGIN
            IF current_setting('server_version_num')::int >= 180000 THEN
                EXECUTE 'SELECT uuidv7()' INTO native;
                RETURN native;
            END IF;

            -- PostgreSQL 16/17 fallback. set_bit numbers bits from the least significant end of
            -- each byte, so the version nibble of byte 6 is bits 52..55: turning bits 52 and 53 on
            -- rewrites version 4 (0100) into version 7 (0111).
            RETURN encode(
                set_bit(
                    set_bit(
                        overlay(
                            uuid_send(gen_random_uuid())
                            PLACING substring(
                                int8send(floor(extract(epoch FROM clock_timestamp()) * 1000)::bigint)
                                FROM 3)
                            FROM 1 FOR 6),
                        52, 1),
                    53, 1),
                'hex')::uuid;
        END;
        $kyberware_fn$;

        COMMENT ON FUNCTION kyberware_uuidv7() IS
            'Time ordered UUID. Native uuidv7() on PostgreSQL 18+, RFC 9562 fallback on 16 and 17.';
        """;

    /// <summary>Drops <c>kyberware_uuidv7()</c>.</summary>
    internal const string DropUuidV7Function = """
        DROP FUNCTION IF EXISTS kyberware_uuidv7();
        """;

    /// <summary>
    /// Creates the partitioned click stream table with its three indexes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The primary key is <c>(occurred_at, id)</c> because a partitioned table has to include the
    /// partition key in every unique constraint. That is also why <c>attributions.click_id</c>
    /// cannot be a foreign key into this table: there is no unique constraint on <c>click_id</c>
    /// alone to reference, so the one-click-one-install invariant is enforced by a partial unique
    /// index on the attribution side instead.
    /// </para>
    /// <para>
    /// The index choices follow the access patterns. <c>occurred_at</c> gets a BRIN index rather
    /// than a B-tree: the table is append-only and physically ordered by time, so a summary of a
    /// 128 page range per entry answers range scans at a fraction of the size. <c>click_id</c> gets
    /// a B-tree because attribution looks up one exact value. <c>(link_id, occurred_at DESC)</c>
    /// serves "the recent clicks of this link", which is the report query.
    /// </para>
    /// <para>
    /// <c>spoofed_bot</c> is in the <c>ClickEvent</c> contract: a user agent that claims to be a
    /// crawler while reverse DNS disagrees is recorded rather than silently trusted.
    /// </para>
    /// </remarks>
    internal const string CreateClickEvents = """
        CREATE TABLE IF NOT EXISTS click_events (
            id             uuid        NOT NULL DEFAULT kyberware_uuidv7(),
            occurred_at    timestamptz NOT NULL,
            tenant_id      uuid        NOT NULL,
            link_id        bigint      NOT NULL,
            click_id       text        NOT NULL,
            ip_hash        bytea,
            ip_prefix      inet,
            ua_family      text,
            os_family      text,
            os_version     text,
            device_class   text,
            country        char(2),
            region         text,
            language       text,
            referrer_host  text,
            channel        text,
            decision       text        NOT NULL,
            ab_bucket      smallint,
            consent_mode   text        NOT NULL,
            is_bot         boolean     NOT NULL DEFAULT false,
            spoofed_bot    boolean     NOT NULL DEFAULT false,
            latency_ms     smallint,
            extra          jsonb       NOT NULL DEFAULT '{}',
            PRIMARY KEY (occurred_at, id)
        ) PARTITION BY RANGE (occurred_at);

        COMMENT ON TABLE click_events IS
            'Append only click stream, partitioned daily by occurred_at. Written in batches with
             COPY, never row by row. ip_hash is HMAC(ip, daily salt) and ip_prefix is only written
             under consent mode full.';

        CREATE INDEX IF NOT EXISTS ix_click_events_brin
            ON click_events USING brin (occurred_at);

        CREATE INDEX IF NOT EXISTS ix_click_events_clickid
            ON click_events (click_id);

        CREATE INDEX IF NOT EXISTS ix_click_events_link
            ON click_events (link_id, occurred_at DESC);
        """;

    /// <summary>Drops the click stream table and everything attached to it.</summary>
    internal const string DropClickEvents = """
        DROP TABLE IF EXISTS click_events CASCADE;
        """;

    /// <summary>
    /// Creates <c>sdk_events</c>, the stream of events the mobile and web SDKs report through
    /// <c>POST /v1/events</c>: opens, sessions, conversions and custom events.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This table is the other half of the funnel. The analytics queries find the click of an event through
    /// <c>installs</c> and <c>attributions</c>. The column list is the contract the batch writer in
    /// <c>Kyberware.Persistence.Fast</c> copies into: <c>event_type</c>, <c>event_name</c> and
    /// <c>event_value</c> rather than <c>type</c>, <c>name</c> and <c>value</c>, which read
    /// ambiguously in an aggregate query.
    /// </para>
    /// <para>
    /// Partitioned and maintained exactly like the click stream, because it grows the same way and
    /// is pruned by the same retention job.
    /// </para>
    /// </remarks>
    internal const string CreateSdkEvents = """
        CREATE TABLE IF NOT EXISTS sdk_events (
            id           uuid           NOT NULL DEFAULT kyberware_uuidv7(),
            occurred_at  timestamptz    NOT NULL,
            tenant_id    uuid           NOT NULL,
            app_id       uuid           NOT NULL,
            install_id   text           NOT NULL,
            event_type   text           NOT NULL,
            event_name   text,
            url          text,
            event_value  numeric(18, 4),
            currency     char(3),
            link_id      bigint,
            click_id     text,
            properties   jsonb          NOT NULL DEFAULT '{}',
            PRIMARY KEY (occurred_at, id)
        ) PARTITION BY RANGE (occurred_at);

        COMMENT ON TABLE sdk_events IS
            'Append only stream of SDK reported events (link_open, first_open, session, conversion,
             custom), partitioned daily by occurred_at and written in batches with COPY. The reports
             find the click of a conversion through installs and attributions.';

        CREATE INDEX IF NOT EXISTS ix_sdk_events_brin
            ON sdk_events USING brin (occurred_at);

        CREATE INDEX IF NOT EXISTS ix_sdk_events_tenant_type
            ON sdk_events (tenant_id, event_type, occurred_at DESC);

        CREATE INDEX IF NOT EXISTS ix_sdk_events_click
            ON sdk_events (click_id)
            WHERE click_id IS NOT NULL;
        """;

    /// <summary>Drops the SDK event stream table and everything attached to it.</summary>
    internal const string DropSdkEvents = """
        DROP TABLE IF EXISTS sdk_events CASCADE;
        """;

    /// <summary>
    /// Creates the partition maintenance used when pg_partman is unavailable:
    /// <c>kyberware_partitions_maintain()</c>, which does the work for either event stream, and the two
    /// per-table entry points <c>kyberware_click_events_maintain()</c> and
    /// <c>kyberware_sdk_events_maintain()</c> that a cron entry calls. The workers of the control plane do not own the
    /// tables, so they call the functions of <see cref="KyberwarePartitionScripts"/>.
    /// </summary>
    /// <remarks>
    /// pg_partman is optional: it is not in a stock PostgreSQL image and a managed instance may
    /// refuse to install it. A partitioned table with no partitions rejects every insert, so
    /// "degrade gracefully" cannot mean "do nothing" — it has to mean both event streams still
    /// work. These functions pre-create the days ahead and drop the days past retention, which is
    /// the whole of what pg_partman is asked to do here, and a cron entry can call them on the same
    /// daily schedule.
    /// <para>
    /// A cron entry calls them with the rights of the owner. The fixed <c>search_path</c> and the schema before each name of
    /// <c>public</c> are there for the same reason as in <see cref="KyberwarePartitionScripts"/>.
    /// </para>
    /// </remarks>
    internal const string CreateFallbackMaintenanceFunction = """
        CREATE OR REPLACE FUNCTION kyberware_partitions_maintain(
            p_parent         text,
            p_days_ahead     int DEFAULT 7,
            p_retention_days int DEFAULT 180)
        RETURNS int
        LANGUAGE plpgsql
        SET search_path = pg_catalog, pg_temp
        AS $kyberware_fn$
        DECLARE
            today_utc      date := (now() AT TIME ZONE 'UTC')::date;
            default_name   text;
            partition_day  date;
            part_name      text;
            range_from     timestamptz;
            range_to       timestamptz;
            stranded       boolean;
            created        int := 0;
            victim         record;
        BEGIN
            IF p_parent NOT IN ('click_events', 'sdk_events') THEN
                RAISE EXCEPTION 'kyberware_partitions_maintain: % is not one of the Kyberware event streams', p_parent;
            END IF;

            default_name := p_parent || '_default';

            -- One call at a time, and none while a partition is dropped: each of them needs both the
            -- parent and the default partition, and without an order they wait for each other. A writer
            -- of events does not wait for this lock.
            EXECUTE format('LOCK TABLE ONLY public.%I IN SHARE UPDATE EXCLUSIVE MODE', p_parent);

            IF to_regclass('public.' || quote_ident(default_name)) IS NULL THEN
                EXECUTE format(
                    'CREATE TABLE public.%I PARTITION OF public.%I DEFAULT',
                    default_name,
                    p_parent);
            END IF;

            -- The days to cover: yesterday through p_days_ahead, plus every earlier day that already
            -- has rows in the default partition. Rows land there whenever a day arrives before its
            -- partition exists (this function was not run for longer than p_days_ahead days), and
            -- PostgreSQL then refuses to create that day's partition while the rows stay where they
            -- are. Enumerating those days makes the function self-healing instead of wedging on
            -- the first of them forever.
            --
            -- The writer of an event sends its time, so a row can have any time. 'infinity' has no day,
            -- and each day more makes the call slower. Therefore a call takes the earlier days only
            -- since 1970 and at most 100 of them. The next call takes the next ones. A row of a later
            -- day waits in the default partition until p_days_ahead reaches its day. The newest day
            -- comes first, so that the next days never wait for the rows of earlier ones.
            FOR partition_day IN EXECUTE format(
                'SELECT d::date FROM generate_series(%1$L::date, %2$L::date, interval ''1 day'') AS g(d) '
                'UNION (SELECT DISTINCT (occurred_at AT TIME ZONE ''UTC'')::date FROM public.%3$I '
                       'WHERE occurred_at >= ''1970-01-01Z'' AND occurred_at < %4$L ORDER BY 1 DESC LIMIT 100) '
                'ORDER BY 1 DESC',
                today_utc - 1,
                today_utc + p_days_ahead,
                default_name,
                (today_utc - 1)::timestamp AT TIME ZONE 'UTC')
            LOOP
                part_name := p_parent || '_p' || to_char(partition_day, 'YYYYMMDD');

                IF to_regclass('public.' || quote_ident(part_name)) IS NOT NULL THEN
                    CONTINUE;
                END IF;

                range_from := partition_day::timestamp AT TIME ZONE 'UTC';
                range_to   := (partition_day + 1)::timestamp AT TIME ZONE 'UTC';

                EXECUTE format(
                    'SELECT EXISTS (SELECT FROM public.%I WHERE occurred_at >= %L AND occurred_at < %L)',
                    default_name, range_from, range_to)
                   INTO stranded;

                -- The rows of a day can be many. Their move must not hold up the other days, and it must
                -- not undo them when it ends with an error. Therefore the control plane, which passes no
                -- retention, calls again and again until nothing is left, and the move of each day has a
                -- call, thus a transaction, of its own. The daily job of an operator has one call for all.
                EXIT WHEN stranded AND created > 0 AND p_retention_days IS NULL;

                IF stranded THEN
                    -- Detach the default, create the day, move the day's rows over, attach again.
                    -- All of it is one transaction: a concurrent COPY into the parent waits on the
                    -- lock and finds both tables in place when it proceeds. A weaker lock is not enough:
                    -- a statement that waits only for the default partition does not find the rows after
                    -- the move, and an erasure would then leave them in the table.
                    EXECUTE format('ALTER TABLE public.%I DETACH PARTITION public.%I', p_parent, default_name);
                    EXECUTE format(
                        'CREATE TABLE public.%I PARTITION OF public.%I FOR VALUES FROM (%L) TO (%L)',
                        part_name, p_parent, range_from, range_to);
                    EXECUTE format(
                        'WITH moved AS (DELETE FROM public.%I WHERE occurred_at >= %L AND occurred_at < %L RETURNING *) '
                        'INSERT INTO public.%I SELECT * FROM moved',
                        default_name, range_from, range_to, part_name);
                    EXECUTE format('ALTER TABLE public.%I ATTACH PARTITION public.%I DEFAULT', p_parent, default_name);
                ELSE
                    EXECUTE format(
                        'CREATE TABLE public.%I PARTITION OF public.%I FOR VALUES FROM (%L) TO (%L)',
                        part_name, p_parent, range_from, range_to);
                END IF;

                created := created + 1;
            END LOOP;

            -- Retention is optional: the control plane's retention job passes NULL because it drops
            -- expired partitions itself, one at a time, with an audit record for each.
            IF p_retention_days IS NOT NULL THEN
                FOR victim IN
                    SELECT child.relname AS name
                      FROM pg_inherits
                      JOIN pg_class child  ON child.oid  = pg_inherits.inhrelid
                      JOIN pg_class parent ON parent.oid = pg_inherits.inhparent
                     WHERE parent.relname = p_parent
                       AND child.relname ~ ('^' || p_parent || '_p[0-9]{8}$')
                       AND to_date(right(child.relname, 8), 'YYYYMMDD')
                           < today_utc - p_retention_days
                LOOP
                    EXECUTE format('DROP TABLE public.%I', victim.name);
                END LOOP;
            END IF;

            RETURN created;
        END;
        $kyberware_fn$;

        COMMENT ON FUNCTION kyberware_partitions_maintain(text, int, int) IS
            'Daily partition maintenance for click_events and sdk_events: creates partitions
             p_days_ahead days ahead, adopts the earlier days since 1970 whose rows landed in the
             default partition (at most 100 in one call), and (unless p_retention_days is NULL)
             drops partitions older than p_retention_days.
             Called by the control plane retention job; the fallback when pg_partman is absent.';

        CREATE OR REPLACE FUNCTION kyberware_click_events_maintain(
            p_days_ahead     int DEFAULT 7,
            p_retention_days int DEFAULT 180)
        RETURNS int
        LANGUAGE sql
        SET search_path = pg_catalog, pg_temp
        AS $kyberware_fn$
            SELECT public.kyberware_partitions_maintain('click_events'::text, p_days_ahead, p_retention_days);
        $kyberware_fn$;

        COMMENT ON FUNCTION kyberware_click_events_maintain(int, int) IS
            'Fallback daily partition maintenance for click_events when pg_partman is absent.';

        CREATE OR REPLACE FUNCTION kyberware_sdk_events_maintain(
            p_days_ahead     int DEFAULT 7,
            p_retention_days int DEFAULT 180)
        RETURNS int
        LANGUAGE sql
        SET search_path = pg_catalog, pg_temp
        AS $kyberware_fn$
            SELECT public.kyberware_partitions_maintain('sdk_events'::text, p_days_ahead, p_retention_days);
        $kyberware_fn$;

        COMMENT ON FUNCTION kyberware_sdk_events_maintain(int, int) IS
            'Fallback daily partition maintenance for sdk_events when pg_partman is absent.';
        """;

    /// <summary>Drops the fallback maintenance functions.</summary>
    internal const string DropFallbackMaintenanceFunction = """
        DROP FUNCTION IF EXISTS kyberware_click_events_maintain(int, int);
        DROP FUNCTION IF EXISTS kyberware_sdk_events_maintain(int, int);
        DROP FUNCTION IF EXISTS kyberware_partitions_maintain(text, int, int);
        """;

    /// <summary>
    /// Hands <c>click_events</c> to pg_partman for daily partitions, seven days pre-created and a
    /// retention of one hundred and eighty days — and says clearly what happened when pg_partman is
    /// not there.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Three things can go wrong and all three are handled rather than allowed to abort the
    /// migration: the extension may not be available in the image, the migration role may not be
    /// allowed to create an extension, and the installed pg_partman may be version 4 rather than
    /// version 5, whose <c>create_parent</c> signature differs. In every case the operator gets a
    /// warning naming the exact remedy, and the fallback maintenance function is invoked so the
    /// table is usable immediately.
    /// </para>
    /// <para>
    /// The retention is a delete, not an archive: <c>retention_keep_table = false</c> drops the
    /// partition. Aggregated data has a longer life than raw click rows.
    /// </para>
    /// </remarks>
    internal const string ConfigurePartitioning = """
        DO $kyberware_partman$
        DECLARE
            partman_schema text;
            stream         text;
            handed_over    boolean;
        BEGIN
            SELECT nsp.nspname
              INTO partman_schema
              FROM pg_extension ext
              JOIN pg_namespace nsp ON nsp.oid = ext.extnamespace
             WHERE ext.extname = 'pg_partman';

            IF partman_schema IS NULL
               AND EXISTS (SELECT 1 FROM pg_available_extensions WHERE name = 'pg_partman')
            THEN
                BEGIN
                    EXECUTE 'CREATE SCHEMA IF NOT EXISTS partman';
                    EXECUTE 'CREATE EXTENSION pg_partman WITH SCHEMA partman';
                    partman_schema := 'partman';
                EXCEPTION WHEN insufficient_privilege THEN
                    RAISE WARNING
                        'pg_partman is available but this role may not CREATE EXTENSION. Ask a '
                        'superuser to run: CREATE SCHEMA IF NOT EXISTS partman; CREATE EXTENSION '
                        'pg_partman WITH SCHEMA partman;';
                END;
            END IF;

            IF partman_schema IS NULL THEN
                RAISE WARNING
                    'pg_partman is not installed, so functions of Kyberware create and drop the partitions of '
                    'click_events and sdk_events. The control plane calls them while its rollup and retention '
                    'workers run. If they do not run, schedule kyberware_click_events_maintain(7, 180) and '
                    'kyberware_sdk_events_maintain(7, 180) daily (cron or pg_cron) with the role that owns the '
                    'tables, or install pg_partman and re-run this migration to hand the tables over to it.';
                PERFORM kyberware_click_events_maintain(7, 180);
                PERFORM kyberware_sdk_events_maintain(7, 180);
                RETURN;
            END IF;

            FOREACH stream IN ARRAY ARRAY['click_events', 'sdk_events']
            LOOP
                handed_over := true;

                BEGIN
                    -- pg_partman 5.x: native partitioning only, no p_type argument.
                    EXECUTE format(
                        'SELECT %I.create_parent('
                        '  p_parent_table := %L,'
                        '  p_control      := %L,'
                        '  p_interval     := %L,'
                        '  p_premake      := 7)',
                        partman_schema, 'public.' || stream, 'occurred_at', '1 day');
                EXCEPTION
                    WHEN undefined_function OR invalid_parameter_value THEN
                        -- pg_partman 4.x: p_type is required and the interval is named.
                        EXECUTE format(
                            'SELECT %I.create_parent('
                            '  p_parent_table := %L,'
                            '  p_control      := %L,'
                            '  p_type         := %L,'
                            '  p_interval     := %L,'
                            '  p_premake      := 7)',
                            partman_schema, 'public.' || stream, 'occurred_at', 'native', 'daily');
                    WHEN unique_violation OR duplicate_table THEN
                        -- Already handed over by an earlier run of this migration.
                        NULL;
                    WHEN OTHERS THEN
                        -- Anything else: say exactly what pg_partman refused and why this matters,
                        -- then fall back rather than abort the migration. Silence here would leave
                        -- a partitioned table with no partitions, which rejects every insert.
                        handed_over := false;
                        -- RAISE understands only "%" placeholders, never format() directives such as
                        -- %L, so the quotes around the table name are written out.
                        RAISE WARNING
                            'pg_partman refused to take over % (%: %). Partitions will be '
                            'maintained by kyberware_partitions_maintain(''%'', 7, 180) instead; schedule it '
                            'daily. Fix the cause and re-run this migration to hand the table over.',
                            stream, SQLSTATE, SQLERRM, stream;
                END;

                IF NOT handed_over THEN
                    PERFORM kyberware_partitions_maintain(stream, 7, 180);
                    CONTINUE;
                END IF;

                EXECUTE format(
                    'UPDATE %I.part_config'
                    '   SET retention = %L,'
                    '       retention_keep_table = false,'
                    '       premake = 7'
                    ' WHERE parent_table = %L',
                    partman_schema, '180 days', 'public.' || stream);
            END LOOP;
        END;
        $kyberware_partman$;
        """;

    /// <summary>Removes the pg_partman configuration for both event streams, if there is one.</summary>
    internal const string RemovePartitioning = """
        DO $kyberware_partman$
        DECLARE
            partman_schema text;
        BEGIN
            SELECT nsp.nspname
              INTO partman_schema
              FROM pg_extension ext
              JOIN pg_namespace nsp ON nsp.oid = ext.extnamespace
             WHERE ext.extname = 'pg_partman';

            IF partman_schema IS NULL THEN
                RETURN;
            END IF;

            EXECUTE format(
                'DELETE FROM %I.part_config WHERE parent_table IN (%L, %L)',
                partman_schema, 'public.click_events', 'public.sdk_events');
        END;
        $kyberware_partman$;
        """;

    /// <summary>
    /// Lowers the autovacuum threshold on <c>links</c> so the covering resolve index stays usable
    /// for index-only scans.
    /// </summary>
    /// <remarks>
    /// <c>INCLUDE</c> makes the index covering, but an index-only scan still consults the
    /// visibility map, and a stale map sends the planner back to the heap — at which point the
    /// resolve latency budget no longer holds. Vacuuming after two per cent of the table has
    /// changed, rather than the default twenty, keeps the map fresh. Verify it with
    /// <c>EXPLAIN (ANALYZE, BUFFERS)</c>, do not assume it.
    /// </remarks>
    internal const string TuneLinksAutovacuum = """
        ALTER TABLE links SET (autovacuum_vacuum_scale_factor = 0.02);
        """;

    /// <summary>Restores the default autovacuum threshold on <c>links</c>.</summary>
    internal const string ResetLinksAutovacuum = """
        ALTER TABLE links RESET (autovacuum_vacuum_scale_factor);
        """;
}
