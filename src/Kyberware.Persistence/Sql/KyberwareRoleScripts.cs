namespace Kyberware.Persistence.Sql;

/// <summary>
/// The rights of the two services in the database, for an installation in which each service has a PostgreSQL role of its
/// own.
/// </summary>
/// <remarks>
/// The scripts get the names of the roles as settings of the transaction (<c>set_config</c>), because neither a
/// <c>DO</c> block nor a <c>GRANT</c> takes a parameter.
/// </remarks>
internal static class KyberwareRoleScripts
{
    /// <summary>
    /// Creates the role <c>kyberware.role</c>, or changes its password when it exists.
    /// </summary>
    internal const string CreateRole = """
        DO $kyberware_role$
        DECLARE
            role_name text := current_setting('kyberware.role');
            verifier  text := current_setting('kyberware.role_verifier');
        BEGIN
            IF EXISTS (SELECT FROM pg_roles WHERE rolname = role_name) THEN
                EXECUTE format('ALTER ROLE %I PASSWORD %L', role_name, verifier);
            ELSE
                EXECUTE format('CREATE ROLE %I LOGIN PASSWORD %L', role_name, verifier);
                EXECUTE format('COMMENT ON ROLE %I IS %L', role_name, current_setting('kyberware.role_note'));
            END IF;
        END;
        $kyberware_role$;
        """;

