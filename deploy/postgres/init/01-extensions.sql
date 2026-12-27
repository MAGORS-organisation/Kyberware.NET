-- ============================================================================
-- Kyberware — extensions. Runs once, on first initialisation of an empty data directory,
-- as POSTGRES_USER (a superuser in the official image) connected to POSTGRES_DB.
--
-- citext: case-insensitive host names and slugs (links.slug, app_domains.host — see the
-- InitialSchema migration in src/Kyberware.Persistence/Migrations). The EF Core migration also declares
-- it (HasPostgresExtension), so this is belt and braces for a role that later loses CREATE.
-- ============================================================================
CREATE EXTENSION IF NOT EXISTS citext;

-- ----------------------------------------------------------------------------
-- pg_partman — daily click_events partitions and 180-day retention.
--
-- The OFFICIAL postgres image does NOT contain pg_partman, so this block is guarded: it installs
-- the extension when the server has it available and only warns when it has not. Options:
--   * deploy/docker/Dockerfile.postgres  — postgres:19 plus the PGDG postgresql-19-partman
--     package (POSTGRES_IMAGE=kyberware-postgres:19 in .env);
--   * an image that ships it (ghcr.io/dbsystel/postgresql-partman, CrunchyData) or a managed
--     service that offers it (RDS, Aurora, Azure Flexible Server, Cloud SQL);
--   * nothing — the InitialSchema migration (KyberwarePostgresScripts.ConfigurePartitioning) detects
--     the absence at migration time, raises a WARNING, and installs kyberware_click_events_maintain()
--     and kyberware_sdk_events_maintain() — plain-SQL functions that pre-create 7 days of partitions and
--     drop those older than the retention. While the rollup and retention workers of kyberware-control
--     run, they do the same with two functions of their own. If they do not run, call the two functions
--     daily (pg_cron or a cron job) with the role that owns the tables.
--
-- Schema `partman` is what the migration looks for (it reads pg_extension for the installed
-- schema, so any schema works, but `partman` is the convention it creates itself).
-- ----------------------------------------------------------------------------
DO $kyberware_init$
BEGIN
    IF EXISTS (SELECT 1 FROM pg_available_extensions WHERE name = 'pg_partman') THEN
        EXECUTE 'CREATE SCHEMA IF NOT EXISTS partman';
        EXECUTE 'CREATE EXTENSION IF NOT EXISTS pg_partman WITH SCHEMA partman';
        RAISE NOTICE 'kyberware: pg_partman installed into schema partman';
    ELSE
        RAISE WARNING 'kyberware: pg_partman is not available in this PostgreSQL image; click_events and '
                      'sdk_events partitions will be maintained by the fallback functions the '
                      'migration installs (kyberware_click_events_maintain, kyberware_sdk_events_maintain). '
                      'See deploy/postgres/init/01-extensions.sql.';
    END IF;
END
$kyberware_init$;
