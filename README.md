# Kyberware

Minimalist, high-performance self-hosted deep linking and attribution engine built with .NET 11, EF Core 11, and PostgreSQL.

Kyberware runs short links on your own domain. It routes each visitor to a mobile app, an app store, or a web page. It publishes the association files that iOS Universal Links and Android App Links require. It also tells a newly installed app which short link brought the visitor in (deferred deep link).

Kyberware serves teams that want full ownership of their routing infrastructure and visitor data. It replaces link services that come to an end, such as Firebase Dynamic Links (January 11, 2027). It does not send click data to third-party vendors.

> **NOTICE — Alpha Release (`1.0.0-a3`):** This release is an early preview. Automated pipelines build and test the containers, CLI binaries, and SDKs, but the API and the configuration can change before `1.0.0-b1`, and the behavior before `1.0.0-RC1`. Read [Known Limitations](#known-limitations) before you deploy this release.

---

## Business Architecture

**Target audience:** Engineering Leads, Product Managers, and SaaS Operators

```text
+---------------------------------------------------------------------------------------------------+
|                                   KYBERWARE BUSINESS ECOSYSTEM                                    |
+---------------------------------------------------------------------------------------------------+
|                                                                                                   |
|  [ TARGET USERS ]                                                                                 |
|  +-----------------------+    +----------------------------+    +------------------------------+  |
|  |   Mobile Developers   |    |  Product & Growth Teams    |    |  Enterprise / SaaS Operators |  |
|  |  (Firebase Dynamic    |    |  (Campaigns, A/B splits,   |    |  (Custom domains, SLA,       |  |
|  |   Links replacement)  |    |   conversion attribution)  |    |   strict GDPR isolation)     |  |
|  +-----------+-----------+    +-------------+--------------+    +--------------+---------------+  |
|              |                              |                                  |                  |
|              +------------------------------+----------------------------------+                  |
|                                             |                                                     |
|                                             v                                                     |
|  [ CORE VALUE PROPOSITION ]                                                                       |
|  +---------------------------------------------------------------------------------------------+  |
|  |  1. Full Data Ownership: Self-hosted infrastructure with strict tenant consent gates.       |  |
|  |  2. Low-Latency Routing: Universal Links, App Links, web fallbacks, and QR code generation. |  |
|  |  3. Deterministic & Probabilistic Attribution: install referrer, claim codes, login hints.  |  |
|  |  4. Automation-First Management: Cross-platform CLI client (`kyberware`) and REST API.      |  |
|  +----------------------------------------------+----------------------------------------------+  |
|                                                 |                                                 |
|                          +----------------------+----------------------+                          |
|                          |                                             |                          |
|                          v                                             v                          |
|  [ DEPLOYMENT & LICENSING MODELS ]                                                                |
|  +-----------------------------------------------+   +-----------------------------------------+  |
|  |            OPEN-SOURCE (Self-Hosted)          |   |        COMMERCIAL / ENTERPRISE          |  |
|  |  - Engine License: AGPL-3.0-only              |   |  - Dual-licensing ready (CLA protected) |  |
|  |  - Client SDKs: MIT (for closed-source apps)  |   |  - Multi-tenant isolation & custom host |  |
|  |  - Deployment: Docker Compose or Helm         |   |  - Support, LTS, and dedicated hosting  |  |
|  +-----------------------------------------------+   +-----------------------------------------+  |
|                                                                                                   |
+---------------------------------------------------------------------------------------------------+
```

---

## Application Architecture

**Target audience:** System Architects and Backend Engineers

```text
+---------------------------------------------------------------------------------------------------+
|                                     EXTERNAL CLIENTS & INPUTS                                     |
|  +-------------------------+    +---------------------------+    +-----------------------------+  |
|  |        Visitors         |    |    Mobile & Web Apps      |    |   Operators & Automation    |  |
|  |  (iOS, Android, Web,    |    |   (Swift, Kotlin, and     |    |   (kyberware single-file    |  |
|  |   social crawlers)      |    |    TypeScript SDKs)       |    |    CLI, CI/CD, REST API)    |  |
|  +------------+------------+    +-------------+-------------+    +--------------+--------------+  |
|               |                               |                                 |                 |
+---------------|-------------------------------|---------------------------------|-----------------+
                | HTTPS / HTTP/3                | HTTPS (/v1/*)                   | HTTPS (/api/*)
                v                               v                                 v
+---------------------------------------------------------------------------------------------------+
|                                   EDGE & GATEWAY LAYER (CADDY)                                    |
|  +---------------------------------------------------------------------------------------------+  |
|  |  Caddy Reverse Proxy & Load Balancer                                                        |  |
|  |  - Terminates TLS (HTTP/1.1, HTTP/2, HTTP/3) and issues automatic ACME certificates         |  |
|  |  - Routes /api/*, /v1/*, /abuse-reports/*, and /.well-known/jwks.json to the control plane  |  |
|  |  - Routes all other custom domain traffic to the edge nodes (blocks /metrics externally)    |  |
|  +----------------------------------+-----------------------------------+----------------------+  |
|                                     |                                   |                         |
+-------------------------------------|-----------------------------------|-------------------------+
                                      |                                   |
          +---------------------------+                                   +-----------------------+
          | (Hot Path - low latency)                                      | (Control Path)        |
          v                                                               v                       |
+---------------------------------------------------+   +-----------------------------------------+ |
|  EDGE NODE: KYBERWARE-EDGE (xN replicas)          |   |  CONTROL PLANE: KYBERWARE-CONTROL       | |
|  (.NET 11 Minimal APIs - Stateless)               |   |  (.NET 11 - Management & Ingestion)     | |
|  +---------------------------------------------+  |   |  +-----------------------------------+  | |
|  | - L1 In-Process Memory Cache (HybridCache)  |  |   |  | - Management API (Tenants, Links) |  | |
|  | - Platform Routing & Interstitial Engine    |  |   |  | - SDK Ingestion (/v1/*)           |  | |
|  | - /.well-known/* (AASA & assetlinks.json)   |  |   |  | - Attribution & Consent Engine    |  | |
|  | - Open Graph Previews (stored metadata)     |  |   |  | - Background Workers & Outbox     |  | |
|  | - QR Code Generator (SVG / PNG)             |  |   |  | - SSRF-Guarded Webhooks & Checks  |  | |
|  +----+------------------------------------+---+  |   |  +----+----------------------+-------+  | |
+-------|------------------------------------|------+   +-------|----------------------|----------+ |
        |                                    |                  |                      |            |
        | (Read L2)                          | (Read L3 /       | (Read / Write        | (Read      |
        v                                    |  Batch COPY)     |  Primary + Outbox)   |  Analytics)|
+--------------------------------------------|------------------|----------------------|------------+
|                                       DATA & CACHE LAYER                                          |
|  +-------------------------------+         |     +------------v------------+   +-----v---------+  |
|  |        VALKEY 8 (Cache)       |<--------+---->|  POSTGRESQL 16+ (19)    |   |  CLICKHOUSE   |  |
|  |  - L2 distributed link cache  |               |  (Source of Truth)      |   |  (Optional)   |  |
|  |  - Shared rate-limit counters |               |  - Tenants, links, keys |   |  - Read-only  |  |
|  |  - Replay guard & Pub/Sub     |               |  - Raw events & outbox  |   |  - OLAP views |  |
|  +-------------------------------+               +------------+------------+   +---------------+  |
+---------------------------------------------------------------|-----------------------------------+
                                                                | (Signed Webhooks)
                                                                v
                                                   +-------------------------+
                                                   |  EXTERNAL ENDPOINTS     |
                                                   |  (attribution.created)  |
                                                   +-------------------------+
```

Kyberware runs as two ASP.NET Core services on .NET 11 behind Caddy (or a Kubernetes Ingress):

- **`kyberware-edge` (edge node):** Answers every visitor request. It resolves short links and serves redirects, interstitials, Open Graph previews, QR codes, and association files. It renders Open Graph previews from stored metadata and makes no outbound HTTP calls. It uses `CreateSlimBuilder` and plain Npgsql commands, not Entity Framework Core. Its load profile targets a p95 latency under 25 ms and a p99 latency under 50 ms at 2,000 resolves per second.
- **`kyberware-control` (control plane):** Manages tenants, custom domains, apps, short links, API keys, and SDK keys. It ingests SDK events under `/v1/*`, matches deferred deep links, delivers signed SSRF-guarded webhooks, and runs background jobs. Background jobs take PostgreSQL advisory locks so only one replica executes each job at a time.
- **Security Hardening:** Both services run as a non-root user with diagnostics disabled (`DOTNET_EnableDiagnostics=0`). The shipped Docker Compose file and Helm chart mount their root filesystems as read-only, and edge nodes never receive `KYBERWARE_MASTER_SECRET`.

---

## How Kyberware Works

1. **Create a short link:** Use the `kyberware` CLI client ([`docs/cli.md`](docs/cli.md)) or the management API. A short link holds a slug, a web target, an app path, and UTM parameters. It can also hold Open Graph metadata, a validity window, and routing rules.
2. **Route the visitor:** The visitor opens the short link. If the device has the app, the operating system opens the app directly through Universal Links or App Links. If the app is absent, the edge node evaluates the request. The edge node redirects desktop browsers to the web target. Mobile browsers under an app-or-store rule receive an interstitial with an app button and a store fallback. Recognized social crawlers receive an Open Graph preview card. The interstitial and the error pages are in English, Slovak, Czech, or German. The `Accept-Language` header of the browser selects the language, and the default is English.
3. **Match the install:** The visitor opens the new app for the first time, and the client SDK calls `POST /v1/resolve`. The control plane connects the install to the prior click. It uses the Google Play install referrer, a six-character iOS claim code, or a web login hint. As an option, it can also use a probabilistic match on device signals. The control plane matches an install only when the tenant uses consent mode `full` and the visitor granted attribution consent.
4. **Export and notify:** Inspect analytics with `kyberware stats` and `kyberware watch`. Export analytics as CSV or Parquet through the API or the CLI client. Your backend receives signed webhooks, for example `link.created`, `link.updated`, and `attribution.created`.

---

## Three-Tier Data Storage (L1, L2, L3)

Kyberware stores link snapshots across three tiers to minimize latency and survive short database outages.

| Tier | Technology | Storage Location | Scope | Default Lifetime | Function |
|---|---|---|---|---|---|
| **L1** | HybridCache (.NET 11) | RAM of one edge node | Single replica | 30 s (`L1Seconds`) | Answers frequent link lookups without network hops |
| **L2** | Valkey 8 | RAM of Valkey server | All replicas | 10 min (`L2Minutes`) | Serves newly started replicas and absorbs traffic spikes |
| **L3** | PostgreSQL 16+ (19 in Compose) | Disk | Global | Persistent | Acts as the primary source of truth for all data |

### Link Read Flow

```text
  click on go.example.com/summer
      │
      ▼
  L1  in-process RAM of edge node ───────── hit ───────────▶ return response
      │ miss
      ▼
  L2  Valkey shared cache ───────────────── hit ───────────▶ store in L1, return response
      │ miss
      ▼
  L3  PostgreSQL single query ─────────────────────────────▶ store in L2 & L1, return response
```

- **Snapshot Keys:** The edge node caches each short link under `lnk:{host}:{slug}`, domain branding under `dom:{host}`, and association files for 15 minutes. Entries carry `tenant:{id}` and host tags for targeted invalidation.
- **Negative Cache:** Unknown slugs cache as misses for 15 seconds. Networks (`/24` IPv4 or `/48` IPv6) that exceed their miss budget receive HTTP `429` and then `404` responses for 15 minutes.
- **Cache Invalidation:** When you update a short link or a custom domain, the control plane writes the change to PostgreSQL. Then it removes the affected Valkey keys and publishes an invalidation event on `kyberware:cache:invalidation`. Edge nodes subscribe to this channel and evict their L1 entries. With a PostgreSQL read replica (`ConnectionStrings__PostgresRead`), they evict them a second time, 3 to 6 seconds later, because a visitor can come before the replica has the change. If the replica is more than 3 seconds behind, the old values can stay in use for up to 10 minutes.
- **Asynchronous Click Writes:** Edge nodes queue click events in RAM (up to 100,000 events, non-blocking `DropWrite`). They write the events to daily PostgreSQL partitions with binary `COPY`. An edge node writes a batch when it holds 5,000 rows or after 250 ms, whichever comes first. The metric `kyberware_click_events_dropped_total` counts the click events that the edge node loses. Its label `reason` is `channel_full`, `write_failed`, or `stopping`. If the process stops abnormally, it loses the events in RAM, and the metric does not count them. See [Metrics](#metrics).

### Resilience During Outages

| Unavailable Component | Operational Behavior | Degraded Behavior |
|---|---|---|
| **Valkey** | Edge nodes resolve short links from L1 and PostgreSQL. A visitor does not wait for a stopped Valkey, and waits for about one second at most when Valkey hangs. Rate limits fall back to local replica counters. | Edge nodes do not receive cache invalidations. The control plane stores a change and logs a warning. Another replica of the control plane can accept a revoked key for up to 60 s (`Kyberware:Identity:CredentialCacheSeconds`), and it drops all its cached keys when it is connected to Valkey again. An edge node can use the old value until its cached entry expires. This is up to 30 s, and for association files up to 15 min. When an edge node is connected to Valkey again, it drops all its cached entries. If Valkey only hangs for some seconds, the connection can stay, and the old value can be in use for up to 10 min. Single-use consent token replay checks (`POST /_dl/consent`) fail closed. |
| **PostgreSQL** | Edge nodes continue to resolve short links cached in L1 or L2 until expiration. | Uncached short links return HTTP `503`. Click events drop while PostgreSQL is unreachable. Control plane endpoints and SDK routes return HTTP `503`. |

---

## Solution Layout

```text
Kyberware.sln
├── src/
│   ├── Kyberware.Domain                 Shared kernel: entities, routing engine, consent gate (zero dependencies)
│   ├── Kyberware.Crypto                 HKDF-SHA-256, slug permutation, Argon2id hashing, Ed25519/HMAC signing
│   ├── Kyberware.Persistence            EF Core 11 model, migrations, and control plane repositories
│   ├── Kyberware.Persistence.Fast       Hot path: plain Npgsql reads, binary COPY writers, HybridCache + Valkey
│   ├── Kyberware.Analytics.Postgres     Analytics store: partitions, rollups, retention, CSV/Parquet export
│   ├── Kyberware.Analytics.ClickHouse   Experimental read-only ClickHouse analytics query provider
│   ├── Kyberware.Edge                   Edge node service (`kyberware-edge`)
│   ├── Kyberware.Control                Control plane service (`kyberware-control`)
│   └── Kyberware.Cli                    Cross-platform single-file CLI client (`kyberware`, docs/cli.md)
├── tests/
│   ├── Kyberware.UnitTests              Routing, consent, slugs, and crypto property tests (CsCheck)
│   ├── Kyberware.ContractTests          OpenAPI, RFC 9457 problem-type, and webhook schema tests
│   ├── Kyberware.SecurityTests          Open redirect, SSRF, tampering, enumeration, and tenant isolation tests
│   ├── Kyberware.IntegrationTests       End-to-end tests against PostgreSQL 19 and Valkey 8 (Testcontainers)
│   ├── Kyberware.Cli.Tests              CLI commands, credential stores, completion scripts, and exit codes
│   ├── Kyberware.FuzzDriver             SharpFuzz driver for security fuzz targets
│   ├── load/                            Load test of the redirect (k6), and its comparison with the previous release
│   └── upgrade/                         Upgrade from the last releases and back, in Compose and in Kubernetes
├── deploy/
│   ├── docker/                          Dockerfiles for edge, control, and PostgreSQL 19 with pg_partman
│   ├── docker-compose.yml               Single-server stack behind Caddy
│   ├── helm/kyberware/                  Kubernetes Helm chart with NetworkPolicies
│   └── aspire/Kyberware.AppHost         Local .NET Aspire orchestrator
└── sdk/
    ├── web/                             @kyberware/web (TypeScript — ESM, CJS, IIFE)
    ├── android/                         net.kyberware:kyberware-sdk (Kotlin, API 24+)
    └── ios/                             KyberwareSDK (Swift Package, iOS 15+)
```

---

## Quick Start (Local Development)

**Target audience:** Developers

**Prerequisites:**

- Docker Engine 24 or later with Docker Compose v2. Use 29.8.2 or later if you can: it fixes CVE-2026-92543, which concerns the download of images.
- The `kyberware` CLI client ([`docs/cli.md`](docs/cli.md#install)). As an alternative, install the .NET SDK 11 and run the CLI client from source (`dotnet run --project src/Kyberware.Cli --`).
- Free TCP ports on `127.0.0.1`: `8080` (edge node), `8081` (control plane), `5432` (PostgreSQL), and `6379` (Valkey).
- Free ports `80/TCP`, `443/TCP`, and `443/UDP` for Caddy. To use other ports, set `KYBERWARE_HTTP_PORT` and `KYBERWARE_HTTPS_PORT` in `deploy/.env`.

### 1. Start the Local Stack

1. Open the `deploy` directory.
2. Run `./setup-dev.sh --build` on Linux or macOS, or `.\setup-dev.ps1 -Build` on Windows PowerShell.

   The script generates `deploy/.env` with random secrets. It sets `KYBERWARE_DOMAIN=localhost` and `KYBERWARE_TLS=internal`. Then it builds the images and starts the stack. The file `docker-compose.dev.yml` binds the service ports to `127.0.0.1`.
3. **Verification:** Run `curl -i http://localhost:8080/healthz` and `curl -i http://localhost:8081/healthz`. Both services must return HTTP `200`.

### 2. Authenticate and Configure Your First Short Link

On an empty database, the control plane creates the `default` tenant. It gives this tenant the bootstrap owner key from `KYBERWARE_BOOTSTRAP_INITIAL_API_KEY` in `deploy/.env`.

> **WARNING — Credential Security:** The bootstrap owner key grants full administrative control over the tenant. Create a named owner key and revoke `root-bootstrap` immediately after your first sign-in. Never commit `deploy/.env` to version control.

1. Run `kyberware login --server http://localhost:8081`. At the prompt, paste the value of `KYBERWARE_BOOTSTRAP_INITIAL_API_KEY`.
2. Create a named owner API key: `kyberware keys create --name <your-name> --role owner`.
3. Sign in with the new key: `kyberware login --server http://localhost:8081`.
4. Revoke the bootstrap owner key: `kyberware keys revoke root-bootstrap`.
5. Register your custom domain: `kyberware domains add localhost`. As an alternative, run the interactive wizard `kyberware setup`.
6. Register your iOS app: `kyberware apps add ios <bundle-id> --team-id <team-id> --store-id 123456789`.
7. Register your Android app: `kyberware apps add android <package> --fingerprint <sha256>`.
8. Create an SDK key for each app: `kyberware apps sdk-keys create <app>`.
9. Create a short link: `kyberware links create https://example.com/welcome --app <bundle-id>`.
10. If you need deferred deep links, set the consent mode of the tenant to `full`: `kyberware workspace edit --consent-mode full`.
11. **Verification:** Open the short link in a browser, or run `kyberware links test <link>`. The short link must route to your target URL.

---

## Production Deployment

**Target audience:** System Administrators

> **NOTICE — Public HTTPS Requirement:** Apple and Google fetch association files only over HTTPS with a publicly trusted certificate. Universal Links and App Links do not verify when `KYBERWARE_TLS=internal`.

### Option A: Single Server (Docker Compose)

**Prerequisites:**

- A Linux server with Docker Engine 24 or later and Docker Compose v2. Use Docker Engine 29.8.2 or later if you can: it fixes CVE-2026-92543, which concerns the download of images.
- Open public ports `80/TCP`, `443/TCP`, and `443/UDP`.
- A DNS record that points your custom domain to the IP address of the server.

> **WARNING — Data Loss Risk:** The default Compose file ships `postgres:19` and mounts the PostgreSQL 18+ data path. If you set `POSTGRES_IMAGE` to PostgreSQL 16 or 17 in Compose, you will lose all database data when you run `docker compose down`. Keep PostgreSQL 18 or newer in Compose, or connect an external PostgreSQL 16+ server. For an external server, set `ConnectionStrings__Postgres` in the `environment` of `kyberware-edge`, `kyberware-control`, and `migrate` (`docker-compose.override.yml`), and read [Database Roles](#database-roles).

> **WARNING — Key Loss:** Kyberware derives slug permutations, the token key, and the first webhook signing key from `KYBERWARE_MASTER_SECRET`. It also encrypts the webhook secrets and the later webhook signing keys with a key from this secret. It derives click IDs, IP hashes, and claim-code peppers from `KYBERWARE_EDGE_SECRET`. If you lose or change a secret, the new derived values do not agree with the values from before. A database backup cannot restore a lost secret. Back up both secrets together with your PostgreSQL backups ([Back Up the Database and the Secrets](#back-up-the-database-and-the-secrets)).

1. Open the `deploy` directory.
2. Copy `.env.example` to `.env`.
3. Set every `REQUIRED` variable in `.env`: `KYBERWARE_DOMAIN`, `KYBERWARE_TLS` (your ACME e-mail), `POSTGRES_PASSWORD`, `KYBERWARE_CONTROL_DB_PASSWORD`, `KYBERWARE_EDGE_DB_PASSWORD`, `VALKEY_PASSWORD`, `KYBERWARE_MASTER_SECRET`, and `KYBERWARE_EDGE_SECRET`. For the first start, also set `KYBERWARE_BOOTSTRAP_INITIAL_API_KEY`. `KYBERWARE_EDGE_SECRET` must differ from `KYBERWARE_MASTER_SECRET`.
4. Run `docker compose up -d`.
5. **Verification:** Open `https://<your-domain>/healthz`. The response must be HTTP `200`. After you register an iOS app, open `https://<your-domain>/.well-known/apple-app-site-association`. The response must be HTTP `200` with `application/json` content.

### Option B: Kubernetes (Helm)

**Prerequisites:** Kubernetes 1.29+, Helm 3.14+, an Ingress controller, and external PostgreSQL 16+ and Valkey 8 instances.

1. Create the database and the three roles of Kyberware on your PostgreSQL server ([Database Roles](#database-roles)).
2. Create `my-values.yaml` with your host, connection strings, and NetworkPolicy egress CIDRs:
   ```yaml
   ingress:
     host: go.example.com
   externalPostgres:
     connectionString: "Host=pg.example.internal;Database=kyberware;Username=kyberware;Password=REPLACE_ME"
     controlConnectionString: "Host=pg.example.internal;Database=kyberware;Username=kyberware_control;Password=REPLACE_ME"
     edgeConnectionString: "Host=pg.example.internal;Database=kyberware;Username=kyberware_edge;Password=REPLACE_ME"
   externalValkey:
     connectionString: "valkey.example.internal:6379,password=REPLACE_ME"
   networkPolicy:
     postgres:
       cidrs: ["10.20.0.0/24"]
     valkey:
       cidrs: ["10.20.1.0/24"]
   ```
3. Generate a bootstrap owner key and two secrets:
   ```sh
   owner_key="kyberware_$(LC_ALL=C tr -dc A-Za-z0-9 </dev/urandom | head -c 8)_$(LC_ALL=C tr -dc A-Za-z0-9 </dev/urandom | head -c 43)"
   master_secret="$(openssl rand -base64 48)"
   edge_secret="$(openssl rand -base64 48)"
   ```
   > **WARNING — Key Loss:** If you lose `master_secret` or `edge_secret`, a database backup cannot restore them (see the Key Loss warning in Option A). Copy the three values to secure storage before you continue.
4. Install the chart:
   > **CAUTION — Commas in `--set`:** `helm --set` splits a value at each comma. Put Valkey connection strings with commas in `my-values.yaml`, not in `--set`.
   ```sh
   helm install kyberware oci://ghcr.io/magors-organisation/charts/kyberware --version 1.0.0-a3 \
     -f my-values.yaml \
     --set secrets.masterSecret="$master_secret" \
     --set secrets.edgeSecret="$edge_secret" \
     --set secrets.bootstrapOwnerKey="$owner_key"
   ```
   To read the secrets from an existing Kubernetes Secret in production, first do these changes:
   - Put all secrets and connection strings into the Secret. A comment in `deploy/helm/kyberware/values-production.yaml` lists its keys. The chart then ignores `externalPostgres`, `externalValkey`, and the three `--set` options, so remove them.
   - In `values-production.yaml`, change each part marked `CHANGE ME`. Below `secrets`, remove the comment signs of the two key names. Without these names, both services use the role that owns the tables.

   Then add `-f deploy/helm/kyberware/values-production.yaml` before `-f my-values.yaml`, because the last file has priority.
5. **Verification:** Run `kubectl get pods`. The migration job must show `Completed`. The `edge` and `control` pods must show `Running` and `Ready`. Then check the log of this job and the roles of the services: do steps 5 and 6 for an external PostgreSQL server in [Database Roles](#database-roles), but without `helm upgrade`.

---

## Operation and Maintenance

**Target audience:** System Administrators

The procedures in this section apply to the Docker Compose installation (Option A), except [Database Roles](#database-roles), [Upgrade a Helm Installation](#upgrade-a-helm-installation), [Go Back to the Previous Release](#go-back-to-the-previous-release), [Supply and Refresh the GeoIP Database](#supply-and-refresh-the-geoip-database), [Metrics](#metrics), and [Webhook Signing Keys](#webhook-signing-keys). If you use an external PostgreSQL server, for example with Helm, back it up with your own tools.

### Data That Kyberware Keeps

- **PostgreSQL (`postgres_data` volume):** The source of truth for tenants, short links, keys, events, and the outbox. Back it up.
- **`deploy/.env`:** The secrets and passwords of the installation. Back it up.
- **`deploy/docker-compose.override.yml`:** Your own additions to `docker-compose.yml`, for example more variables in the `environment` of a service. Docker Compose reads both files. This file exists only if you made it. Back it up.
- **Valkey:** Cache entries, rate-limit counters, and replay guards only. The Compose file gives Valkey no volume, so a backup is not necessary.
- **Caddy (`caddy_data` and `caddy_config` volumes):** TLS certificates and the local certificate authority. Caddy can issue new certificates, so a backup is optional.
- **GeoIP database (`geoip_data` volume):** The file that the control plane downloads, only when you switch the refresh on. A backup is not necessary, because the control plane downloads the file again.

### Database Roles

Kyberware signs in to PostgreSQL with three roles:

| Role | Who uses it | Rights |
|---|---|---|
| `kyberware` | The database migration, and you for a backup or an SQL command | It owns the tables. With Docker Compose, this is `POSTGRES_USER`, a superuser of the database server. |
| `kyberware_control` | The control plane | It reads and writes the data. It cannot change the schema, and it cannot change or delete an entry of the audit log. |
| `kyberware_edge` | The edge nodes | It reads short links, domains, apps, and tenants, and it writes clicks and claim codes. It cannot read a key, an installation, or a click. |

The migration runs at each `docker compose up -d` and at each `helm upgrade`, and it gives the two services their rights each time. A new release needs no `GRANT` from you. [docs/arch.md](docs/arch.md#5-deployment) has more information.

An installation from before `1.0.0-b1` uses only the first role, for all services. This continues to work. But a person who takes control of an edge node can then read and change all data. To prevent this, give the two services roles of their own.

**Docker Compose with the PostgreSQL of the Compose file:**

1. Add these lines to `deploy/.env`. Set two different new passwords of letters and digits, for example from `openssl rand -hex 24`:
   ```sh
   KYBERWARE_CONTROL_DB_USER=kyberware_control
   KYBERWARE_CONTROL_DB_PASSWORD=
   KYBERWARE_EDGE_DB_USER=kyberware_edge
   KYBERWARE_EDGE_DB_PASSWORD=
   ```
2. Make sure that no backup (`pg_dump`) runs until the end of step 4. The migration waits for a running backup, and in step 4 the short links do not answer during this time.
3. Run `docker compose run --rm migrate`. The services continue to run during this command. Its output must have the line `The edge node uses the role kyberware_edge.` If the command ends with an error, correct `deploy/.env` and run it again. If the output has a line with `WARNING: The role`, do the steps of "Warnings of the migration" below.
4. Run `docker compose up -d`. The short links do not answer until `kyberware-edge` is ready again, usually for some seconds.
5. **Verification:** Open `https://<your-domain>/readyz`. The edge node must show `database: Healthy`. Then run `docker compose exec -T postgres psql -U kyberware -d kyberware -c "SELECT DISTINCT usename, application_name FROM pg_stat_activity WHERE application_name LIKE 'kyberware-%'"`. If you changed `POSTGRES_USER` or `POSTGRES_DB`, use your values. The application `kyberware-edge` must have the role `kyberware_edge`, and `kyberware-control` must have the role `kyberware_control`. The list can also have `kyberware-analytics`: this is a part of the control plane, and it must have the role `kyberware_control` too.

To change one of the two passwords, set the new value in `deploy/.env` and do steps 2 to 5 again. Do step 4 immediately after step 3, because the services still have the old password.

To go back to one role for all services, remove the four variables from `deploy/.env`. Make sure that no backup runs, and then run `docker compose up -d`. The two roles stay in PostgreSQL, but no service uses them.

**External PostgreSQL server (Docker Compose or Helm):**

1. Sign in to the server as an administrator that can create roles. A superuser is not necessary. For a new installation, create the database and its owner:
   ```sql
   CREATE ROLE kyberware LOGIN PASSWORD 'REPLACE_ME';
   GRANT kyberware TO CURRENT_USER;
   CREATE DATABASE kyberware OWNER kyberware;
   ```
2. Create the roles of the two services. Do not give them more rights:
   ```sql
   CREATE ROLE kyberware_control LOGIN PASSWORD 'REPLACE_ME';
   CREATE ROLE kyberware_edge LOGIN PASSWORD 'REPLACE_ME';
   ```
   On a managed service, use these SQL statements and not its web console: a console can give more rights to a new user. If more than one Kyberware installation uses this server, give each one roles with names of its own.
3. Set the three roles in your configuration:
   - **Helm:** set `externalPostgres.connectionString`, `externalPostgres.controlConnectionString`, and `externalPostgres.edgeConnectionString`.
   - **Helm with an existing Kubernetes Secret:** add two keys to the Secret, one with the connection string of the control plane and one with the connection string of the edge nodes. Set `secrets.keys.postgresControlConnectionString` and `secrets.keys.postgresEdgeConnectionString` to the names of these keys.
   - **Docker Compose:** set the four variables above in `deploy/.env` to the two roles and their passwords. In `deploy/docker-compose.override.yml`, give each service its role:
     ```yaml
     services:
       migrate:
         environment:
           ConnectionStrings__Postgres: "Host=pg.example.internal;Database=kyberware;Username=kyberware;Password=REPLACE_ME"
       kyberware-control:
         environment:
           ConnectionStrings__Postgres: "Host=pg.example.internal;Database=kyberware;Username=${KYBERWARE_CONTROL_DB_USER};Password=${KYBERWARE_CONTROL_DB_PASSWORD}"
       kyberware-edge:
         environment:
           ConnectionStrings__Postgres: "Host=pg.example.internal;Database=kyberware;Username=${KYBERWARE_EDGE_DB_USER};Password=${KYBERWARE_EDGE_DB_PASSWORD}"
     ```
4. If the edge nodes read from a replica, use the role `kyberware_edge` for the replica too. If you do not do this, the edge nodes keep the password of the role `kyberware`, which can change all data.
   - **Helm:** set `externalPostgres.readConnectionString`.
   - **Helm with an existing Kubernetes Secret:** add a third key to the Secret, for example `postgres-edge-read-connection-string`. Set `secrets.keys.postgresReadConnectionString` to its name. Do not change a key that the running pods use: the role has no rights before step 5. An edge pod that starts before this step then answers HTTP `503` for each short link that is not in a cache.
   - **Docker Compose:** set `ConnectionStrings__PostgresRead` of `kyberware-edge` in `deploy/docker-compose.override.yml`.
5. Apply the configuration:
   - **Helm:** run `helm upgrade` (step 4 of [Upgrade a Helm Installation](#upgrade-a-helm-installation)). Then run `kubectl logs job/kyberware-migrate | grep -E 'uses the role|WARNING: The role'`. Kubernetes deletes the job 10 minutes after its end. The output must have the role of each service. If it has a line with `WARNING`, do the steps of "Warnings of the migration" below.
   - **Docker Compose:** do steps 2 to 4 of the procedure above.
6. **Verification:** Open `https://<your-domain>/readyz` and one of your short links. The edge node must show `database: Healthy`. Then run the `SELECT` statement above on your server. Each service must have its role. If the edge nodes read from a replica, run the statement on the replica too: the application `kyberware-edge-read` must have the role `kyberware_edge`.

To change a password, set the new password in the configuration (steps 3 and 4), and run `ALTER ROLE kyberware_edge PASSWORD 'REPLACE_ME';` on the server. Immediately after this, apply the configuration (step 5): the running services still have the old password, and PostgreSQL refuses each new connection with it. With an existing Kubernetes Secret, `helm upgrade` does not restart the pods. Run `kubectl rollout restart deployment kyberware-edge kyberware-control` instead.

To go back to one role for all services, give the two services the connection string of the role `kyberware` again:

- **Helm:** remove `externalPostgres.controlConnectionString` and `externalPostgres.edgeConnectionString`. With an existing Kubernetes Secret, remove the two key names of step 3 from `secrets.keys`. Then run `helm upgrade`.
- **Docker Compose:** in `deploy/docker-compose.override.yml`, set the role `kyberware` and its password for `kyberware-control` and `kyberware-edge`. Then remove the four variables from `deploy/.env`. Make sure that no backup runs, and run `docker compose up -d`.

If the edge nodes read from a replica, set the role `kyberware` for the replica at the same time. The migration does not give new rights to the role `kyberware_edge` anymore. Then do step 6: each service must have the role `kyberware`.

**Bundled PostgreSQL of the Helm chart (only for an evaluation):**

1. In `my-values.yaml`, set `postgresql.auth.controlPassword` and `postgresql.auth.edgePassword` to two different new passwords of letters and digits.

   > **CAUTION — No Answer for Some Minutes:** With the bundled PostgreSQL, the migration job runs after the new pods start. The two services have no rights until this job ends. During this time, the API does not answer. Without Valkey, no short link answers either. With Valkey, only the short links that are not in its cache do not answer. Do the next step when you have few visitors.
2. Run `helm upgrade` (step 4 of [Upgrade a Helm Installation](#upgrade-a-helm-installation)). The PostgreSQL pod restarts and creates the two roles.
3. **Verification:** Open one of your short links. Then run `kubectl exec -it kyberware-postgresql-primary-0 -- psql -h 127.0.0.1 -U kyberware -d kyberware`, and the `SELECT` statement above. Each service must have its role.

The PostgreSQL pod creates the roles only one time. To change one of their passwords:

1. Run `kubectl get secret kyberware-postgresql --output=jsonpath='{.data.postgres-password}' | base64 --decode`. The output is the password of the superuser `postgres`.
2. In `my-values.yaml`, set the new password.

   > **CAUTION — Wrong Order:** If you run `helm upgrade` before you change the password in PostgreSQL, the new pods cannot sign in. The short links then do not answer.
3. Run `kubectl exec -it kyberware-postgresql-primary-0 -- psql -h 127.0.0.1 -U postgres`, and then `ALTER ROLE kyberware_edge PASSWORD 'REPLACE_ME';`. For the control plane, use the role `kyberware_control`.
4. Immediately after this, run `helm upgrade`. PostgreSQL refuses each new connection with the old password.
5. **Verification:** Do step 3 of the procedure above.

**Warnings of the migration:** a line with `WARNING: The role` names a right that a service does not need. The migration cannot take this right away, because the service has it through everybody (`PUBLIC`) or through another role. Do these steps as an administrator of the PostgreSQL server:

1. If the line has an SQL statement, run it in the database of Kyberware.
2. If the line has no statement, find the source of the right. Take the rights of `PUBLIC` away, for example with `REVOKE ALL ON ALL TABLES IN SCHEMA public FROM PUBLIC;`. If the service is a member of another role, end this membership, for example with `REVOKE pg_read_all_data FROM kyberware_edge;`.
3. **Verification:** Start the migration again with `docker compose run --rm migrate` or `helm upgrade`. Its output must have no line with `WARNING: The role`.

**PgBouncer:** the edge nodes work with `pool_mode = transaction`. Connect the control plane directly to PostgreSQL, or use `pool_mode = session`: its workers have locks that belong to a session, and with `transaction` two control planes can do the same work at the same time. Connect the database migration directly.

### Back Up the Database and the Secrets

**Prerequisites:** A running stack and a shell on the server in the `deploy` directory.

1. Run `docker compose exec -T postgres pg_dump -U kyberware -Fc kyberware > kyberware.dump`. If you changed `POSTGRES_USER` or `POSTGRES_DB`, use your values.

   > **WARNING — Secret Exposure:** `deploy/.env` holds the secrets of the installation, and `docker-compose.override.yml` can hold more of them. A person with a copy can forge tokens and webhook signatures. Keep each copy in encrypted storage with restricted access.
2. Copy `kyberware.dump` and `.env` to secure storage outside the server. If you made a `docker-compose.override.yml`, copy it too.
3. **Verification:** Run `docker compose exec -T postgres pg_restore --list < kyberware.dump`. The command must list the archive contents without an error.

### Restore the Database

**Prerequisites:**

- A new server that meets the prerequisites of Option A.
- The `deploy` directory of the same release. Run all commands in this directory.
- `kyberware.dump` and `.env` from the same backup, and `docker-compose.override.yml` if the backup has it.

1. Copy `.env` from the backup to `deploy/.env`. If the backup has a `docker-compose.override.yml`, copy it to `deploy` too.
2. Start only PostgreSQL: `docker compose up -d --wait postgres`. The command waits for PostgreSQL. On a slow server, it can end before the first start of PostgreSQL is complete. If step 3 then ends with a connection error, wait some seconds and do step 3 again.

   > **WARNING — Data Loss Risk:** With `--clean`, `pg_restore` deletes the current objects of the target database. Restore only into a new installation.
3. Restore the dump: `docker compose exec -T postgres pg_restore -U kyberware -d kyberware --clean --if-exists --no-owner --no-privileges < kyberware.dump`. `migrate` gives the rights to the services again in step 5. If you made PostgreSQL roles of your own, for example for [ClickHouse](docs/clickhouse-sync.md), create them on the new server too, and give them their rights again.
4. Set the storage parameter of the `links` table again, because a dump can omit it: `docker compose exec -T postgres psql -U kyberware -d kyberware -c "ALTER TABLE links SET (autovacuum_vacuum_scale_factor = 0.02);"`.
5. Start the stack: `docker compose up -d`.
6. **Verification:** Open `https://<your-domain>/healthz`. The response must be HTTP `200`. Run `kyberware links list`. The list must show the short links from the backup.

### Upgrade

> **CAUTION — Changed Configuration:** Some configuration keys have a new name in `1.0.0-b1`, and each release can have different defaults. Read the release section in [CHANGELOG.md](CHANGELOG.md) before you upgrade. It starts with the steps that are necessary for this release. If you skip a release, also do the steps in the sections of the releases between.

1. If you changed `deploy/docker-compose.yml`, move your changes to `deploy/docker-compose.override.yml`. A change that you do not move is lost.
   - Put each change below the name of its service. A shared part of the file, for example `x-postgres-connection`, has no effect in `docker-compose.override.yml`.
   - If you use an external PostgreSQL server, set `ConnectionStrings__Postgres` in the `environment` of `kyberware-edge`, `kyberware-control`, and `migrate`.
   - If you have more Compose files of your own, for example `docker-compose.clickhouse.yml`, move their content too. A command without `-f` reads only `docker-compose.yml` and `docker-compose.override.yml`.
2. Back up the database and the secrets ([Back Up the Database and the Secrets](#back-up-the-database-and-the-secrets)). If you have a `docker-compose.override.yml`, the backup must have it too. Without it, a restored installation uses the default values and, for example, deletes the click events that are older than 30 days.
3. Replace `deploy/docker-compose.yml` with the file from the Git tag of the new release (`v<release>`). An old file does not give new variables of `.env` to the services.
4. In `deploy/.env`, set `KYBERWARE_VERSION` to the new release. If you have a `docker-compose.override.yml`, run `docker compose config` and make sure that the output has your changes. The output also has your secrets, so do not share it.
5. Run `docker compose pull`.
6. Make sure that no backup (`pg_dump`) runs. The migrations wait for a running backup, and the short links do not answer during this time.
7. Run `docker compose up -d`. The `migrate` service applies the database migrations before `kyberware-control` and `kyberware-edge` start. The short links do not answer until `kyberware-edge` is ready again, usually for some seconds.
8. **Verification:** Run `docker compose ps -a`. The image of `migrate`, `kyberware-control`, and `kyberware-edge` must have the new release. The `migrate` service must show `Exited (0)`, and the other two services must show `healthy`. Open `https://<your-domain>/healthz`. The response must be HTTP `200`. Install the CLI client of the new release ([docs/cli.md](docs/cli.md#upgrade)). A CLI client of a different release can stop with the message `This CLI client is too old for this server.` Run `kyberware links list`. The list must show your short links.

### Upgrade a Helm Installation

> **CAUTION — Changed Configuration:** Some configuration keys and one chart value have a new name in `1.0.0-b1`, and each release can have different defaults. Read the release section in [CHANGELOG.md](CHANGELOG.md) before you upgrade. It starts with the steps that are necessary for this release. If you skip a release, also do the steps in the sections of the releases between.

1. Back up your external PostgreSQL server with your own tools.

   > **CAUTION — Old Images:** An image tag in a values file has priority over the version of the chart. With an old tag, `helm upgrade` ends without an error, but the pods stay on the old release.
2. In every values file that has them, set `image.edge.tag` and `image.control.tag` to the new release, or to an empty string (`""`). An empty tag selects the app version of the chart. `values-production.yaml` pins both tags.

   > **WARNING — Key Loss:** If you change `master_secret` or `edge_secret`, the new derived values do not agree with the values from before (see the Key Loss warning in Option A). Use the two values that you copied to secure storage at the installation.
3. Set the shell variables `master_secret` and `edge_secret` to these two values. If your values file sets `secrets.existingSecret`, omit this step and the two `--set` options of the next step.
4. Run `helm upgrade` in the namespace of the installation. Repeat every values file and every `--set` option of the installation, except `secrets.bootstrapOwnerKey`. Helm does not keep a value that you do not repeat. Do not use `--reuse-values`: this option also keeps the defaults of the old chart, so a value that is new in this release has no default. The command can then end with an error of the values schema. Set `--version` to the new release:
   ```sh
   helm upgrade kyberware oci://ghcr.io/magors-organisation/charts/kyberware --version 1.0.0-a3 \
     -f my-values.yaml \
     --set secrets.masterSecret="$master_secret" \
     --set secrets.edgeSecret="$edge_secret" \
     --wait --timeout 20m
   ```
   The migration job applies the database migrations before the new pods start. With `--wait`, the command ends when the new pods are ready, or with an error when one operation takes longer than `--timeout`. The chart can then warn that `secrets.bootstrapOwnerKey` is empty. Ignore this warning: the control plane uses this key only while the database has no tenant.
5. **Verification:** Run `kubectl get pods --output=custom-columns="NAME:.metadata.name,IMAGE:.spec.containers[*].image"` in the same namespace. The image tag of each `edge` and `control` pod must be the new release. A pod that still stops can show the old release for up to one minute. Open `https://<your-domain>/healthz`. The response must be HTTP `200`. Install the CLI client of the new release ([docs/cli.md](docs/cli.md#upgrade)). A CLI client of a different release can stop with the message `This CLI client is too old for this server.` Run `kyberware links list`. The list must show your short links.

### Go Back to the Previous Release

> **CAUTION — New Database:** An old release works with a new database only if the section of the new release in [CHANGELOG.md](CHANGELOG.md) says so. The same section says what the old release does differently. `1.0.0-a2` works with the database of `1.0.0-a3`, and `1.0.0-a3` works with the database of `1.0.0-b1`. If an old release does not work with the new database, use the backup from before the upgrade ([Restore the Database](#restore-the-database)). The data that is newer than this backup is then lost.

**Docker Compose:**

1. Wait until no backup (`pg_dump`) runs. The `migrate` service of `1.0.0-a1` and `1.0.0-a2` waits only 30 seconds for a backup. Then it ends with an error, and the short links do not answer until you run `docker compose up -d` again after the backup.
2. Replace `deploy/docker-compose.yml` with the file from the Git tag of the previous release (`v<release>`). Keep your `docker-compose.override.yml`. If this file gives the services [database roles](#database-roles) of their own and the previous release is `1.0.0-a3` or older, set the role that owns the tables for all three services first.
3. In `deploy/.env`, set `KYBERWARE_VERSION` to the previous release. If you go back from `1.0.0-b1` and you removed the old name of a setting that has a new name in this release, write the old name again, also in `docker-compose.override.yml`. The previous release ignores the new name.
4. Run `docker compose pull`, and then `docker compose up -d`.
5. **Verification:** Do the last step of [Upgrade](#upgrade) with the previous release. Use the CLI client of the previous release.

**Helm:**

1. Run `helm history kyberware` in the namespace of the installation. Find the last revision that has the previous release in the column `APP VERSION` and the status `superseded`.
2. Run `helm rollback kyberware <revision> --wait --timeout 20m`. The migration job does not run.
3. **Verification:** Do the last step of [Upgrade a Helm Installation](#upgrade-a-helm-installation) with the previous release. Use the CLI client of the previous release.

### Supply and Refresh the GeoIP Database

Country rules and the country statistics need a GeoIP database in the MaxMind format, a City or a Country edition. Rules and statistics for regions need a City edition. Kyberware does not include such a database. There are two ways to supply it:

| Who supplies the file | Docker Compose | Helm |
| :--- | :--- | :--- |
| You | Put the file into the host directory `KYBERWARE_GEOIP_DIR`. Set `KYBERWARE_GEOIP_PATH` to `/geoip/<file name>`. | Put the file on a volume that all `edge` pods can mount. Set `edge.config.geoIp.existingClaim` and `edge.config.geoIp.path`. |
| The control plane | It downloads the file and refreshes it every 7 days. Use the procedure below. | It downloads the file and refreshes it every 7 days. Use the procedure below. |

Each edge node looks at the file every 5 minutes. It loads a new file without a restart. When the new file is not correct, it keeps the data that it has. The edge node holds the file in memory. For a large City edition, increase its memory limit by two times the size of the file.

> **NOTICE — Licence of the Data:** You use the data under the licence of its provider, for example the [GeoLite licence](https://www.maxmind.com/en/geolite2/eula). It asks you to name the source, for example with the text "This product includes GeoLite Data created by MaxMind, available from https://www.maxmind.com". It also asks you to delete an old database within 30 days after a newer one is available. If you switch the refresh off, supply new files yourself or delete the file.

**Prerequisites:**

- A MaxMind account with a licence key. The [GeoLite account](https://www.maxmind.com/en/geolite2/signup) is free.
- The control plane can open `443/TCP` connections to `download.maxmind.com` and to `*.r2.cloudflarestorage.com`, where MaxMind redirects each download. It does not use an HTTP proxy.
- For Helm: a storage class with the access mode `ReadWriteMany`, for example on NFS. The user ID `1654` must be able to write to its volumes.

**Kubernetes without `ReadWriteMany`:** Supply the file yourself, and do not switch the refresh on. If you switch it on, the volume claim stays `Pending`, the new pods do not start, and `helm upgrade` ends with an error. The old pods continue. To go back, set `geoIpUpdate.enabled` to `false` and run `helm upgrade` again. Your own volume has a similar limit: if the `edge` pods run on more than one node, its claim needs the access mode `ReadOnlyMany` or `ReadWriteMany`. If you have no such volume, mount the file with `edge.extraVolumes` and `edge.extraVolumeMounts`, for example from a directory that each node has (`hostPath`), and set `edge.config.geoIp.path`.

**Docker Compose:**

1. In `deploy/.env`, set these variables:
   ```sh
   KYBERWARE_GEOIP_PATH=/var/lib/kyberware/geoip/geoip.mmdb
   KYBERWARE_GEOIP_UPDATE_ENABLED=true
   KYBERWARE_GEOIP_ACCOUNT_ID=<account ID>
   KYBERWARE_GEOIP_LICENSE_KEY=<licence key>
   ```

   > **CAUTION — Stop of the Control Plane:** If one of these settings is missing or not valid, for example a relative path, `kyberware-control` does not start. The API, the CLI, and the SDK requests (`/v1/*`) then fail until you correct the setting. The short links of a running installation continue to work.
2. Run `docker compose up -d`.
3. **Verification:** After 1 minute, run `docker compose ps kyberware-control`. The status must be `healthy`. After 6 minutes, run `docker compose logs kyberware-edge`. The log of each edge node must have the line `Geographic database /var/lib/kyberware/geoip/geoip.mmdb loaded`.

**Helm:**

1. Add these values to your values file:
   ```yaml
   geoIpUpdate:
     enabled: true
     accountId: "<account ID>"
     persistence:
       storageClassName: "<storage class with ReadWriteMany>"
   ```
2. Set `secrets.geoIpLicenseKey` to the licence key. With `secrets.existingSecret`, put this value in that Secret instead, under the key `geoip-license-key`.
3. Run `helm upgrade` ([Upgrade a Helm Installation](#upgrade-a-helm-installation)).
4. **Verification:** Run `kubectl get pvc`. The claim that ends with `-geoip` must show `Bound`. After 6 minutes, the log of each `edge` pod must have the line `Geographic database /geoip/geoip.mmdb loaded`.

To use the City edition, write `GeoLite2-City` in both URLs (`KYBERWARE_GEOIP_DOWNLOAD_URL` and `KYBERWARE_GEOIP_CHECKSUM_URL`, or `geoIpUpdate.downloadUrl` and `geoIpUpdate.checksumUrl`). The control plane downloads the new edition when it starts again. To use a mirror in your own network, set the two URLs and `KYBERWARE_GEOIP_ALLOW_PRIVATE_SOURCE=true` (`geoIpUpdate.allowPrivateSource`). If the mirror has no file with the SHA-256, set an empty checksum URL.

To switch the refresh off with Docker Compose, set `KYBERWARE_GEOIP_UPDATE_ENABLED=false` and run `docker compose up -d`. The edge nodes continue to use the file until you also set an empty `KYBERWARE_GEOIP_PATH`. To delete the file, run `docker compose exec kyberware-control rm /var/lib/kyberware/geoip/geoip.mmdb`. With Helm, set `geoIpUpdate.enabled` to `false`. Helm then deletes the volume claim that the chart made.

Three metrics show the state. `kyberware_geoip_available` is `0` when the edge node has no database. `kyberware_geoip_build_timestamp_seconds` is the time at which the provider built the database. `kyberware_worker_runs_total` with `exported_job="kyberware.worker.geoip-update"` and `outcome="failed"` counts the refreshes that failed. In `/metrics`, this label has the name `job`. Prometheus uses `job` for its own target, so it changes the name to `exported_job`. For example, `time() - kyberware_geoip_build_timestamp_seconds > 30 * 86400` is an alert rule for an old database.

### Metrics

Both services have metrics, but they do not publish them by default. Select one output:

| Output | Docker Compose | Helm |
| :--- | :--- | :--- |
| OpenTelemetry collector | Set `KYBERWARE_OTLP_ENDPOINT` in `.env`. | Set `config.telemetry.otlpEndpoint`, and add the collector to `networkPolicy.edge.extraEgress`. |
| Prometheus (`GET /metrics`) | Set `Kyberware__Telemetry__ExposePrometheusMetrics` to `true` in the `environment` of both services (`docker-compose.override.yml`). | Install the Prometheus Operator. Set `serviceMonitor.enabled` to `true`, and set `secrets.metricsScrapeToken` to a random value. With `secrets.existingSecret`, put this value in that Secret instead, under the key `metrics-scrape-token`. If your Prometheus selects ServiceMonitors by a label, also set `serviceMonitor.labels`. For kube-prometheus-stack, this is `release: <name of its Helm release>` by default. If Prometheus is not in the namespace `monitoring`, also set `networkPolicy.monitoring.namespaceSelector`. |

> **CAUTION — Open Metrics:** With Docker Compose, everybody in the Docker network can read `/metrics`. To prevent this, also set `Kyberware__Telemetry__PrometheusScrapeToken`. Caddy does not forward `/metrics`, so Prometheus must be in this network.

### Webhook Signing Keys

The control plane signs each webhook delivery with an Ed25519 key (`v2` in the `Kyberware-Signature` header). A receiver checks this signature with the public key from `https://<your-domain>/.well-known/jwks.json`.

- **Rotation:** The control plane replaces the key every 90 days. The new key is in the document one day before it signs. The old key stays in the document for 7 days after its last signature. To change these periods, set `KYBERWARE_KEY_ROTATION_DAYS` and `KYBERWARE_KEY_OVERLAP_DAYS` in `.env`, or `control.config.keyRotationDays` and `control.config.keyOverlapDays` in the Helm values.
- **Receivers:** Select the key by the `kid` of the header. If your copy of the document does not have this `kid`, read the document again. Do not store one public key permanently.
- **Other parts and keys:** A later release can add a further part to the header, for example a version or an identifier of a key, and keys with another `kty`, `alg`, or `crv` to the document. Ignore each part and each key that you do not know, and check the signature with the ones that you know.
- **Repeated events:** The `id` in the payload identifies the event. It is the same for each attempt and for each webhook that gets this event. Ignore an event if your endpoint already has its `id`.
- **No rotation:** Set `Kyberware__Workers__KeyRotation__Enabled` to `false` for `kyberware-control`: in its `environment` (`docker-compose.override.yml`), or in `control.config.extra` of the Helm values. A new key that is already in the document still replaces the old one. Thus set the variable before that.

**To use your own key:** Your key signs instead of the keys of Kyberware, and the rotation stops. The old key stays in the document for 7 days. If the rotation never ran, the old key leaves the document when your key starts to sign.

1. Make a private key with `openssl rand -base64 32`.
2. With Docker Compose, set `KYBERWARE_WEBHOOK_PRIVATE_KEY` in `.env` to this private key. Then add these variables to `deploy/docker-compose.override.yml`. If you do not have this file, make it:
   ```yaml
   services:
     kyberware-control:
       environment:
         Kyberware__Crypto__Keys__0__Kid: own-2027-01
         Kyberware__Crypto__Keys__0__Algorithm: Ed25519
         Kyberware__Crypto__Keys__0__PrivateKey: ${KYBERWARE_WEBHOOK_PRIVATE_KEY:?}
         Kyberware__Crypto__Keys__0__Purpose: webhook
   ```
   With Helm, set the same variables in `control.extraEnv`. Read the private key from a Secret (`valueFrom`), and back up this Secret.
3. Run `docker compose up -d` or `helm upgrade`.
4. **Verification:** Open `https://<your-domain>/.well-known/jwks.json`. The document must have the `Kid` of your key.

The `Kid` is a name of 1 to 64 letters, digits, `-`, or `_`. Give each key a new name. These variables are optional:

| Variable | Value |
|---|---|
| `Kyberware__Crypto__Keys__0__NotBefore` | The start of the key, for example `"2027-01-15T12:00:00Z"`. In `docker-compose.override.yml`, write the quotation marks. Without them, Docker Compose changes the time, and the control plane does not start. With more than one control plane pod, use a time after the rollout. Each pod then publishes the key before a pod signs with it. |
| `Kyberware__Crypto__Keys__0__NotAfter` | The end of the key, in the same format. The key signs until this time, and it stays in the document for 7 days more. |
| `Kyberware__Crypto__Keys__0__IsCurrent` | `true` for the key that signs, when you have more than one key. Only one key can have this value. |

**To replace your own key:**

1. Add the new key with a free index (`Keys__1`), a new `Kid`, and a variable of its own in `.env`. With more than one control plane pod, also set its `NotBefore`.
2. Set `IsCurrent` of the new key to `true`, and remove `IsCurrent` from the old key.
3. Run `docker compose up -d` or `helm upgrade`.
4. Seven days after the new key starts to sign, remove the old key.
5. **Verification:** Open `https://<your-domain>/.well-known/jwks.json`. The document must have the `Kid` of the new key, but not the `Kid` of the old key.

**To go back to the rotation:**

> **CAUTION — Key Without an End:** If you remove your key and did not set `NotAfter` first, the key that Kyberware derives from `KYBERWARE_MASTER_SECRET` signs again, until the next replacement. This is also true when this key leaked before. With more than one control plane pod, receivers can refuse deliveries during the rollout. To prevent this, obey the steps.

1. Make sure that the rotation is on.
2. Set `NotAfter` of your key to a time at least two days later, in the format of the table above, and run `docker compose up -d` or `helm upgrade`. Before the end of your key, the control plane publishes a new key, which signs after it.
3. Seven days after the end of your key, remove its variables.
4. **Verification:** Open `https://<your-domain>/.well-known/jwks.json`. The document must have a `kid` that starts with `whk-`, but not the `Kid` of your key.

**If a signing key leaks**, replace it immediately:

1. Set your own key without `NotBefore`. If your own key leaked, replace it with a new key in this step. Do not keep the leaked key for 7 days.
2. Run `docker compose up -d`, or `helm upgrade` with `--wait`. All control plane pods must have the new key before the next step.
3. End the stored keys: `docker compose exec -T postgres psql -U kyberware -d kyberware -c "UPDATE signing_keys SET is_current = false, not_after = now() WHERE purpose = 'webhook'"`. If you changed `POSTGRES_USER` or `POSTGRES_DB`, use your values. With Helm, run the `UPDATE` statement on your PostgreSQL server.
4. **Verification:** After 15 minutes, open `https://<your-domain>/.well-known/jwks.json`. The document must not have the `kid` of the leaked key. If it has this `kid`, do step 3 again.

With more than one control plane pod, receivers can refuse deliveries during this rollout. To send them again, an owner of each tenant runs `kyberware webhooks deliveries replay-dead`, because the command acts only on one tenant.

### Troubleshooting

| Symptom | Cause | Remedy |
|---|---|---|
| The bootstrap owner key does not sign in after a new installation. | The database is not ready, or the control plane does not accept the key. | In the log of the control plane (`docker compose logs kyberware-control`, or `kubectl logs` with Helm), look for `ControlBootstrapService`. The next line gives the reason. While the bootstrap waits for the database, the control plane tries again by itself, and a restart is not necessary. If you change the key, run `docker compose up -d` or `helm upgrade`. If the key is in your own Secret (`secrets.existingSecret`), run `kubectl rollout restart deploy/kyberware-control` instead, because `helm upgrade` does not start a new pod. |
| Universal Links or App Links do not open the app. | `KYBERWARE_TLS=internal`. Apple and Google accept association files only over HTTPS with a publicly trusted certificate. | Set `KYBERWARE_TLS` to your ACME e-mail address and use a public custom domain. |
| `kyberware domains verify localhost` fails. | `localhost` is an internal name. | No action is necessary in local development. Verify a public custom domain. |
| `kyberware links qr <link>` fails against the local stack. | The local stack serves the edge node over plain HTTP on port `8080`. | Add `--edge-url http://localhost:8080`. |
| Uncached short links and control plane routes return HTTP `503`. | PostgreSQL is not available. | Run `docker compose logs postgres`. Start PostgreSQL again with `docker compose up -d postgres`. |
| `POST /_dl/consent` fails. | Valkey is not available, and the replay check fails closed. | Run `docker compose logs valkey`. Start Valkey again with `docker compose up -d valkey`. |
| Country rules do not match, and `GET /readyz` of the edge node shows `resolve: Degraded`. | The edge node has no GeoIP database at `KYBERWARE_GEOIP_PATH`. | Run `docker compose logs kyberware-edge` and look for `Geographic database`. If the control plane downloads the file, run `docker compose logs kyberware-control` and look for `geoip-update`. `answered 401` means a wrong account ID or licence key. `cannot write to` means a path outside the `geoip_data` volume. `permitted target` means a source with an internal address. |
| After a change of the GeoIP refresh, `docker compose up -d` ends with an error, and `kyberware-control` restarts again and again. | A setting of the refresh is missing or not valid. | Run `docker compose logs kyberware-control` and look for `Kyberware:Workers:GeoIpUpdate`. The text after it names the setting (`DatabasePath` is `KYBERWARE_GEOIP_PATH`). Correct `deploy/.env`, then run `docker compose up -d` again. |
| `docker compose up -d` ends with an error, `migrate` shows `Exited (1)`, and the short links do not answer. | A backup or an open transaction locks a table that the migration changes. | Run `docker compose logs migrate` to see the reason. End the backup or the transaction, then run `docker compose up -d` again. |
| `migrate` ends with an error, and its log names `ConnectionStrings__PostgresControl` or `ConnectionStrings__PostgresEdge`. | The role of a service has no name or no password, its password is wrong, or the role does not exist on an external server. | Set both variables of the role in `deploy/.env`: `KYBERWARE_CONTROL_DB_USER` and `KYBERWARE_CONTROL_DB_PASSWORD`, or `KYBERWARE_EDGE_DB_USER` and `KYBERWARE_EDGE_DB_PASSWORD`. For an external server, read [Database Roles](#database-roles). |
| `GET /readyz` of the edge node shows `database: Degraded`, and short links return HTTP `503`. | PostgreSQL does not answer, or the role of the edge node has no rights in the database. | Run `docker compose logs kyberware-edge`. If the log has `permission denied for table links`, start the database migration, because it gives the role its rights: run `docker compose run --rm migrate`, or `helm upgrade` with Helm. |
| The control plane or the edge node does not start, and its log has `has a new name since 1.0.0-b1`. | A setting has its old name, and its value is not the default. | The log has the new name. Give the new name the same value. Then you can remove the old name. |
| The control plane or the edge node does not start, and its log names `Kyberware:Crypto:Keys`. | A value of your own signing key is not readable, a variable has no index of the key, or `PublicKey` does not belong to `PrivateKey`. | The log names the key and the setting. In a Compose file, write a time in quotation marks. Write `IsCurrent` as `true` or `false`. Give each variable the index of the key, for example `Kyberware__Crypto__Keys__0__Kid`. Remove `PublicKey`: the service calculates it. |
| SDK requests return HTTP `429`. | The rate limits apply per `install_id` and caller network. Without forwarded headers, all clients share the network of the proxy. When a server of your own relays the calls, all users share the network of this server. | Configure the forwarded headers of the proxy, so that `kyberware-control` sees the real client IPs. For a server that relays the calls, raise `KYBERWARE_RESOLVE_PER_NETWORK_PER_MINUTE`, `KYBERWARE_LINK_RESOLVE_PER_NETWORK_PER_MINUTE`, and `KYBERWARE_EVENTS_PER_NETWORK_PER_MINUTE`. With Helm, raise the values in `control.config.rateLimits`. |

### Erase an Old Installation ID

Before `1.0.0-b1`, the control plane stored each `install_id` that a client sent. The API and the CLI cannot erase an identifier with white space, a control character, or a slash, or the identifiers `.` and `..`. The SDKs send a UUID, so only a client of your own can have sent such an identifier. The operator erases it in the database.

**Prerequisites:** A running stack and a shell on the server in the `deploy` directory. With Helm, run the SQL statements on your PostgreSQL server.

1. Open the database: `docker compose exec postgres psql -U kyberware -d kyberware`. If you changed `POSTGRES_USER` or `POSTGRES_DB`, use your values.
2. List the old identifiers. The list shows a line break as `\n` and a tab as `\t`.

   ```sql
   SELECT id, tenant_id, to_json(install_id) AS install_id FROM installs
   WHERE install_id ~ '[\u0001-\u0020\u007f-\u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000/]' OR install_id IN ('.', '..');
   ```

   > **WARNING — Irreversible Data Loss:** Step 3 deletes all data of one identifier in one tenant. Without a backup, you cannot recover the data. First compare `tenant_id` and `install_id` in the list with the request of the person.
3. Erase one identifier. Write its `id` from the list in place of `<id>`. The last `DELETE` also removes the attributions. These statements write no entry to the audit log.

   ```sql
   BEGIN;
   CREATE TEMPORARY TABLE erased ON COMMIT DROP AS SELECT tenant_id, install_id FROM installs WHERE id = '<id>';
   DELETE FROM sdk_events s USING erased e WHERE s.tenant_id = e.tenant_id AND s.install_id = e.install_id;
   UPDATE webhook_deliveries d SET payload = jsonb_set(d.payload, '{data,install_id}', '"[erased]"')
   FROM erased e WHERE d.tenant_id = e.tenant_id AND d.payload->'data'->>'install_id' = e.install_id;
   DELETE FROM installs i USING erased e WHERE i.tenant_id = e.tenant_id AND i.install_id = e.install_id;
   COMMIT;
   ```
4. **Verification:** Run the statement of step 2 again. The list must not have the identifier.

### Decommission and Erase the Data

> **WARNING — Irreversible Data Loss:** `docker compose down -v` deletes the `postgres_data`, `caddy_data`, `caddy_config`, and `geoip_data` volumes. Without a backup, you cannot recover the data. If you must keep the data, make a final backup first.

1. Open the `deploy` directory.
2. Run `docker compose down -v`.
3. Delete `deploy/.env`, `deploy/docker-compose.override.yml`, and each backup copy that you do not need.
4. Remove the DNS records that point your custom domains to the server.
5. **Verification:** Run `docker volume ls`. The list must not show the volumes of this stack that end with `postgres_data`, `caddy_data`, `caddy_config`, or `geoip_data`.

---

## SDK Integration

**Target audience:** Mobile and Frontend Developers

| Platform | Package | Minimum Version | Documentation |
|---|---|---|---|
| **Web** | `@kyberware/web` | ES2020+ (script-tag build under 10 kB gzip) | [sdk/web/README.md](sdk/web/README.md) |
| **Android** | `net.kyberware:kyberware-sdk` | Android 7.0 (API 24) | [sdk/android/README.md](sdk/android/README.md) |
| **iOS** | `KyberwareSDK` (SwiftPM) | iOS 15.0 (Swift 6) | [sdk/ios/README.md](sdk/ios/README.md) |

- **Authentication:** Configure each SDK with a publishable SDK key (`Authorization: Bearer kybsdk_...`). SDK keys can only call ingestion routes (`/v1/resolve`, `/v1/resolve-link`, `/v1/events`, `/v1/login-hints`) and cannot access `/api/v1/*`.
- **Endpoint URL:** Set the SDK endpoint to the host that routes `/v1/*` to `kyberware-control`. By default, this host is your custom domain. With `values-production.yaml`, it is `ingress.controlHost`.
- **Consent of the user:** Give each decision of the user to the SDK. [docs/sdk-consent.md](docs/sdk-consent.md) says what the SDKs store, send, and delete when the user gives or withdraws a consent.

---

## Management API Reference

- **OpenAPI Specification:** [`src/Kyberware.Control/openapi/kyberware-control.json`](src/Kyberware.Control/openapi/kyberware-control.json). It has the credential, the role, the answers, and the permitted values of each route.
- **Interactive Reference:** The control plane serves `/openapi/v1.json` and `/scalar/v1` on port `8081` in the `Development` environment. In other environments, it serves them only when `Kyberware:Control:ExposeApiDocs` is `true`. By default, the public custom domain does not expose them.
- **Stability:** The API, the webhooks, the public routes of the edge node, the configuration keys, and the public classes and functions of the SDKs are stable from `1.0.0-b1`. [docs/api-stability.md](docs/api-stability.md) says how they can change, and gives the conventions of the API. A deprecated route has the header `Deprecation` in each answer.
- **Authentication:** Send `Authorization: Bearer kyberware_...` with a scoped API key, or sign in through OIDC SSO in the CLI client (`kyberware login --sso`).
- **Error Format:** The API returns errors as RFC 9457 Problem Details with a type under `https://kyberware.net/problems/`. For a value that is not valid, `errors` names the parameter or the member. `trace_id` finds the request in the log of the control plane.
- **Lists:** A page of a list has 50 items if you do not send `limit` (at most 200). If the answer has `next_cursor`, send this value as `cursor` with the same filters to get the next page.
- **Strict Requests:** `/api/v1/*` refuses a query parameter or a member that the route does not have (HTTP `400`). A time without `Z` and without an offset is UTC.
- **Partial Changes:** In a `PATCH`, an absent member does not change. `null` clears the member, and another value replaces it. A list or an object is replaced as a whole.
- **Idempotency:** Mutation routes on links, campaigns, domains, apps, tenants, and keys accept an `Idempotency-Key` header with 1 to 255 characters. A retry of an API key or SDK key creation returns HTTP `409` (`one_time_secret`). The control plane shows each secret only once and stores only its Argon2id hash. Webhook creation, webhook tests, delivery replays, claim codes, and privacy erasure do not accept `Idempotency-Key`. The header `Idempotency-Replayed: true` marks a stored answer. A repeated bulk import with the same key imports nothing, and its answer is the summary of the first import.

---

## Privacy and Data Lifecycle

- **Tenant Consent Modes:**
  - `off`: Counts clicks, but stores no data about the visitor and no data of the SDKs in the database. The rate limits use the network or the IP address of a request, its `install_id`, and a slug that does not exist. They keep these values in memory or in Valkey, for one hour at most by default. A click event has, for example, the time, the short link, and the channel. Short links still open the correct screen of an installed app.
  - `aggregate_only` (default): Counts clicks and installs, but does not connect them. When a short link opens an installed app, the app reports it, and the control plane stores which installation opened which short link (`direct_open`). A click event also has a click identifier, the hash of the IP address, the browser, the operating system, and the device class. It has the country, the region, the language, and the host of the referrer too. For the full list, see [docs/arch.md](docs/arch.md#3-main-data-flows).
  - `full`: Matches clicks to installs only when the visitor grants attribution consent on the interstitial or via the `dl_consent` query parameter.
  - A new consent mode applies to the next click and the next request of an SDK. Without Valkey, an edge node can use the old mode for up to 30 seconds. If Valkey does not answer during the change, this time is up to 10 minutes. With a PostgreSQL read replica, a click in the first moment after the change can keep the old mode in use for about 6 seconds, or for up to 10 minutes when the replica is more than 3 seconds behind. The change does not delete stored data: the SDK events go after 30 days by default, and the installs stay until you erase them. After a change from `off` to a different mode, the statistics count each installation that is not stored yet as a new install at its first request.
  - A custom domain can have a stricter consent mode than its tenant. For example, when the tenant has `aggregate_only` and each of its domains has `off`, a click event has no data about the visitor. The control plane then stores the data of the SDKs, but no `link_open` event with a URL on one of these domains. A new domain has the consent mode of its tenant until you set a stricter one.
- **IP Address Storage:** `KYBERWARE_IP_STORAGE` restricts client IP derivation (`none`, `hash_only` [default, daily rotated salt], `prefix`, or `full`). By default, Kyberware does not store raw IP addresses.
- **SDK Consent Enforcement:** Without analytics consent, the Web SDK drops each event, and the iOS and Android SDKs drop each event except `link_open`. This is the default, and an iOS or Android app can switch it off. Without attribution consent, the SDKs send no install referrer, claim code, login key, or device signals, and the Web SDK does not call `/v1/resolve` at all. `/v1/resolve` gives a match only in `full`, and only to a request with this consent. This is also true for a match that is already stored, for example the `direct_open` of a `link_open`. When the user withdraws a consent, the SDKs delete the data of this consent on the device. For the complete rules, see [docs/sdk-consent.md](docs/sdk-consent.md). In `aggregate_only` and `full`, the control plane stores the events that an app sends. In `off`, it stores none of them.
- **Installation ID on the Device:** The iOS and Android SDKs create a random installation ID (`install_id`) when your app starts them, and keep it on the device. The consent mode does not change this. If you need the consent of the user for it, start the SDK only after the user agrees. When the user withdraws this consent, call `Kyberware.deleteLocalData()`, which deletes the ID and all other data of the SDK on the device (see the [SDK guides](#sdk-integration)).
- **Data Erasure:** `kyberware privacy erase <install-id>` (`DELETE /api/v1/privacy/installs/{install_id}`) deletes the `installs`, `attributions`, and `sdk_events` rows of that `install_id` in PostgreSQL. It also replaces `install_id` with `[erased]` in the stored `webhook_deliveries` payloads. The API and the CLI refuse an identifier with white space, a control character, or a slash. If an older version stored one, see [Erase an Old Installation ID](#erase-an-old-installation-id). The erasure does not reach copies outside PostgreSQL: payloads that external webhook endpoints received, and data that you copied to ClickHouse. It also leaves claim codes, login hints, and click events, because they have no `install_id`. By default, a claim code expires after 60 minutes and a login hint after 24 hours. The retention worker deletes both one day later, and click events after 30 days.
- **Data Export:** `kyberware export` (`GET /api/v1/exports/tenant`) downloads a ZIP archive with the tenant configuration, attribution records, abuse reports, and audit logs.

---

## Known Limitations

- **Beta Pre-Release:** Kyberware uses the GA releases of .NET 11, Entity Framework Core 11.0.1, and Npgsql 11.0.0. The behavior can change before `1.0.0-RC1`. From `1.0.0-b1`, the API and the configuration keys change only by the rules in [docs/api-stability.md](docs/api-stability.md).
- **Unsigned CLI Binaries:** The release binaries have no Authenticode signature and no Apple notarization. Windows SmartScreen and macOS Gatekeeper show a warning at the first start. Verify the Sigstore signatures as [docs/cli.md](docs/cli.md#verify-the-download) describes.
- **SDK Registry Distribution:** The Web SDK is not on npm yet. Each release from `1.0.0-b1` on has the Web SDK and the Android SDK as signed files, and SwiftPM gets `KyberwareSDK` from this repository. The [SDK guides](#sdk-integration) have the commands. CocoaPods trunk is read-only, so the project does not use it.
- **GeoIP Database:** Country routing rules and geographic breakdowns require a GeoIP database, which Kyberware does not include ([Supply and Refresh the GeoIP Database](#supply-and-refresh-the-geoip-database)). In Kubernetes, the automatic refresh requires a volume with the access mode `ReadWriteMany`. Without one, supply the file yourself.
- **ClickHouse Provider:** The ClickHouse provider is experimental and strictly read-only. Kyberware does not register `ClickHouseEventSink` for writes. Kyberware writes click events and SDK events to PostgreSQL. The operator manages the replication to ClickHouse (see [docs/clickhouse-sync.md](docs/clickhouse-sync.md)).
- **Database Outages:** During a PostgreSQL outage, edge nodes resolve cached short links only until the L1 (30 s) and L2 (10 min) entries expire. Edge nodes drop the click events of the outage. The metric `kyberware_click_events_dropped_total` counts them.
- **SDK Rate Limits:** These are the default limits for each tenant. One `install_id` can call `/v1/resolve` 5 times per hour. It can send 120 events to `/v1/events` at once, and then 60 events per minute. It can call `/v1/resolve-link` 60 times at once, and then 30 times per minute. One caller network (`/24` or `/48`) can call `/v1/resolve` and `/v1/resolve-link` 600 times per minute each, send 6,000 events per minute, and call `/v1/login-hints` 60 times per minute. Without an `install_id`, it can call `/v1/resolve-link` 30 times per minute. In one minute, it can name 20 different slugs that do not exist, in calls of `/v1/resolve-link` and in `link_open` events together. After that, each further call of `/v1/resolve-link` gets HTTP `429` until the minute is over. `/v1/events` then stores each `link_open` of this network as usual, but makes no `direct_open` attribution from it. The statistics count a direct open only by its attribution, so these opens are missing there. The metric `kyberware_attribution_rejected_total` counts each such batch with the label `outcome="network_rate_limited"`. The network limits of `/v1/resolve`, `/v1/resolve-link`, and `/v1/events` do not apply to private addresses. They are in `deploy/.env.example`, and in `control.config.rateLimits` of the Helm values. The value 0 switches a limit off. Without the limit of `/v1/resolve-link`, each person who has an SDK key can test any number of slugs. The other limits are in `Kyberware:RateLimits`. Configure the forwarded headers of the proxy, so that `kyberware-control` sees the real client IPs.
- **Rate Limits With Several Replicas:** All replicas count together in Valkey. Without Valkey, each limit applies to each replica. The limits of parallel bulk imports and of parallel statistics streams always apply to each replica.
- **Single-Domain TLS/Ingress:** Docker Compose (`Caddyfile`) and Helm (`ingress.host`) configure automatic TLS and routing for one primary custom domain. Additional custom domains need manual Caddy or Ingress rules until version `1.1`.
- **Firebase Dynamic Links Import:** `kyberware links import <file> --from firebase` does not import the iPad settings and the minimum app versions of a link. A short link with a path before the slug (`/share/abcd`) needs a redirect in your reverse proxy. If two slugs differ only in upper and lower case, you can keep only one of the links. For the procedure, see [docs/cli.md](docs/cli.md#move-from-firebase-dynamic-links).
- **Default Consent Mode Variable:** `KYBERWARE_CONSENT_MODE` is only a default. The control plane gives it to the first tenant at the first start. Each later tenant without a consent mode of its own gets it too. The variable does not change an existing tenant. To change your own tenant, run `kyberware workspace edit --consent-mode full` with an owner key of this tenant. Each owner of a tenant can do this, and no setting of the instance prevents it. If you operate an instance for other organisations, see [docs/cli.md](docs/cli.md#workspace-and-workspaces). To change a different tenant, run `kyberware workspaces edit <workspace> --consent-mode full` as the instance operator (see [docs/cli.md](docs/cli.md#instance-operator)).
- **Deferred Deep Links Without an Interstitial:** Use `app_or_store` routing rules for deferred deep links, without `interstitial: never`. A `store_only` rule always redirects to the store. It does not show the zero-JS consent prompt or an iOS claim code. An `app_or_store` rule with `interstitial: never` does the same, except in an in-app browser. The import from Firebase makes such a rule for iOS when a link has a forced redirect and goes to the App Store.
- **Languages of the Pages:** The interstitial and the error pages have four languages: English, Slovak, Czech, and German. No setting adds a language, changes a text, or gives a short link a fixed language. The words that Kyberware adds to an Open Graph preview or a QR code are only in English, and so are the JSON error answers. An Open Graph preview shows your title and your description without a change.
- **Local Development Caveats:** `kyberware domains verify localhost` fails because `localhost` is an internal name. With the local HTTP Compose stack, `kyberware links qr <link>` requires `--edge-url http://localhost:8080`.
- **Valkey-Optional Helm Mode:** Without Valkey, the replay protection of `POST /_dl/consent` uses per-pod memory (`InMemoryTokenReplayGuard`). Cache invalidations do not reach the other pods.
- **Key Rotation:** The control plane replaces only the webhook signing key. The key of the consent token on the edge nodes changes only when you change `KYBERWARE_EDGE_SECRET`. No command replaces a key immediately (see [Webhook Signing Keys](#webhook-signing-keys)).
- **Web Smart Banner Icon:** `data-banner` `iconUrl` must be an absolute `https://` URL. The Web SDK ignores a relative path.
- **Web SDK Without Attribution Consent:** When a visitor gives only the analytics consent, the events have a temporary `install_id` that changes at each page load. The statistics then count each page load with events as one install.

---

## Build and Test from Source

**Target audience:** Contributors and Developers

**Prerequisites:** .NET SDK 11 (`global.json` uses `Microsoft.Testing.Platform`), Node.js 22+ (for `sdk/web`), Python 3.12 (for the scripts in `.github/scripts/` and `tests/upgrade/`), and Docker (only for `Kyberware.IntegrationTests` and `tests/upgrade/`).

```sh
dotnet restore Kyberware.sln --locked-mode
dotnet build Kyberware.sln -c Release --no-restore
dotnet run --project tests/Kyberware.UnitTests -c Release
dotnet run --project tests/Kyberware.ContractTests -c Release
dotnet run --project tests/Kyberware.SecurityTests -c Release
dotnet run --project tests/Kyberware.Cli.Tests -c Release
dotnet run --project tests/Kyberware.IntegrationTests -c Release
```

**Verification:** Each test command ends with exit code `0`, and its summary shows `Failed: 0`.

- **Run the CLI client from source:** `dotnet run --project src/Kyberware.Cli -- --help`
- **Package the single-file CLI archive:** `python .github/scripts/cli-package.py package --rid win-x64 --out artifacts/cli --smoke always`
- **Upgrade an installation of the last release to your source, and go back (Linux):** `python3 tests/upgrade/upgrade.py compose --build --restore`. See [Database migrations and upgrades](CONTRIBUTING.md#database-migrations-and-upgrades).

---

## Contributions, Security, and License

- **Contributions and CLA:** Read [CONTRIBUTING.md](CONTRIBUTING.md) and sign the Contributor License Agreement ([CLA.md](CLA.md)) before you open a pull request.
- **Security Reports:** Report vulnerabilities privately according to [SECURITY.md](SECURITY.md) (`security@kyberware.net` or GitHub private vulnerability reporting).
- **Changelog:** Review release history and phpBB versioning rules in [CHANGELOG.md](CHANGELOG.md).
- **License:**
  - **Engine (all components outside `sdk/`):** [GNU Affero General Public License v3.0 only](LICENSE). See [NOTICE](NOTICE).
  - **Client SDKs (`sdk/` and `Package.swift`):** MIT License. You can include the SDKs in closed-source and commercial applications.