    /// <summary>
    /// Gives the roles <c>kyberware.edge_role</c> and <c>kyberware.control_role</c> exactly the rights that the services
    /// use, and takes each other right on a table of the schema <c>public</c> away. A service with an empty setting uses
    /// the owner of the tables, and the script leaves it out.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The list has the rights that the statements of a service need, and no more. A new table, or a new kind of statement,
    /// needs an entry here: the integration tests run both services with these roles, so they fail without it, and their
    /// message names the statement. Take a right away only one release after the last statement that needs it: during an
    /// upgrade, and after a way back, the services of the previous release work with the rights of the new one.
    /// </para>
    /// <para>
    /// There are no default privileges (<c>ALTER DEFAULT PRIVILEGES</c>). They also apply to each new partition of an
    /// event table, and the control plane could then change and delete click events. A new table gets its rights from
    /// this list, because the script runs after each run of the migration bundle.
    /// </para>
    /// </remarks>
    internal const string SetRights = """
        DO $kyberware_rights$
        DECLARE
            edge_role    text := nullif(current_setting('kyberware.edge_role', true), '');
            control_role text := nullif(current_setting('kyberware.control_role', true), '');
            role_name    text;
            entry        record;
        BEGIN
            -- A dump without privileges loses this, and everybody can call a function without it.
            IF to_regprocedure('public.kyberware_event_partitions_create()') IS NOT NULL THEN
                REVOKE ALL ON FUNCTION public.kyberware_event_partitions_create(),
                                       public.kyberware_event_partition_drop(text, text) FROM PUBLIC;
            END IF;

            FOREACH role_name IN ARRAY array_remove(ARRAY[edge_role, control_role], NULL)
            LOOP
                IF NOT has_database_privilege(role_name, current_database(), 'CONNECT') THEN
                    EXECUTE format('GRANT CONNECT ON DATABASE %I TO %I', current_database(), role_name);
                END IF;

                IF NOT has_schema_privilege(role_name, 'public', 'USAGE') THEN
                    EXECUTE format('GRANT USAGE ON SCHEMA public TO %I', role_name);
                END IF;

                IF has_schema_privilege(role_name, 'public', 'CREATE') THEN
                    RAISE WARNING
                        'The role % can create tables in the schema public, because PostgreSQL 14 and earlier gave this '
                        'right to everybody. Ask the owner of the schema to run: REVOKE CREATE ON SCHEMA public FROM PUBLIC;',
                        role_name;
                END IF;

                -- Partitions too: a service reaches them only through their parent.
                FOR entry IN
                    SELECT c.relname
                      FROM pg_class c
                      JOIN pg_roles r ON r.rolname = role_name
                     WHERE c.relnamespace = 'public'::regnamespace
                       AND c.relkind IN ('r', 'p')
                       AND pg_has_role(c.relowner, 'USAGE')
                       AND (EXISTS (SELECT FROM aclexplode(c.relacl) held WHERE held.grantee = r.oid)
                            OR EXISTS (SELECT FROM pg_attribute a, aclexplode(a.attacl) held
                                        WHERE a.attrelid = c.oid AND held.grantee = r.oid))
                LOOP
                    EXECUTE format('REVOKE ALL ON TABLE public.%I FROM %I', entry.relname, role_name);
                END LOOP;
            END LOOP;

            FOR entry IN
                SELECT list.*, c.relowner
                  FROM (VALUES
                    -- On a cache miss, the edge node reads five tables. It writes click events and claim codes.
                    ('edge', 'links',                        'SELECT'),
                    ('edge', 'domains',                      'SELECT'),
                    ('edge', 'tenants',                      'SELECT'),
                    ('edge', 'apps',                         'SELECT'),
                    ('edge', 'app_domains',                  'SELECT'),
                    ('edge', 'click_events',                 'INSERT'),
                    -- It cannot read which click or which link a claim code belongs to.
                    ('edge', 'claim_codes',                  'INSERT (id, tenant_id, code_hash, click_id, link_id, expires_at, created_at), '
                                                             'SELECT (tenant_id, code_hash, expires_at, consumed_at), '
                                                             'UPDATE (click_id, link_id, expires_at, created_at, consumed_at)'),

                    ('control', 'tenants',                   'SELECT, INSERT, UPDATE'),
                    ('control', 'domains',                   'SELECT, INSERT, UPDATE, DELETE'),
                    ('control', 'domain_verifications',      'SELECT, INSERT'),
                    ('control', 'apps',                      'SELECT, INSERT, UPDATE, DELETE'),
                    ('control', 'app_domains',               'SELECT, INSERT, DELETE'),
                    ('control', 'campaigns',                 'SELECT, INSERT, UPDATE, DELETE'),
                    ('control', 'links',                     'SELECT, INSERT, UPDATE, DELETE'),
                    ('control', 'link_versions',             'SELECT, INSERT'),
                    ('control', 'slug_sequences',            'SELECT, INSERT'),
                    ('control', 'api_keys',                  'SELECT, INSERT, UPDATE'),
                    ('control', 'sdk_keys',                  'SELECT, INSERT, UPDATE'),
                    ('control', 'signing_keys',              'SELECT, INSERT, UPDATE, DELETE'),
                    ('control', 'webhook_subscriptions',     'SELECT, INSERT, UPDATE'),
                    ('control', 'webhook_deliveries',        'SELECT, INSERT, UPDATE'),
                    ('control', 'installs',                  'SELECT, INSERT, UPDATE, DELETE'),
                    ('control', 'attributions',              'SELECT, INSERT, UPDATE, DELETE'),
                    ('control', 'claim_codes',               'SELECT, INSERT, UPDATE, DELETE'),
                    ('control', 'click_login_hints',         'SELECT, INSERT, DELETE'),
                    ('control', 'abuse_reports',             'SELECT, INSERT, UPDATE'),
                    ('control', 'idempotency_records',       'SELECT, INSERT, UPDATE, DELETE'),
                    -- Nobody changes or deletes an entry.
                    ('control', 'audit_log',                 'SELECT, INSERT'),
                    -- Only the edge node writes click events. The retention worker removes the network prefix.
                    ('control', 'click_events',              'SELECT, UPDATE (ip_prefix)'),
                    ('control', 'sdk_events',                'SELECT, INSERT, DELETE'),
                    ('control', 'click_rollup_hourly',       'SELECT, INSERT, UPDATE, DELETE'),
                    ('control', 'click_rollup_daily',        'SELECT, INSERT, UPDATE, DELETE'),
                    ('control', 'install_rollup_hourly',     'SELECT, INSERT, UPDATE, DELETE'),
                    ('control', 'install_rollup_daily',      'SELECT, INSERT, UPDATE, DELETE'),
                    ('control', 'attribution_quality_daily', 'SELECT, INSERT, UPDATE, DELETE'),
                    ('control', 'analytics_rollup_state',    'SELECT, INSERT, UPDATE'),
                    ('control', 'analytics_retention_runs',  'INSERT')
                  ) AS list (service, table_name, rights)
                  JOIN pg_class c ON c.oid = to_regclass('public.' || quote_ident(list.table_name))
            LOOP
                role_name := CASE entry.service WHEN 'edge' THEN edge_role ELSE control_role END;
                CONTINUE WHEN role_name IS NULL;

                -- PostgreSQL gives only a warning when this role may not grant, and the service then fails later.
                IF NOT pg_has_role(entry.relowner, 'USAGE') THEN
                    RAISE EXCEPTION 'The table % belongs to the role %, so % cannot give a right on it',
                        entry.table_name, pg_get_userbyid(entry.relowner), current_user;
                END IF;

                EXECUTE format('GRANT %s ON TABLE public.%I TO %I', entry.rights, entry.table_name, role_name);
            END LOOP;

            -- A role can have more rights through PUBLIC, or through a role that it is a member of. One table for each
            -- service shows it, because the list above gives none of these rights.
            FOREACH role_name IN ARRAY array_remove(ARRAY[
                CASE WHEN has_table_privilege(edge_role, to_regclass('public.api_keys'), 'SELECT, INSERT, UPDATE, DELETE') THEN edge_role END,
                CASE WHEN has_table_privilege(control_role, to_regclass('public.audit_log'), 'UPDATE, DELETE') THEN control_role END], NULL)
            LOOP
                RAISE WARNING
                    'The role % has more rights than its service needs, through PUBLIC or through a role that it is a member of',
                    role_name;
            END LOOP;

            IF control_role IS NOT NULL
               AND to_regprocedure('public.kyberware_event_partitions_create()') IS NOT NULL
            THEN
                EXECUTE format(
                    'GRANT EXECUTE ON FUNCTION public.kyberware_uuidv7(), public.kyberware_platform_of(text, text), '
                    'public.kyberware_event_partitions_create(), public.kyberware_event_partition_drop(text, text) TO %I',
                    control_role);
            END IF;
        END;
        $kyberware_rights$;
        """;
}
