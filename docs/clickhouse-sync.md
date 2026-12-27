# ClickHouse Analytics Synchronization (Experimental)

**Target audience:** System Administrators and Data Engineers

**Prerequisites:**
- A running Kyberware deployment (`1.0.0-a3`) with PostgreSQL 16 or newer (`postgres:19` by default).
- ClickHouse Server 24.3 or newer reachable from `kyberware-control` over HTTP (`8123/TCP`).
- Network connectivity from ClickHouse (or your CDC worker) to PostgreSQL (`5432/TCP`).

> **NOTICE — Experimental Query-Only Provider:** Kyberware writes all raw analytics data (`click_events`, `sdk_events`, `installs`, `attributions`, and `links`) to PostgreSQL first. When you select the ClickHouse provider, `kyberware-control` executes analytical queries against ClickHouse as a read-only replica (`ClickHouseEventSink` is not registered for writes).

> **NOTICE — Why Not `MaterializedPostgreSQL` Directly:** ClickHouse's experimental `MaterializedPostgreSQL` database engine does not replicate PostgreSQL declarative range-partitioned parent tables (`click_events` and `sdk_events` use `PARTITION BY RANGE (occurred_at)`), and auto-generated mirror tables omit Kyberware's materialized `click_events.platform` column and renamed `sdk_events` columns (`event_type` → `type`, `event_name` → `name`, `event_value` → `value`). Always create the tables from Kyberware's embedded ClickHouse schema first, then synchronize into them using **Option A** (native ClickHouse refresh, no broker) or **Option B** (continuous WAL CDC).

---

## 1. Create the ClickHouse Target Schema

`ClickHouseClickAnalyticsStore` queries five tables defined in [`src/Kyberware.Analytics.ClickHouse/Sql/001_clickhouse_schema.sql`](../src/Kyberware.Analytics.ClickHouse/Sql/001_clickhouse_schema.sql): `click_events` (`MergeTree` with a materialized `platform` column and `TTL`), `sdk_events` (`MergeTree` with `TTL`), `installs` (`ReplacingMergeTree`), `attributions` (`ReplacingMergeTree`), and `links` (`ReplacingMergeTree`).

1. Create the target database on your ClickHouse server:
   ```sql
   CREATE DATABASE IF NOT EXISTS kyberware_analytics;
   ```
2. Replace `{{RAW_RETENTION_DAYS}}` in `src/Kyberware.Analytics.ClickHouse/Sql/001_clickhouse_schema.sql` with your raw retention window in days (default `30`, matching `Kyberware:Privacy:Retention:RawDays`) and apply the script to `kyberware_analytics`:
   ```sh
   sed 's/{{RAW_RETENTION_DAYS}}/30/g' src/Kyberware.Analytics.ClickHouse/Sql/001_clickhouse_schema.sql \
     | clickhouse-client --database kyberware_analytics --multiquery
   ```
3. **Verification:** Run `SHOW TABLES FROM kyberware_analytics;` in `clickhouse-client` and confirm that `attributions`, `click_events`, `installs`, `links`, and `sdk_events` exist.

---

## 2. Synchronize Data from PostgreSQL to ClickHouse

Choose **Option A** for simple deployments without external brokers (up to roughly 5–10 million events in the retention window), or **Option B** for continuous low-latency streaming above 50 million events per month.

### Option A: Zero-Broker Sync with ClickHouse Refreshable Materialized Views

This option uses read-only projection views in PostgreSQL (which normalize types, cast `bytea`/`inet`/`jsonb`, map `event_type` → `type`, and hide non-analytical columns such as `target_url` and `login_key_hash`) together with ClickHouse's built-in `postgresql(...)` table function and Refreshable Materialized Views. Because each refresh atomically swaps the target table, deletions from `kyberware privacy erase <install-id>` propagate automatically on the next refresh cycle.

#### Step A1: Create Read-Only Projection Views in PostgreSQL

