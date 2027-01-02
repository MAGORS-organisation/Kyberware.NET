namespace Kyberware.Persistence.Sql;

/// <summary>
/// The rights of the two services in the database, for an installation in which each service has a PostgreSQL role of its
/// own.
/// </summary>
/// <remarks>
/// <para>
/// The scripts get the names of the roles as settings of the transaction (<c>set_config</c>), because neither a
/// <c>DO</c> block nor a <c>GRANT</c> takes a parameter.
/// </para>
/// <para>
/// They run with the rights of the owner, and a service can have the right to create an object in <c>public</c>. PostgreSQL prefers
/// a function or an operator with the exact types of its arguments, also to one of its own. Therefore <see cref="FixSearchPath"/>
/// comes first in the transaction, and each name of the schema <c>public</c> is complete.
/// </para>
/// </remarks>
internal static class KyberwareRoleScripts
{
    /// <summary>Until the end of the transaction, a name without a schema finds only what PostgreSQL brings with it.</summary>
    internal const string FixSearchPath = "SET LOCAL search_path = pg_catalog, pg_temp";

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
    /// use. It takes each other right on a table of the schema <c>public</c> away, also on the partitions that come later,
    /// and the right to create an object in the database. A service with an empty setting uses the owner of the tables, and
    /// the script leaves it out.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The list has the rights that the statements of a service need, and no more. A new table, or a new kind of statement,
    /// needs an entry here: the integration tests run both services with these roles, so they fail without it, and their
    /// message names the statement. Take a right away only one release after the last statement that needs it: during an
    /// upgrade, and after a way back, the services of the previous release work with the rights of the new one.
    /// </para>
    /// <para>
    /// There are no default privileges (<c>ALTER DEFAULT PRIVILEGES</c>), and the script takes them away when an operator gave
    /// them to a role of a service. They also apply to each new partition of an event table, and the edge node could then
    /// read clicks, and the control plane change and delete them. A new table gets its rights from this list, because the
    /// script runs after each run of the migration bundle.
    /// </para>
    /// </remarks>
    internal const string SetRights = RightsUpToTheList + Rights + RightsAfterTheList;

