namespace Kyberware.Persistence.Sql;

/// <summary>
/// The two functions with which the control plane creates and drops the daily partitions of the event tables.
/// </summary>
/// <remarks>
/// <para>
/// Only the owner of a table can create, detach or drop a partition of it, and the control plane does not own the
/// tables. Therefore the two functions run with the rights of the role that created them (<c>SECURITY DEFINER</c>), and
/// each one does one fixed thing: the caller cannot select the number of days, and cannot drop a partition with an
/// event of the last day.
/// </para>
/// <para>
/// The caller calls the first function until it returns 0. It first creates the missing partitions of the next days. Then each
/// call moves the events of one earlier day out of the default partition. A call locks the tables of the events, and an edge
/// node drops a batch of clicks that waits for 10 seconds. Thus a call waits for its lock for 5 seconds only, because each
/// writer then waits behind it, for example while a backup runs. The caller of the second function sets the same limit.
/// </para>
/// <para>
/// A function of this kind must not use an object that its caller can put in front of the real one. Hence the fixed
/// <c>search_path</c> with <c>pg_temp</c> at the end, and the schema before each table name. Each argument of a function
/// in <c>public</c> has its exact type: in a database from PostgreSQL 14 or earlier, everybody can create a function there,
/// and PostgreSQL prefers one with a parameter of the type <c>text</c> for an argument without a type. PostgreSQL also
/// lets everybody call a new function, so this right goes away in the same transaction.
/// </para>
/// </remarks>
internal static class KyberwarePartitionScripts
{
    /// <summary>Creates the two functions, for their owner only.</summary>
    internal const string CreatePartitionFunctions = """
        CREATE OR REPLACE FUNCTION kyberware_event_partitions_create()
        RETURNS int
        LANGUAGE sql
        SECURITY DEFINER
        SET search_path = pg_catalog, pg_temp
        SET lock_timeout = '5s'
        AS $kyberware_fn$
            SELECT public.kyberware_partitions_maintain('click_events'::text, 7::int, NULL::int)
                 + public.kyberware_partitions_maintain('sdk_events'::text, 7::int, NULL::int);
        $kyberware_fn$;

        COMMENT ON FUNCTION kyberware_event_partitions_create() IS
            'Creates the partitions of click_events and sdk_events for the next 7 days, with the rights of the owner.
             When none is missing, it moves the events of one earlier day from the default partition to a partition of
             their own. Returns how many partitions it created. The rollup and the retention worker of the control plane
             call it until it returns 0.';

        CREATE OR REPLACE FUNCTION kyberware_event_partition_drop(p_parent text, p_partition text)
        RETURNS boolean
        LANGUAGE plpgsql
        SECURITY DEFINER
        SET search_path = pg_catalog, pg_temp
        SET timezone = 'UTC'
        SET datestyle = 'ISO'
        AS $kyberware_fn$
        DECLARE
            bound       text;
            upper_bound timestamptz;
        BEGIN
            IF p_parent IS NULL OR p_parent NOT IN ('click_events', 'sdk_events') THEN
                RAISE EXCEPTION 'kyberware_event_partition_drop: % is not one of the Kyberware event streams', p_parent;
            END IF;

            SELECT pg_get_expr(child.relpartbound, child.oid)
              INTO bound
              FROM pg_inherits
              JOIN pg_class child ON child.oid = pg_inherits.inhrelid
             WHERE pg_inherits.inhparent = to_regclass('public.' || quote_ident(p_parent))
               AND child.relnamespace = 'public'::regnamespace
               AND child.relname = p_partition;

            IF NOT FOUND THEN
                RETURN false;
            END IF;

            -- The default partition and a partition without an upper end have another text, and thus no upper bound.
            upper_bound := (regexp_match(bound, '^FOR VALUES FROM \(''[^'']+''\) TO \(''([^'']+)''\)$'))[1]::timestamptz;

            -- The shortest retention is one day (Kyberware:Privacy:Retention:RawDays).
            IF upper_bound IS NULL OR upper_bound > now() - interval '1 day' THEN
                RAISE EXCEPTION 'kyberware_event_partition_drop: % can have events of the last day', p_partition;
            END IF;

            EXECUTE format('ALTER TABLE public.%I DETACH PARTITION public.%I', p_parent, p_partition);
            EXECUTE format('DROP TABLE public.%I', p_partition);

            RETURN true;
        END;
        $kyberware_fn$;

        COMMENT ON FUNCTION kyberware_event_partition_drop(text, text) IS
            'Detaches and drops one partition of click_events or sdk_events, with the rights of the owner. Refuses a
             partition that can have an event of the last day. Returns false when there is no such partition. The
             retention worker of the control plane calls it.';

        REVOKE ALL ON FUNCTION kyberware_event_partitions_create() FROM PUBLIC;
        REVOKE ALL ON FUNCTION kyberware_event_partition_drop(text, text) FROM PUBLIC;
        """;

    /// <summary>Drops the two functions.</summary>
    internal const string DropPartitionFunctions = """
        DROP FUNCTION IF EXISTS kyberware_event_partitions_create();
        DROP FUNCTION IF EXISTS kyberware_event_partition_drop(text, text);
        """;
}