1. Connect to PostgreSQL as an administrative user and create a dedicated schema, role, and five projection views:
   ```sql
   CREATE SCHEMA IF NOT EXISTS clickhouse_sync;

   CREATE ROLE clickhouse_sync WITH LOGIN PASSWORD 'REPLACE_WITH_STRONG_PASSWORD';
   GRANT CONNECT ON DATABASE kyberware TO clickhouse_sync;
   GRANT USAGE ON SCHEMA clickhouse_sync TO clickhouse_sync;

   CREATE OR REPLACE VIEW clickhouse_sync.v_click_events AS
   SELECT
       id,
       occurred_at,
       tenant_id,
       link_id,
       click_id,
       COALESCE(upper(encode(ip_hash, 'hex')), '') AS ip_hash,
       COALESCE(ip_prefix::text, '')               AS ip_prefix,
       COALESCE(ua_family, '')                     AS ua_family,
       COALESCE(os_family, '')                     AS os_family,
       COALESCE(os_version, '')                    AS os_version,
       COALESCE(device_class, '')                  AS device_class,
       COALESCE(btrim(country), '')                AS country,
       COALESCE(region, '')                        AS region,
       COALESCE(language, '')                      AS language,
       COALESCE(referrer_host, '')                 AS referrer_host,
       COALESCE(channel, '')                       AS channel,
       decision,
       COALESCE(ab_bucket, -1::smallint)           AS ab_bucket,
       consent_mode,
       CASE WHEN is_bot THEN 1 ELSE 0 END          AS is_bot,
       CASE WHEN spoofed_bot THEN 1 ELSE 0 END     AS spoofed_bot,
       COALESCE(latency_ms, -1::smallint)          AS latency_ms,
       extra::text                                 AS extra_json
   FROM public.click_events;

   CREATE OR REPLACE VIEW clickhouse_sync.v_sdk_events AS
   SELECT
       id,
       occurred_at,
       tenant_id,
       app_id,
       install_id,
       event_type                                  AS type,
       COALESCE(event_name, '')                    AS name,
       COALESCE(url, '')                           AS url,
       event_value                                 AS value,
       COALESCE(btrim(currency), '')               AS currency,
       COALESCE(link_id, 0::bigint)                AS link_id,
       COALESCE(click_id, '')                      AS click_id,
       properties::text                            AS properties_json
   FROM public.sdk_events;

   CREATE OR REPLACE VIEW clickhouse_sync.v_installs AS
   SELECT
       id,
       tenant_id,
       app_id,
       install_id,
       first_open_at,
       platform,
       COALESCE(app_version, '')                   AS app_version,
       (EXTRACT(EPOCH FROM first_open_at) * 1000)::bigint AS row_version
   FROM public.installs;

   CREATE OR REPLACE VIEW clickhouse_sync.v_attributions AS
   SELECT
       id,
       tenant_id,
       install_id,
       COALESCE(click_id, '')                      AS click_id,
       COALESCE(link_id, 0::bigint)                AS link_id,
       match_type,
       confidence,
       matched_at,
       COALESCE(window_seconds, 0)                 AS window_seconds,
       -- A match replaces "none", also when its time is earlier: a direct open has the time of the device.
       (EXTRACT(EPOCH FROM matched_at) * 1000)::bigint
           + CASE WHEN match_type = 'none' THEN 0 ELSE 10000000000000 END AS row_version
   FROM public.attributions;

   CREATE OR REPLACE VIEW clickhouse_sync.v_links AS
   SELECT
       id,
       tenant_id,
       COALESCE(campaign_id, '00000000-0000-0000-0000-000000000000'::uuid) AS campaign_id,
       version::bigint                             AS row_version
   FROM public.links;

   GRANT SELECT ON ALL TABLES IN SCHEMA clickhouse_sync TO clickhouse_sync;
   ```
2. **Verification:** Connect as `clickhouse_sync` and confirm that `SELECT count(*) FROM clickhouse_sync.v_links;` succeeds while `SELECT count(*) FROM public.api_keys;` returns `permission denied`.

#### Step A2: Schedule Refreshable Materialized Views in ClickHouse

> **CAUTION — Enable Experimental Refreshable Views:** ClickHouse versions prior to 24.10 require `allow_experimental_refreshable_materialized_view = 1` in the user profile before creating `REFRESH EVERY` views.

1. Create a Named Collection in ClickHouse so credentials are not repeated in view definitions:
   ```sql
   CREATE NAMED COLLECTION kyberware_pg AS
       host = 'postgres.example.internal',
       port = 5432,
       database = 'kyberware',
       user = 'clickhouse_sync',
       password = 'REPLACE_WITH_STRONG_PASSWORD',
       schema = 'clickhouse_sync';
   ```