    private const string RightsUpToTheList = $"""
        DO $kyberware_rights$
        DECLARE
            edge_role     text := nullif(current_setting('kyberware.edge_role', true), '');
            control_role  text := nullif(current_setting('kyberware.control_role', true), '');
            has_functions boolean := to_regprocedure('public.kyberware_event_partitions_create()') IS NOT NULL;
            -- Only the control plane calls them.
            functions     text := 'public.kyberware_uuidv7(), public.kyberware_platform_of(text, text), '
                                  'public.kyberware_event_partitions_create(), public.kyberware_event_partition_drop(text, text)';
            role_name     text;
            entry         record;
            others        record;
        BEGIN
            -- A dump without privileges loses this, and everybody can call a function without it.
            IF has_functions THEN
                REVOKE ALL ON FUNCTION public.kyberware_event_partitions_create(),
                                       public.kyberware_event_partition_drop(text, text) FROM PUBLIC;
            END IF;

            FOREACH role_name IN ARRAY array_remove(ARRAY[edge_role, control_role], NULL)
            LOOP
                -- An owner can do everything, whatever this script takes away. Before 1.0.0-b1, a control plane with a role
                -- of its own made the analytics tables itself, so they belong to this role.
                SELECT part.name, part.owner AS owner_id, quote_ident(pg_get_userbyid(part.owner)) AS owner
                  INTO entry
                  FROM (SELECT format('database %I', datname), datdba FROM pg_database WHERE datname = current_database()
                        UNION ALL
                        SELECT 'schema public', nspowner FROM pg_namespace WHERE nspname = 'public'
                        UNION ALL
                        SELECT format('table %I', relname), relowner
                          FROM pg_class
                         WHERE relnamespace = 'public'::regnamespace AND relkind IN ('r', 'p')
                        UNION ALL
                        SELECT format('function %I', proname), proowner
                          FROM pg_proc
                         WHERE pronamespace = 'public'::regnamespace) AS part (name, owner)
                 WHERE pg_has_role(role_name, part.owner, 'MEMBER')
                 ORDER BY part.name
                 LIMIT 1;

                IF FOUND THEN
                    -- REASSIGN OWNED gives each object of the role to the owner of the tables, also one in a different schema. Its code
                    -- could then run with the rights of the owner. Thus the message has this statement only when the role owns nothing
                    -- else than what Kyberware makes.
                    SELECT count(*) AS number,
                           string_agg(other.name, ', ' ORDER BY other.place) FILTER (WHERE other.place <= 10) AS names
                      INTO others
                      FROM (SELECT object.type || ' ' || object.identity AS name,
                                   row_number() OVER (ORDER BY object.type, object.identity) AS place
                              FROM (SELECT classid, objid, objsubid
                                      FROM pg_shdepend
                                     WHERE refclassid = 'pg_authid'::regclass AND refobjid = entry.owner_id AND deptype = 'o'
                                       AND dbid IN (0, (SELECT oid FROM pg_database WHERE datname = current_database()))
                                       -- REASSIGN OWNED does not change these two.
                                       AND classid NOT IN ('pg_default_acl'::regclass, 'pg_user_mapping'::regclass)
                                    UNION ALL
                                    -- A rule runs with the rights of the owner of its table. Kyberware has none.
                                    SELECT 'pg_rewrite'::regclass, r.oid, 0
                                      FROM pg_rewrite r
                                      JOIN pg_class c ON c.oid = r.ev_class
                                     WHERE c.relowner = entry.owner_id AND c.relkind IN ('r', 'p')) AS held
                             CROSS JOIN pg_identify_object(held.classid, held.objid, held.objsubid) AS object
                             WHERE object.identity IS NOT NULL
                               AND NOT CASE held.classid
                                   WHEN 'pg_database'::regclass THEN
                                       held.objid = (SELECT oid FROM pg_database WHERE datname = current_database())
                                   WHEN 'pg_namespace'::regclass THEN held.objid = 'public'::regnamespace
                                   -- No other statement than REASSIGN OWNED can change the owner of an extension. The list has each of its
                                   -- functions too, if the role owns it.
                                   WHEN 'pg_extension'::regclass THEN EXISTS (
                                       SELECT FROM pg_extension e WHERE e.oid = held.objid AND e.extname = 'citext')
                                   -- The control plane of an earlier release made it too, and the role can have changed its code.
                                   WHEN 'pg_proc'::regclass THEN EXISTS (
                                       SELECT FROM pg_proc p
                                         JOIN pg_language l ON l.oid = p.prolang
                                        WHERE p.oid = held.objid
                                          AND p.oid = to_regprocedure('public.kyberware_platform_of(text, text)')
                                          AND l.lanname = 'sql' AND NOT p.prosecdef AND p.proconfig IS NULL
                                          AND replace(p.prosrc, E'\r', '') = replace(current_setting('kyberware.platform_of'), E'\r', ''))
                                   -- A table of Kyberware, a partition of it, or the sequence of one of its columns.
                                   WHEN 'pg_class'::regclass THEN EXISTS (
                                       SELECT FROM pg_class c
                                         LEFT JOIN pg_depend d ON c.relkind = 'S' AND d.classid = 'pg_class'::regclass AND d.objid = c.oid
                                                              AND d.refclassid = 'pg_class'::regclass AND d.deptype IN ('a', 'i')
                                         JOIN pg_class t ON t.oid = coalesce(pg_partition_root(coalesce(d.refobjid, c.oid)), d.refobjid, c.oid)
                                        WHERE c.oid = held.objid AND c.relkind IN ('r', 'p', 'S')
                                          AND t.relnamespace = 'public'::regnamespace AND t.relkind IN ('r', 'p')
                                          AND t.relname IN (SELECT '{KyberwarePersistenceOptions.MigrationsHistoryTable}'
                                                            UNION ALL
                                                            SELECT list.table_name
                                                              FROM (VALUES {Rights}) AS list (service, table_name, rights)))
                                   ELSE false
                               END) AS other;

                    IF others.number > 0 THEN
                        RAISE EXCEPTION
                            'The role % can change the %, because this belongs to the role %. This role also owns other objects (%): %. A '
                            'person who took control of the service can have made them. Ask an administrator of the PostgreSQL server to look '
                            'at each one in the database %. If Kyberware did not make it, drop it, or give it to a role that no service uses. '
                            'If Kyberware made it, change its owner to %.',
                            role_name, entry.name, entry.owner, others.number,
                            others.names || CASE WHEN others.number > 10 THEN ', and more' ELSE '' END,
                            current_database(), quote_ident(current_user);
                    END IF;

                    RAISE EXCEPTION
                        'The role % can change the %, because this belongs to the role %. Ask an administrator of the PostgreSQL '
                        'server to run in the database %: REASSIGN OWNED BY % TO %;',
                        role_name, entry.name, entry.owner, current_database(), entry.owner, quote_ident(current_user);
                END IF;

                IF NOT has_database_privilege(role_name, current_database(), 'CONNECT') THEN
                    EXECUTE format('GRANT CONNECT ON DATABASE %I TO %I', current_database(), role_name);
                END IF;

                IF NOT has_schema_privilege(role_name, 'public', 'USAGE') THEN
                    EXECUTE format('GRANT USAGE ON SCHEMA public TO %I', role_name);
                END IF;

                -- A role that can create an object can put it in front of one that the owner uses. An operator can have given
                -- this right to the role, for example for the analytics tables. In a database from PostgreSQL 14 or earlier,
                -- everybody has it.
                FOR entry IN
                    SELECT place.name, place.owner, held.grantor,
                           CASE held.grantee WHEN 0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(held.grantee)) END AS holder
                      FROM (SELECT format('DATABASE %I', datname), datdba, datacl FROM pg_database WHERE datname = current_database()
                            UNION ALL
                            SELECT 'SCHEMA public', nspowner, nspacl FROM pg_namespace WHERE nspname = 'public') AS place (name, owner, acl)
                     CROSS JOIN aclexplode(place.acl) AS held
                     WHERE held.privilege_type = 'CREATE'
                       AND (held.grantee = 0 OR pg_has_role(role_name, held.grantee, 'MEMBER'))
                LOOP
                    IF entry.holder = quote_ident(role_name) AND entry.grantor = entry.owner AND pg_has_role(entry.owner, 'USAGE') THEN
                        EXECUTE format('REVOKE CREATE ON %s FROM %s', entry.name, entry.holder);
                    ELSE
                        RAISE WARNING
                            'The role % can create objects of its own, because % has this right. Ask an administrator of the '
                            'PostgreSQL server to run in the database %: REVOKE CREATE ON % FROM %;',
                            role_name, entry.holder, current_database(), entry.name, entry.holder;
                    END IF;
                END LOOP;

                -- The control plane makes the partition of a new day after this script. The new table also gets the default
                -- privileges of the role that owns the function.
                FOR entry IN
                    SELECT DISTINCT
                           format('FOR ROLE %I', pg_get_userbyid(rule.defaclrole))
                               || CASE rule.defaclnamespace WHEN 0 THEN '' ELSE ' IN SCHEMA public' END AS place,
                           CASE held.grantee WHEN 0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(held.grantee)) END AS holder
                      FROM pg_proc creator
                      JOIN pg_default_acl rule ON rule.defaclrole = creator.proowner
                     CROSS JOIN aclexplode(rule.defaclacl) AS held
                     WHERE creator.oid = to_regprocedure('public.kyberware_event_partitions_create()')
                       AND rule.defaclobjtype = 'r'
                       AND rule.defaclnamespace IN (0, 'public'::regnamespace)
                       AND (held.grantee = 0 OR pg_has_role(role_name, held.grantee, 'MEMBER'))
                LOOP
                    IF entry.holder = quote_ident(role_name) THEN
                        EXECUTE format('ALTER DEFAULT PRIVILEGES %s REVOKE ALL ON TABLES FROM %s', entry.place, entry.holder);
                    ELSE
                        RAISE WARNING
                            'The role % gets rights on each new partition of the event tables, because % has default privileges. Ask '
                            'an administrator of the PostgreSQL server to run in the database %: ALTER DEFAULT PRIVILEGES % REVOKE ALL '
                            'ON TABLES FROM %;',
                            role_name, entry.holder, current_database(), entry.place, entry.holder;
                    END IF;
                END LOOP;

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

                IF has_functions THEN
                    EXECUTE format('REVOKE ALL ON FUNCTION %s FROM %I', functions, role_name);
                END IF;
            END LOOP;

            FOR entry IN
                SELECT list.*, c.relowner
                  FROM (VALUES

        """;