2. Create Refreshable Materialized Views targeting the five tables in `kyberware_analytics`:
   ```sql
   CREATE MATERIALIZED VIEW kyberware_analytics.mv_links
   REFRESH EVERY 5 MINUTES TO kyberware_analytics.links AS
   SELECT
       id,
       toUUID(tenant_id) AS tenant_id,
       toUUID(campaign_id) AS campaign_id,
       toUInt64(row_version) AS row_version
   FROM postgresql(kyberware_pg, table = 'v_links');

   CREATE MATERIALIZED VIEW kyberware_analytics.mv_installs
   REFRESH EVERY 2 MINUTES TO kyberware_analytics.installs AS
   SELECT
       toUUID(id) AS id,
       toUUID(tenant_id) AS tenant_id,
       toUUID(app_id) AS app_id,
       install_id,
       toDateTime64(first_open_at, 3, 'UTC') AS first_open_at,
       platform,
       app_version,
       toUInt64(row_version) AS row_version
   FROM postgresql(kyberware_pg, table = 'v_installs');

   CREATE MATERIALIZED VIEW kyberware_analytics.mv_attributions
   REFRESH EVERY 2 MINUTES TO kyberware_analytics.attributions AS
   SELECT
       toUUID(id) AS id,
       toUUID(tenant_id) AS tenant_id,
       toUUID(install_id) AS install_id,
       click_id,
       link_id,
       match_type,
       toDecimal32(confidence, 2) AS confidence,
       toDateTime64(matched_at, 3, 'UTC') AS matched_at,
       toInt32(window_seconds) AS window_seconds,
       toUInt64(row_version) AS row_version
   FROM postgresql(kyberware_pg, table = 'v_attributions');

   CREATE MATERIALIZED VIEW kyberware_analytics.mv_click_events
   REFRESH EVERY 2 MINUTES TO kyberware_analytics.click_events AS
   SELECT
       toUUID(id) AS id,
       toDateTime64(occurred_at, 3, 'UTC') AS occurred_at,
       toUUID(tenant_id) AS tenant_id,
       link_id,
       click_id,
       ip_hash,
       ip_prefix,
       ua_family,
       os_family,
       os_version,
       device_class,
       country,
       region,
       language,
       referrer_host,
       channel,
       decision,
       toInt16(ab_bucket) AS ab_bucket,
       consent_mode,
       toUInt8(is_bot) AS is_bot,
       toUInt8(spoofed_bot) AS spoofed_bot,
       toInt16(latency_ms) AS latency_ms,
       CAST(JSONExtractKeysAndValues(extra_json, 'String'), 'Map(String, String)') AS extra
   FROM postgresql(kyberware_pg, table = 'v_click_events');

   CREATE MATERIALIZED VIEW kyberware_analytics.mv_sdk_events
   REFRESH EVERY 2 MINUTES TO kyberware_analytics.sdk_events AS
   SELECT
       toUUID(id) AS id,
       toDateTime64(occurred_at, 3, 'UTC') AS occurred_at,
       toUUID(tenant_id) AS tenant_id,
       toUUID(app_id) AS app_id,
       install_id,
       type,
       name,
       url,
       toNullable(toDecimal64(value, 4)) AS value,
       currency,
       link_id,
       click_id,
       CAST(JSONExtractKeysAndValues(properties_json, 'String'), 'Map(String, String)') AS properties
   FROM postgresql(kyberware_pg, table = 'v_sdk_events');
   ```
   *(Note: `JSONExtractKeysAndValues(..., 'String')` copies string-valued JSON entries. If `extra` or `properties` contain numbers, booleans, or nested objects, map them with `JSONExtractKeysAndValuesRaw` instead.)*
3. **Verification:** Run `SELECT view, status, last_success_time FROM system.view_refreshes WHERE database = 'kyberware_analytics';` and confirm that all five views report `Scheduled` or `Running` with a populated `last_success_time`.

---

### Option B: Continuous WAL Streaming (PeerDB or Debezium)

For deployments above roughly 50 million events per month — or when you retain years of ClickHouse history while dropping PostgreSQL partitions after 30 days — stream PostgreSQL WAL changes into the tables created in Section 1.

1. Enable logical replication in PostgreSQL (`postgresql.conf`):
   ```ini
   wal_level = logical
   max_replication_slots = 4
   max_wal_senders = 4
   ```
2. Create a replication role and a publication with `publish_via_partition_root = true` (required because `click_events` and `sdk_events` are range-partitioned):
   ```sql
   CREATE ROLE kyberware_cdc WITH REPLICATION LOGIN PASSWORD 'REPLACE_WITH_STRONG_PASSWORD';
   GRANT USAGE ON SCHEMA public TO kyberware_cdc;
   GRANT SELECT ON TABLE public.click_events, public.sdk_events, public.installs, public.attributions, public.links TO kyberware_cdc;

   CREATE PUBLICATION kyberware_analytics_pub
   FOR TABLE public.click_events, public.sdk_events, public.installs, public.attributions, public.links
   WITH (publish_via_partition_root = true);
   ```
3. Configure your CDC connector (**PeerDB** or **Debezium**) against `kyberware_analytics_pub` and apply the same column projections shown in Step A1 (`event_type` → `type`, `event_name` → `name`, `event_value` → `value`, `NULL` strings to `''`, `NULL` `ab_bucket`/`latency_ms` to `-1`, and `NULL` `links.campaign_id` to `00000000-0000-0000-0000-000000000000`). Take the `row_version` of each table from Step A1 too: ClickHouse keeps the row with the highest one. Do **not** forward PostgreSQL partition-drop `DELETE` events when ClickHouse manages its own longer `TTL`.
4. **Verification:** Insert a test short link and click, then query `SELECT count(), any(platform) FROM kyberware_analytics.click_events;` in ClickHouse and confirm that the row arrives with its materialized `platform` populated.

---

## 3. Point `kyberware-control` to ClickHouse

> **WARNING — PostgreSQL Partition Maintenance Stops Automatically:** When you set `Kyberware:Analytics:Provider` to `clickhouse`, `kyberware-control` switches `IRetentionService` to `ProviderManagedRetentionService` and stops running its built-in PostgreSQL partition creation and pruning loop. Because `kyberware-edge` and `kyberware-control` still write raw `click_events` and `sdk_events` to PostgreSQL, you **must** either use the shipped `Dockerfile.postgres` image with `pg_partman` active or schedule a daily PostgreSQL job running `SELECT kyberware_click_events_maintain(7, 30); SELECT kyberware_sdk_events_maintain(7, 30);` so future daily partitions exist. Run the job with the role that owns the tables, by default `kyberware`: the role of `kyberware-control` cannot do this. The first number is the number of days for which the job makes partitions in advance. The second number is the number of days that raw events stay in PostgreSQL: the job drops older partitions. Without a second number, raw events stay for 180 days, and `pg_partman` also keeps them for 180 days. `Kyberware:Privacy:Retention:RawDays` does not apply to PostgreSQL with this provider.

### Docker Compose

1. Set `KYBERWARE_ANALYTICS_PROVIDER=clickhouse` in `deploy/.env`.
2. Add `ConnectionStrings__ClickHouse` to `kyberware-control` in `deploy/docker-compose.override.yml`. If you do not have this file, make it. Docker Compose reads it with each command that has no `-f` option:
   ```yaml
   services:
     kyberware-control:
       environment:
         Kyberware__Analytics__Provider: clickhouse
         ConnectionStrings__ClickHouse: "Host=clickhouse.example.internal;Port=8123;Database=kyberware_analytics;Username=kyberware_reader;Password=REPLACE_ME"
   ```
3. If you have a `docker-compose.clickhouse.yml` from an earlier version of this guide, move its content to `docker-compose.override.yml`. Without this content, the control plane does not start.
4. Recreate `kyberware-control`: `docker compose up -d kyberware-control`.

### Kubernetes (Helm)

1. Set the provider, connection string, and (if `networkPolicy.control.restrictEgress` is `true`) ClickHouse egress CIDR in your Helm values file:
   ```yaml
   control:
     config:
       analytics:
         provider: clickhouse
   externalClickHouse:
     connectionString: "Host=clickhouse.example.internal;Port=8123;Database=kyberware_analytics;Username=kyberware_reader;Password=REPLACE_ME"
   networkPolicy:
     clickhouse:
       port: 8123
       cidrs: ["10.20.2.0/24"]
   ```
2. Upgrade the release with `helm upgrade kyberware ... -f my-values.yaml`.

### Verification

1. Run `kyberware stats summary` (or `GET /api/v1/analytics/timeseries`) against `kyberware-control`.
2. Confirm that time-series, breakdown (`kyberware stats breakdown platform`), funnel, and attribution-quality queries return HTTP `200` with data served from `kyberware_analytics`.