    /// <summary>Each table, with the rights of the service on it. The names are also the ones that the script knows as tables of Kyberware.</summary>
    private const string Rights = """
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
        """;

    private const string RightsAfterTheList = """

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

            -- A role can have more rights than the list gives it: through PUBLIC, through a role that it is a member of, or from
            -- a role that is not the owner of the table. This script cannot take them away.
            FOR entry IN
                SELECT DISTINCT ON (r.rolname) r.rolname, c.relname
                  FROM pg_roles r
                 CROSS JOIN pg_class c
                 CROSS JOIN unnest(ARRAY['SELECT', 'INSERT', 'UPDATE', 'DELETE', 'TRUNCATE']) AS verb (name)
                 WHERE r.rolname IN (edge_role, control_role)
                   AND c.relnamespace = 'public'::regnamespace
                   AND c.relkind IN ('r', 'p')
                   AND has_table_privilege(r.oid, c.oid, verb.name)
                   AND NOT EXISTS (SELECT FROM aclexplode(c.relacl) held
                                    WHERE held.grantee = r.oid AND held.grantor = c.relowner AND held.privilege_type = verb.name)
                 ORDER BY r.rolname, c.relname
            LOOP
                RAISE WARNING
                    'The role % has more rights than its service needs, for example on the table %, through PUBLIC or through another role',
                    entry.rolname, entry.relname;
            END LOOP;

            IF control_role IS NOT NULL AND has_functions THEN
                EXECUTE format('GRANT EXECUTE ON FUNCTION %s TO %I', functions, control_role);
            END IF;
        END;
        $kyberware_rights$;
        """;
}
