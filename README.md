# Kyberware

Kyberware is a self-hosted engine for deep links and attribution. It uses .NET 11, EF Core 11, and PostgreSQL.

Kyberware runs short links on your own domain:

- It routes each visitor to a mobile app, an app store, or a web page.
- It publishes the association files that iOS Universal Links and Android App Links require.
- It tells a newly installed app which short link brought the visitor in (deferred deep link).
- It counts clicks, installs, and conversions, and it sends signed webhooks to your backend.

You manage Kyberware with a CLI client or with a REST API. Kyberware does not send click data to third-party vendors. Thus you keep full ownership of your routing infrastructure and your visitor data.

| Team | What Kyberware gives |
|---|---|
| Mobile developers | Deep links into your apps. Kyberware replaces link services that come to an end, for example Firebase Dynamic Links (January 11, 2027). |
| Product and growth teams | Campaigns, A/B tests, and the attribution of conversions. |
| Operators of a server for other organisations | Isolated tenants. Each tenant has its own custom domains, keys, and consent mode. |

> **NOTICE — Alpha Release (`1.0.0-a3`):** This release is an early preview. Automated pipelines build and test the containers, the CLI client, and the SDKs. The API and the configuration can change before `1.0.0-b1`, and the behavior before `1.0.0-RC1`. Read [Known Limitations](#known-limitations) before you deploy this release.

**Where to start:**

| You want to | Read |
|---|---|
| Understand Kyberware | [How Kyberware Works](#how-kyberware-works) |
| Try Kyberware on your computer | [Quick Start](#quick-start-local-development), and then [First Configuration](#first-configuration) |
| Install and operate Kyberware | The sections from [Prerequisites](#prerequisites) to [Decommission and Erase the Data](#decommission-and-erase-the-data), in this order |
| Decide which personal data Kyberware stores | [Privacy and Data Lifecycle](#privacy-and-data-lifecycle) |
| Add Kyberware to an app or a website | [SDK Integration](#sdk-integration) |
| Write a client of the API | [Management API Reference](#management-api-reference) |
| Change Kyberware itself | [Build and Test from Source](#build-and-test-from-source) |

[docs/glossary.md](docs/glossary.md) defines the terms of this manual.

---

## How Kyberware Works

**Audience:** readers who are new to Kyberware, and system architects.

### From the Click to the App

- **You create a short link** with the CLI client or the API. It has a slug and a web target. It can also have an app path, UTM parameters, Open Graph metadata, a validity window, and routing rules.
- **A visitor opens the short link, and the device has the app.** The operating system opens the app directly, through Universal Links or App Links.
- **A visitor opens the short link, and the device does not have the app.** An edge node answers:
  - A desktop browser goes to the web target.
  - With an app-or-store rule, a mobile browser gets an interstitial. This page has an app button and a link to the store.
  - A known social crawler gets an Open Graph preview.
- **The visitor opens the new app for the first time.** The SDK calls `POST /v1/resolve`, and the control plane connects the install with the earlier click. For this, it uses the Google Play install referrer, a six-character claim code (iOS), or a login hint from your website. As an option, it can also use a probabilistic match on device signals.
- **You read the results** with `kyberware stats` and `kyberware watch`, or you export them as CSV or Parquet. Your backend gets signed webhooks, for example `link.created`, `link.updated`, and `attribution.created`.

The control plane matches an install to a click only in the consent mode `full`, and only with the attribution consent of the visitor. For the consent modes, see [Privacy and Data Lifecycle](#privacy-and-data-lifecycle).

The interstitial and the error pages are in English, Slovak, Czech, or German. The `Accept-Language` header of the browser selects the language. The default is English.

### Components

```text
  Visitors                   Apps and websites (SDKs)     Operators (CLI client, REST API)
      |                               |                            |
      | HTTPS                         | HTTPS, /v1/*               | HTTPS, /api/*
      v                               v                            v
+---------------------------------------------------------------------------------------+
|  Caddy, or a Kubernetes Ingress: TLS and routing                                      |
+---------------------------------------------------------------------------------------+
      |                                        |
      | all other paths                        | /api/*, /v1/*, /abuse-reports,
      v                                        v /.well-known/jwks.json
+------------------------------+        +------------------------------------+
|  Edge nodes                  |        |  Control plane                     |
|  kyberware-edge              |        |  kyberware-control                 |-----> your webhook endpoints
+------------------------------+        +------------------------------------+
      |               |                      |               |          |
      v               v                      v               v          v
 +----------+    +-------------------------------+    +----------+   +-----------------------+
 |  Valkey  |    |  PostgreSQL: source of truth  |    |  Valkey  |   |  ClickHouse, optional |
 +----------+    +-------------------------------+    +----------+   +-----------------------+
```

| Component | What it does |
|---|---|
| **Caddy**, or a Kubernetes Ingress | Ends the TLS connection and sends each request to a service. Caddy supports HTTP/1.1, HTTP/2, and HTTP/3, and gets its certificates automatically (ACME). It does not forward `/metrics`. |
| **Edge node** (`kyberware-edge`) | Answers the visitors with redirects, interstitials, Open Graph previews, QR codes, and association files. It is stateless, so you can run more than one. |
| **Control plane** (`kyberware-control`) | Manages tenants, custom domains, apps, short links, and keys. It also takes the data of the SDKs, matches installs to clicks, sends webhooks, and runs the background jobs. |
| **PostgreSQL** 16 or later | Stores all data. The Compose file has PostgreSQL 19. |
| **Valkey** 8 | Has the shared cache and the counters of the rate limits, and carries messages between the services. |
| **ClickHouse** (optional, experimental) | Answers analytics queries. Kyberware only reads from it ([docs/clickhouse-sync.md](docs/clickhouse-sync.md)). |

- **Speed:** The load test opens 2,000 short links per second. Its limits are 25 ms for the p95 latency and 50 ms for the p99 latency.
- **No calls to third parties:** An edge node makes an Open Graph preview from stored metadata. It makes no outbound HTTP call.
- **Background jobs:** More than one replica of the control plane can run. A lock in PostgreSQL makes sure that only one replica does a job at a time.
- **Hardening:** Both services run as a non-root user, and .NET diagnostics are off (`DOTNET_EnableDiagnostics=0`). The Compose file and the Helm chart make the root file system read-only. The edge nodes never get `KYBERWARE_MASTER_SECRET`.

[docs/arch.md](docs/arch.md) has the details.

### Cache Levels

An edge node looks for a short link in L1, then in L2, and then in L3. It copies an answer from L3 into both caches.

| Level | Where | Who uses it | Lifetime by default |
|---|---|---|---|
| **L1** | HybridCache (.NET 11), in the memory of an edge node | This edge node | 30 seconds (`L1Seconds`) |
| **L2** | Valkey, in memory | All edge nodes | 10 minutes (`L2Minutes`) |
| **L3** | PostgreSQL, on disk | The complete installation | No end |

- **Other lifetimes:** An association file stays in the caches for 15 minutes, and a slug that does not exist for 15 seconds. A network that asks for too many of these slugs gets no answer for some time ([Rate Limits](#rate-limits)).
- **Changes:** When you change a short link or a custom domain, the control plane first writes the change to PostgreSQL. Then it deletes the entries in Valkey and tells all edge nodes to delete their own entries (channel `kyberware:cache:invalidation`).
- **Read replica of PostgreSQL** (`ConnectionStrings__PostgresRead`): A replica gets each change a little later. Thus the edge nodes delete the entries a second time, 3 to 6 seconds later. If the replica is more than 3 seconds behind, an old value can stay in use for up to 10 minutes.
- **Clicks:** A redirect never waits for the statistics. An edge node keeps up to 100,000 click events in memory. It writes them to PostgreSQL when it has 5,000 events, or after 250 ms. If the process stops abnormally, it loses the events in memory.

### Behavior During an Outage

**Valkey does not answer:**

- The short links continue to work, because the edge nodes read them from L1 and from PostgreSQL. A visitor does not wait for a stopped Valkey. If Valkey hangs, a visitor waits for about one second at most.
- Each replica counts the rate limits for itself.
- The consent form of the interstitial (`POST /_dl/consent`) does not work, because an edge node cannot check its single-use token.
- The edge nodes do not hear about a change. The control plane stores the change and writes a warning to its log. An edge node can use the old value for up to 30 seconds, and an old association file for up to 15 minutes.
- A different replica of the control plane can accept a revoked key for up to 60 seconds (`Kyberware:Identity:CredentialCacheSeconds`).
- When a service is connected to Valkey again, it deletes all entries or keys in its own cache.
- If Valkey only hangs for some seconds, the connection can stay. Then an old value can be in use for up to 10 minutes.

**PostgreSQL does not answer:**

- The edge nodes serve each short link that is in L1 or L2, until its entry expires. All other short links get HTTP `503`.
- The edge nodes lose the click events of this time.
- The API and the SDK routes answer with HTTP `503`.

---

## Prerequisites

**Audience:** system administrators. This section and the sections up to [Decommission and Erase the Data](#decommission-and-erase-the-data) follow the life of an installation.

For each installation, you need:

- **CLI client:** the `kyberware` CLI client on your computer, with the same release as the server ([docs/cli.md](docs/cli.md#install)).
- **Domain:** a domain for the short links, for example `go.example.com`, and the right to change its DNS records.
- **Certificate:** a publicly trusted certificate for this domain. Apple and Google get association files only over HTTPS, and only with such a certificate. With Docker Compose, Caddy gets the certificate for you.
- **Safe storage:** encrypted storage with restricted access, outside of the server, for the secrets and the backups.

| | Option A: Docker Compose | Option B: Helm |
|---|---|---|
| Computers | One Linux server with 2 CPUs, 4 GB of memory, and 20 GB of disk space. | A cluster with Kubernetes 1.29 or later. With the default values, the five pods request 1.2 CPUs and 1.1 GB of memory. |
| Tools | Docker Engine 24 or later with Docker Compose v2, and `openssl`. | Helm 3.14 or later, `kubectl`, and `openssl`. |
| Rights | The user `root`, or a user that can run `docker`. | The right to manage Deployments, Jobs, Secrets, Ingresses, and NetworkPolicies in one namespace. |
| Databases | The Compose file has them. | A PostgreSQL server, version 16 or later, that permits the extension `citext`. An administrator of this server that can create roles. A Valkey 8 server. |
| Inbound ports | `80/TCP`, `443/TCP`, and `443/UDP` from the internet. | The ports of your Ingress controller. |
| Outbound ports | `443/TCP` to the internet, and DNS. | The same. |

- **Docker Engine:** Use 29.8.2 or later if you can. It fixes CVE-2026-92543, which concerns the download of images.
- **Kubernetes 1.29:** Switch on the feature gate `PodLifecycleSleepAction`, or set `edge.preStopSleepSeconds` and `control.preStopSleepSeconds` to `0`.
- **Outbound connections:** The server downloads the images from `ghcr.io` and `docker.io`. Caddy asks a certificate authority. The control plane sends webhooks and checks your custom domains. The edge nodes only ask DNS, to check whether a search crawler is real.

---

## Installation

| Way | Use it for |
|---|---|
| [Quick Start](#quick-start-local-development) | A test or development on your own computer |
| [Option A](#option-a-single-server-docker-compose) | One server with all components |
| [Option B](#option-b-kubernetes-helm) | A Kubernetes cluster, with a PostgreSQL server and a Valkey server of your own |

### Quick Start (Local Development)

**Prerequisites:**

- Docker Engine 24 or later with Docker Compose v2, on Linux, macOS, or Windows.
- The source of Kyberware: `git clone https://github.com/MAGORS-organisation/Kyberware.NET.git`.
- The `kyberware` CLI client ([docs/cli.md](docs/cli.md#install)). As an alternative, install the .NET SDK 11, and write `dotnet run --project src/Kyberware.Cli --` in place of `kyberware`.
- Free TCP ports on `127.0.0.1`: `8080` (edge node), `8081` (control plane), `5432` (PostgreSQL), and `6379` (Valkey).
- Free ports `80/TCP`, `443/TCP`, and `443/UDP` for Caddy. To use other ports, first run the script of step 2 without its option. Then set `KYBERWARE_HTTP_PORT` and `KYBERWARE_HTTPS_PORT` in `deploy/.env`.

> **CAUTION — Not for Production:** This stack uses the environment `Development` and a certificate that no browser trusts. Do not use it for a public server.

1. Open the `deploy` directory.
2. Run `./setup-dev.sh --build` on Linux or macOS, or `.\setup-dev.ps1 -Build` in Windows PowerShell.

   The script makes `deploy/.env` with random secrets, `KYBERWARE_DOMAIN=localhost`, and `KYBERWARE_TLS=internal`. Then it builds the images and starts the stack. The file `docker-compose.dev.yml` binds the ports of the services to `127.0.0.1`.
3. **Verification:** Run `curl -i http://localhost:8080/healthz` and `curl -i http://localhost:8081/healthz`. Both services must return HTTP `200`.

Continue with [First Configuration](#first-configuration). To remove the stack with its data, run `docker compose down --volumes` in the `deploy` directory.

### Option A: Single Server (Docker Compose)

**Prerequisites:** the ones of [Prerequisites](#prerequisites), and:

- A DNS record that points your domain to the IP address of the server.
- The `deploy` directory of the release: `git clone --depth 1 --branch v<release> https://github.com/MAGORS-organisation/Kyberware.NET.git`.

You need these values for the file `.env`:

| Variable | Value |
|---|---|
| `KYBERWARE_DOMAIN` | The domain of your short links, for example `go.example.com`. |
| `KYBERWARE_TLS` | Your e-mail address. Caddy gives it to the certificate authority (ACME). The value `internal` makes a certificate that Apple and Google do not trust. |
| `POSTGRES_PASSWORD`, `KYBERWARE_CONTROL_DB_PASSWORD`, `KYBERWARE_EDGE_DB_PASSWORD`, `VALKEY_PASSWORD` | Four different passwords of letters and digits. Make each one with `openssl rand -hex 24`. |
| `KYBERWARE_MASTER_SECRET`, `KYBERWARE_EDGE_SECRET` | Two different secrets of 32 characters or more. Make each one with `openssl rand -base64 48`. |
| `KYBERWARE_BOOTSTRAP_INITIAL_API_KEY` | The bootstrap owner key, for the first start. Its comment in `.env.example` has the command that makes it. |

1. Open the `deploy` directory.
2. Copy `.env.example` to `.env`, and run `chmod 600 .env`. Only you can then read the secrets.

   > **WARNING — Data Loss:** If you set `POSTGRES_IMAGE` to PostgreSQL 16 or 17, you lose all data at the next `docker compose down`. The Compose file mounts the data path of PostgreSQL 18 and later. Keep `postgres:19`, or use an external server ([Database Roles](#database-roles)).

   > **WARNING — Key Loss:** Kyberware cannot work with its stored data if you lose or change `KYBERWARE_MASTER_SECRET` or `KYBERWARE_EDGE_SECRET`. A backup of the database does not have these secrets. Copy both to safe storage before you continue.
3. Set every `REQUIRED` variable in `.env`, and `KYBERWARE_BOOTSTRAP_INITIAL_API_KEY`. Use the values of the table above.
4. Run `docker compose up -d`.
5. **Verification:** Do these two checks:
   - Run `docker compose ps -a`. The service `migrate` must show `Exited (0)`, and each other service must show `healthy`.
   - Open `https://<your-domain>/healthz`. The response must be HTTP `200`. Caddy gets the certificate after its first start. If the browser shows a certificate error, wait one minute and try again.

Continue with [First Configuration](#first-configuration).

### Option B: Kubernetes (Helm)

**Prerequisites:** the ones of [Prerequisites](#prerequisites), and:

- A DNS record that points your domain to your Ingress controller.
- cert-manager with an issuer, or a certificate of your own for your domain.

The commands use the release name `kyberware` and your current namespace. Use the same name and namespace in all later procedures.

Helm keeps the values of an installation in the cluster, also the secrets. For production, put them into a Kubernetes Secret of your own: read [Use a Kubernetes Secret of Your Own](#use-a-kubernetes-secret-of-your-own) before you start.

1. Create the database and the three roles of Kyberware on your PostgreSQL server. Do steps 1 and 2 for an external PostgreSQL server in [Database Roles](#database-roles).
2. Create `my-values.yaml` with your domain, your certificate, the connection strings, and the networks of your two servers:
   ```yaml
   ingress:
     host: go.example.com
     tls:
       certManager:
         clusterIssuer: letsencrypt-prod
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
   - **Without cert-manager:** omit `tls`, and put your certificate into the Kubernetes TLS Secret `kyberware-tls`.
   - **Ingress controller:** the default is ingress-nginx in the namespace `ingress-nginx`. For a different one, also set `ingress.controller`, `ingress.className`, and `networkPolicy.ingressController`.
   - **Network policy:** the pods can connect only to the servers in `networkPolicy`.
3. Generate a bootstrap owner key and two secrets:
   ```sh
   owner_key="kyberware_$(LC_ALL=C tr -dc A-Za-z0-9 </dev/urandom | head -c 8)_$(LC_ALL=C tr -dc A-Za-z0-9 </dev/urandom | head -c 43)"
   master_secret="$(openssl rand -base64 48)"
   edge_secret="$(openssl rand -base64 48)"
   ```

   > **WARNING — Key Loss:** Kyberware cannot work with its stored data if you lose or change `master_secret` or `edge_secret`. A backup of the database does not have these secrets. Copy the three values to safe storage before you continue.

   > **CAUTION — Commas in `--set`:** Helm divides a value of `--set` at each comma. Put a Valkey connection string with commas into `my-values.yaml`, and not into `--set`.
4. Install the chart:
   ```sh
   helm install kyberware oci://ghcr.io/magors-organisation/charts/kyberware --version 1.0.0-a3 \
     -f my-values.yaml \
     --set secrets.masterSecret="$master_secret" \
     --set secrets.edgeSecret="$edge_secret" \
     --set secrets.bootstrapOwnerKey="$owner_key"
   ```
5. **Verification:** Do these three checks:
   - Run `kubectl get pods`. The migration job must show `Completed`. The `edge` and `control` pods must show `Running` and must be ready.
   - Look at the log of the migration job and at the roles of the services. Do steps 5 and 6 for an external PostgreSQL server in [Database Roles](#database-roles), but without `helm upgrade`.
   - Open `https://<your-domain>/healthz`. The response must be HTTP `200`.

Continue with [First Configuration](#first-configuration).

#### Use a Kubernetes Secret of Your Own

Do these steps in place of step 4 of the installation. The chart then reads all secrets and connection strings from your Secret.

1. Get the file `deploy/helm/kyberware/values-production.yaml` from the Git tag of the release (`v<release>`).
2. Create a Kubernetes Secret with all secrets and connection strings. The comment above `secrets` in this file lists the keys.
3. In this file, change each part with the comment `CHANGE ME`.

   > **WARNING — Too Many Rights:** Without the two key names of the next step, both services use the role that owns the tables. A person who takes control of an edge node can then read and change all data.
4. Below `secrets`, remove the comment signs in front of `keys` and the two key names.
5. In `my-values.yaml`, remove `externalPostgres` and `externalValkey`. The chart does not use them with a Secret of your own.
6. Run the command of step 4 without the three `--set` options. Put `-f values-production.yaml` in front of `-f my-values.yaml`, because the last file has priority.
7. **Verification:** Do step 5 of the installation.

---

## First Configuration

**Prerequisites:**

- An installation that passed its verification.
- The bootstrap owner key. With Docker Compose, it is the value of `KYBERWARE_BOOTSTRAP_INITIAL_API_KEY` in `deploy/.env`. With Helm, it is the value of `owner_key`.
- The address of the API and the domain of your short links:

| Installation | `<server>` | `<your-domain>` |
|---|---|---|
| Quick Start | `http://localhost:8081` | `localhost` |
| Option A | `https://go.example.com` | `go.example.com` |
| Option B | `https://go.example.com`, or the host in `ingress.controlHost` if you set it | `go.example.com` |

### Replace the Bootstrap Owner Key

On an empty database, the control plane creates the tenant `default`. It gives this tenant the bootstrap owner key with the name `root-bootstrap`.

> **WARNING — Full Control:** The bootstrap owner key gives full control of the tenant. Replace it immediately after your first sign-in. Never commit `deploy/.env` to version control.

1. Run `kyberware login --server <server>`. At the prompt, paste the bootstrap owner key.
2. Run `kyberware keys create --name <your-name> --role owner`.
3. Copy the new key to safe storage. The command shows the key only one time.
4. Run `kyberware login --server <server>` again. At the prompt, paste the new key.

   > **WARNING — Lost Access:** Without an owner key, you cannot manage the tenant, and no command restores the access. Do the next step only when the new key works. Make a second owner key, and keep it in safe storage.
5. Run `kyberware keys revoke root-bootstrap`.
6. **Verification:** Run `kyberware keys list`. The list must have your new key, but not `root-bootstrap`.

### Create Your First Short Link

`kyberware setup` does the steps of this procedure and of the next one, and asks you for each value. To do them one by one:

1. Run `kyberware domains add <your-domain>`.
2. If the command shows a DNS TXT record, publish this record at your DNS provider.
3. Run `kyberware domains verify <your-domain>`. Each check must pass. In the Quick Start, omit this step: `localhost` is an internal name, and the checks always fail.
4. Run `kyberware links create https://example.com/welcome`. The output has the address of the new short link.
5. **Verification:** Open the short link in a browser. In the Quick Start, open `http://localhost:8080/<slug>`. The browser must go to `https://example.com/welcome`.

### Open Your App from a Short Link

1. For an iOS app, run `kyberware apps add ios <bundle-id> --team-id <team-id> --store-id <store-id>`.
2. For an Android app, run `kyberware apps add android <package> --fingerprint <sha256>`.
3. Run `kyberware apps sdk-keys create <app>` for each app. Copy each key, because the command shows it only one time.
4. Run `kyberware links create https://example.com/welcome --app <bundle-id>`.
5. If you need deferred deep links, run `kyberware workspace edit --consent-mode full`. Before you do this, read [Privacy and Data Lifecycle](#privacy-and-data-lifecycle).
6. **Verification:** Do these two checks:
   - Run `kyberware links test <link> --preset iphone-safari`. The result must be the interstitial.
   - Open `https://<your-domain>/.well-known/apple-app-site-association` (iOS) and `https://<your-domain>/.well-known/assetlinks.json` (Android). The response must be HTTP `200` with the content type `application/json`.

> **NOTICE — Old Association Files:** After a change of an app or a domain, a device can keep the old association file for up to 7 days.

The developers of your apps continue with [SDK Integration](#sdk-integration).

---

## Operation and Maintenance

These rules apply to all procedures from here on:

- Run each `docker compose` command in the `deploy` directory on the server.
- If you changed `POSTGRES_USER` or `POSTGRES_DB`, write your values in place of `kyberware` in each `psql`, `pg_dump`, and `pg_restore` command.
- With Helm and an external PostgreSQL server, run each SQL statement on your server.
- `docker compose up -d` and `helm upgrade` also start the database migration, which waits until a backup (`pg_dump`) ends. With Docker Compose, the short links do not answer during this time. Thus do not start a service while a backup runs.

### Check the State

| You want to see | Docker Compose | Helm |
|---|---|---|
| The state of the services | `docker compose ps -a` | `kubectl get pods` |
| The log of the edge nodes | `docker compose logs kyberware-edge` | `kubectl logs -l app.kubernetes.io/component=edge` |
| The log of the control plane | `docker compose logs kyberware-control` | `kubectl logs -l app.kubernetes.io/component=control` |
| The log of the database migration | `docker compose logs migrate` | `kubectl logs job/kyberware-migrate`, for 10 minutes after its end |

- `https://<your-domain>/healthz` returns HTTP `200` when an edge node runs. This check does not look at PostgreSQL.
- `https://<your-domain>/readyz` always returns HTTP `200`, and has a line for each check of one edge node:
  - `database: Degraded` means that the edge node cannot read the short links in PostgreSQL.
  - `resolve: Degraded` means that the edge node has no GeoIP database at its configured path, or that it lost click events since its start.
- `kyberware status` shows what is not set up yet, and what needs your attention.

To stop Kyberware without a loss of data, run `docker compose stop`. To start it again, run `docker compose up -d`.

### Change a Setting

These files have the settings with their default values:

- **Docker Compose:** `deploy/.env.example`.
- **Helm:** `deploy/helm/kyberware/values.yaml`.
- **More keys of the services:** the file `appsettings.json` of the [edge node](src/Kyberware.Edge/appsettings.json) and of the [control plane](src/Kyberware.Control/appsettings.json). To set such a key, write two underscores in place of each colon. For example, the key `Kyberware:Telemetry:ExposePrometheusMetrics` becomes the variable `Kyberware__Telemetry__ExposePrometheusMetrics`.

**Docker Compose:**

1. Set the variable in `deploy/.env`. If `.env.example` does not have it, write it into `deploy/docker-compose.override.yml`. Make this file if it does not exist:
   ```yaml
   services:
     kyberware-control:
       environment:
         Kyberware__Telemetry__ExposePrometheusMetrics: "true"
   ```
2. Run `docker compose up -d`. Do not use `docker compose restart`, because the services then keep the old values.
3. **Verification:** Run `docker compose ps -a`. The service `migrate` must show `Exited (0)`, and each other service must show `healthy`. A service does not start with a value that is not valid. Its log then has the name of the setting.

**Helm:**

1. Set the value in `my-values.yaml`. If `values.yaml` does not have it, write the variable into `edge.config.extra` or `control.config.extra`.
2. Run `helm upgrade` (step 4 of [Upgrade a Helm Installation](#upgrade-a-helm-installation)).
3. **Verification:** Run `kubectl get pods`. Each `edge` and `control` pod must be ready.

### Add a Custom Domain

Caddy and the Helm chart serve one domain. For each additional domain, you must change the proxy yourself.

**Docker Compose:**

1. Add a DNS record that points the new domain to the server.
2. Add these lines to the end of `deploy/Caddyfile`. Write your domain in place of `go2.example.com`:
   ```text
   go2.example.com {
     tls {$KYBERWARE_TLS}
     encode zstd gzip
     import security_headers
     import kyberware_routes
   }

   http://go2.example.com {
     import well_known_routes
     handle {
       redir https://{host}{uri} 308
     }
   }
   ```
3. Run `docker compose restart caddy`. The short links do not answer for some seconds.
4. Run `kyberware domains add go2.example.com`.
5. **Verification:** Run `kyberware domains verify go2.example.com`. Each check must pass.

**Helm:** Make Ingress objects of your own for the new domain, with the rules of [templates/ingress.yaml](deploy/helm/kyberware/templates/ingress.yaml). Never redirect a path below `/.well-known`, because Apple and Google refuse a redirected association file. Then do steps 4 and 5.

### Database Roles

Kyberware signs in to PostgreSQL with three roles:

| Role | Who uses it | Rights |
|---|---|---|
| `kyberware` | The database migration, and you for a backup or an SQL command | It owns the tables. With Docker Compose, this is `POSTGRES_USER`, a superuser of the database server. |
| `kyberware_control` | The control plane | It reads and writes the data. It cannot change the schema, and it cannot change or delete an entry of the audit log. |
| `kyberware_edge` | The edge nodes | It reads short links, domains, apps, and tenants, and it writes clicks and claim codes. It cannot read a key, an installation, or a click. |

Each run of the database migration gives the two services their rights again. Thus a new release needs no `GRANT` from you. [docs/arch.md](docs/arch.md#5-deployment) has more information.

A new installation with Docker Compose has the three roles from the start. An installation from before `1.0.0-b1` has only the first role, for all services, and this continues to work. But a person who takes control of an edge node can then read and change all data. To prevent this, give each service a role of its own.

#### Give Each Service a Role of Its Own

**Docker Compose with the PostgreSQL of the Compose file:**

1. Add these lines to `deploy/.env`. Set two different new passwords of letters and digits, for example from `openssl rand -hex 24`:
   ```sh
   KYBERWARE_CONTROL_DB_USER=kyberware_control
   KYBERWARE_CONTROL_DB_PASSWORD=
   KYBERWARE_EDGE_DB_USER=kyberware_edge
   KYBERWARE_EDGE_DB_PASSWORD=
   ```
2. Make sure that no backup (`pg_dump`) runs until the end of step 4.
3. Run `docker compose run --rm migrate`. The services continue to run. The output must have the line `The edge node uses the role kyberware_edge.`
   - If the command ends with an error, correct `deploy/.env` and run it again.
   - If the output has `WARNING: The role`, do the steps of [Warnings of the Migration](#warnings-of-the-migration).
4. Run `docker compose up -d`. The short links do not answer until `kyberware-edge` is ready again, usually for some seconds.
5. **Verification:** Open `https://<your-domain>/readyz`. The edge node must show `database: Healthy`. Then list the roles that the services use:
   ```sh
   docker compose exec -T postgres psql -U kyberware -d kyberware -c "SELECT DISTINCT usename, application_name FROM pg_stat_activity WHERE application_name LIKE 'kyberware-%'"
   ```
   - The application `kyberware-edge` must have the role `kyberware_edge`.
   - The application `kyberware-control` must have the role `kyberware_control`.
   - The list can also have `kyberware-analytics`, a part of the control plane. It must have the role `kyberware_control`.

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
   - On a managed service, use these SQL statements and not its web console. A console can give more rights to a new user.
   - If more than one Kyberware installation uses this server, give each one roles with names of its own.
3. Set the three roles in your configuration:
   - **Helm:** set `externalPostgres.connectionString`, `externalPostgres.controlConnectionString`, and `externalPostgres.edgeConnectionString`.
   - **Helm with a Kubernetes Secret of your own:** add two keys to the Secret, for the connection strings of the control plane and of the edge nodes. Write the names of these keys into `secrets.keys.postgresControlConnectionString` and `secrets.keys.postgresEdgeConnectionString`.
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
     The service `postgres` of the Compose file continues to run, but Kyberware does not use it.

   > **WARNING — Too Many Rights:** If the edge nodes read from a replica and you omit the next step, they keep the password of the role `kyberware`. This role can change all data.
4. If the edge nodes read from a replica, use the role `kyberware_edge` for the replica too:
   - **Helm:** set `externalPostgres.readConnectionString`.
   - **Helm with a Kubernetes Secret of your own:** add a third key to the Secret, for example `postgres-edge-read-connection-string`. Write its name into `secrets.keys.postgresReadConnectionString`. Do not change a key that the running pods use, because the new role has no rights before step 5. An edge pod that starts too early answers HTTP `503` for each short link that is not in a cache.
   - **Docker Compose:** set `ConnectionStrings__PostgresRead` of `kyberware-edge` in `deploy/docker-compose.override.yml`.
5. Apply the configuration:
   - **Helm:** run `helm upgrade` (step 4 of [Upgrade a Helm Installation](#upgrade-a-helm-installation)). Within 10 minutes, run `kubectl logs job/kyberware-migrate | grep -E 'uses the role|WARNING: The role'`. The output must have the role of each service. If it has `WARNING`, do the steps of [Warnings of the Migration](#warnings-of-the-migration).
   - **Docker Compose:** do steps 2 to 4 of the procedure above.
6. **Verification:** Open `https://<your-domain>/readyz` and one of your short links. The edge node must show `database: Healthy`. Then run the `SELECT` statement above on your server. Each service must have its role. If the edge nodes read from a replica, run the statement on the replica too. The application `kyberware-edge-read` must have the role `kyberware_edge`.

**Bundled PostgreSQL of the Helm chart (only for an evaluation):**

1. In `my-values.yaml`, set `postgresql.auth.controlPassword` and `postgresql.auth.edgePassword`. Use two different new passwords of letters and digits.

   > **CAUTION — No Answer for Some Minutes:** With the bundled PostgreSQL, the migration job runs after the new pods start. Until it ends, the two services have no rights, and the API does not answer. Without Valkey, no short link answers either. With Valkey, only the short links that are not in its cache do not answer. Do the next step when you have few visitors.
2. Run `helm upgrade` (step 4 of [Upgrade a Helm Installation](#upgrade-a-helm-installation)). The PostgreSQL pod starts again and creates the two roles.
3. **Verification:** Open one of your short links. Then run `kubectl exec -it kyberware-postgresql-primary-0 -- psql -h 127.0.0.1 -U kyberware -d kyberware`, and the `SELECT` statement above. Each service must have its role.

#### Change a Password

> **CAUTION — Refused Connections:** PostgreSQL refuses each new connection with the old password. Do the steps of a procedure one immediately after the other.

**A service, with the PostgreSQL of the Compose file:**

1. In `deploy/.env`, set `KYBERWARE_CONTROL_DB_PASSWORD` or `KYBERWARE_EDGE_DB_PASSWORD` to the new password.
2. Do steps 2 to 5 of [Give Each Service a Role of Its Own](#give-each-service-a-role-of-its-own) for Docker Compose. In step 3, the migration sets the new password.

**The role `kyberware`, with the PostgreSQL of the Compose file:** PostgreSQL reads `POSTGRES_PASSWORD` only at its first start.

1. Run `docker compose exec -T postgres psql -U kyberware -d kyberware -c "ALTER ROLE kyberware PASSWORD '<new-password>'"`.
2. In `deploy/.env`, set `POSTGRES_PASSWORD` to the new password.
3. Run `docker compose up -d`.
4. **Verification:** Run `docker compose ps -a`. The service `migrate` must show `Exited (0)`.

**A role on an external server:**

1. Set the new password in the configuration (steps 3 and 4 for an external server).
2. On the server, run `ALTER ROLE kyberware_edge PASSWORD 'REPLACE_ME';`. For a different role, use its name.
3. Apply the configuration (step 5 for an external server). With a Kubernetes Secret of your own, run `kubectl rollout restart deployment kyberware-edge kyberware-control` instead, because `helm upgrade` does not start new pods.
4. **Verification:** Do step 6 for an external server.

**A service, with the bundled PostgreSQL of the Helm chart:** the PostgreSQL pod creates the roles only one time, and does not change them later.

1. Run `kubectl get secret kyberware-postgresql --output=jsonpath='{.data.postgres-password}' | base64 --decode`. The output is the password of the superuser `postgres`.
2. In `my-values.yaml`, set the new password.

   > **CAUTION — Wrong Order:** If you run `helm upgrade` before you change the password in PostgreSQL, the new pods cannot sign in. The short links then do not answer.
3. Run `kubectl exec -it kyberware-postgresql-primary-0 -- psql -h 127.0.0.1 -U postgres`, and then `ALTER ROLE kyberware_edge PASSWORD 'REPLACE_ME';`. For the control plane, use the role `kyberware_control`.
4. Run `helm upgrade`.
5. **Verification:** Open one of your short links, and run `kyberware links list`. Both must work.

#### Go Back to One Role for All Services

**With the PostgreSQL of the Compose file:**

1. Remove the four variables from `deploy/.env`.
2. Run `docker compose up -d`. The two roles stay in PostgreSQL, but no service uses them.
3. **Verification:** Do step 5 for Docker Compose. Each service must have the role `kyberware`.

**With an external server:**

1. Give the two services the connection string of the role `kyberware` again:
   - **Helm:** remove `externalPostgres.controlConnectionString` and `externalPostgres.edgeConnectionString`.
   - **Helm with a Kubernetes Secret of your own:** remove the two key names from `secrets.keys`.
   - **Docker Compose:** set the role `kyberware` and its password for both services in `deploy/docker-compose.override.yml`. Then remove the four variables from `deploy/.env`.
2. If the edge nodes read from a replica, set the role `kyberware` for the replica too. The migration gives no new rights to the role `kyberware_edge` from now on.
3. Run `helm upgrade` or `docker compose up -d`.
4. **Verification:** Do step 6 for an external server. Each service must have the role `kyberware`.

#### Warnings of the Migration

A line with `WARNING: The role` names a right that a service does not need. The migration cannot take this right away, because the service has it through everybody (`PUBLIC`) or through a different role. Do these steps as an administrator of the PostgreSQL server:

1. If the line has an SQL statement, run it in the database of Kyberware.
2. If the line has no statement, find the source of the right:
   - Take the rights of `PUBLIC` away, for example with `REVOKE ALL ON ALL TABLES IN SCHEMA public FROM PUBLIC;`.
   - If the service is a member of a different role, end this membership, for example with `REVOKE pg_read_all_data FROM kyberware_edge;`.
3. **Verification:** Start the migration again with `docker compose run --rm migrate` or `helm upgrade`. Its output must not have `WARNING: The role`.

#### PgBouncer

- **Edge nodes:** PgBouncer can use `pool_mode = transaction`.
- **Control plane:** connect it directly to PostgreSQL, or use `pool_mode = session`. Its workers have locks that belong to a session. With `transaction`, two replicas can do the same work at the same time.
- **Database migration:** connect it directly to PostgreSQL.

### Supply and Refresh the GeoIP Database

Country rules and country statistics need a GeoIP database in the MaxMind format, a City or a Country edition. Rules and statistics for regions need a City edition. Kyberware does not include such a database. You can supply the file yourself, or the control plane can download it and refresh it every 7 days.

Each edge node looks at the file every 5 minutes, and loads a new file without a restart. If the new file is not correct, the edge node keeps its data. The edge node holds the file in memory. For a large City edition, increase its memory limit by two times the size of the file.

> **NOTICE — Licence of the Data:** You use the data under the licence of its provider, for example the [GeoLite licence](https://www.maxmind.com/en/geolite2/eula). It asks you to name the source, for example with the text "This product includes GeoLite Data created by MaxMind, available from https://www.maxmind.com". It also asks you to delete an old database within 30 days after a newer one is available.

#### Supply the File Yourself

**Docker Compose:**

1. Put the file into the directory `deploy/geoip`. To use a different directory, set `KYBERWARE_GEOIP_DIR` in `deploy/.env`.
2. In `deploy/.env`, set `KYBERWARE_GEOIP_PATH` to `/geoip/<file name>`.
3. Run `docker compose up -d`.
4. **Verification:** Run `docker compose logs kyberware-edge`. The log of each edge node must have the line `Geographic database /geoip/<file name> loaded`.

**Helm:**

1. Put the file on a volume that all `edge` pods can mount. If the pods run on more than one node, its claim needs the access mode `ReadOnlyMany` or `ReadWriteMany`.
2. Set `edge.config.geoIp.existingClaim` to the name of the claim, and `edge.config.geoIp.path` to the path of the file, for example `/geoip/GeoLite2-Country.mmdb`.
3. Run `helm upgrade` ([Upgrade a Helm Installation](#upgrade-a-helm-installation)).
4. **Verification:** Run `kubectl logs -l app.kubernetes.io/component=edge --tail=-1 | grep 'Geographic database'`. Each `edge` pod must have a line with `loaded`.

If you have no such volume, mount the file with `edge.extraVolumes` and `edge.extraVolumeMounts` in place of `existingClaim`, for example from a directory that each node has (`hostPath`).

#### Let the Control Plane Download the File

**Prerequisites:**

- A MaxMind account with a licence key. The [GeoLite account](https://www.maxmind.com/en/geolite2/signup) is free.
- The control plane can open `443/TCP` connections to `download.maxmind.com` and to `*.r2.cloudflarestorage.com`, where MaxMind redirects each download. It does not use an HTTP proxy.
- For Helm: a storage class with the access mode `ReadWriteMany`, for example on NFS. The user ID `1654` must be able to write to its volumes.

**Docker Compose:**

> **CAUTION — Stop of the Control Plane:** If one of these settings is missing or not valid, for example a relative path, `kyberware-control` does not start. The API, the CLI client, and the SDK routes then do not work until you correct the setting. The short links continue to work.

1. In `deploy/.env`, set these variables:
   ```sh
   KYBERWARE_GEOIP_PATH=/var/lib/kyberware/geoip/geoip.mmdb
   KYBERWARE_GEOIP_UPDATE_ENABLED=true
   KYBERWARE_GEOIP_ACCOUNT_ID=<account ID>
   KYBERWARE_GEOIP_LICENSE_KEY=<licence key>
   ```
2. Run `docker compose up -d`.
3. **Verification:** After 1 minute, run `docker compose ps kyberware-control`. The status must be `healthy`. After 6 minutes, run `docker compose logs kyberware-edge`. The log of each edge node must have the line `Geographic database /var/lib/kyberware/geoip/geoip.mmdb loaded`.

**Helm:**

> **CAUTION — Volume Without `ReadWriteMany`:** If no storage class has this access mode, the volume claim stays `Pending`, and the new pods do not start. `helm upgrade` then ends with an error, and the old pods continue. Supply the file yourself in this case. To go back, set `geoIpUpdate.enabled` to `false`, and run `helm upgrade` again.

1. Add these values to your values file:
   ```yaml
   geoIpUpdate:
     enabled: true
     accountId: "<account ID>"
     persistence:
       storageClassName: "<storage class with ReadWriteMany>"
   ```
2. Set `secrets.geoIpLicenseKey` to the licence key. With a Kubernetes Secret of your own, put this value into that Secret, under the key `geoip-license-key`.
3. Run `helm upgrade` ([Upgrade a Helm Installation](#upgrade-a-helm-installation)).
4. **Verification:** Run `kubectl get pvc`. The claim that ends with `-geoip` must show `Bound`. After 6 minutes, the log of each `edge` pod must have the line `Geographic database /geoip/geoip.mmdb loaded`.

#### Change the Source, or Switch the Refresh Off

| You want | Docker Compose | Helm |
|---|---|---|
| The City edition | Write `GeoLite2-City` in `KYBERWARE_GEOIP_DOWNLOAD_URL` and `KYBERWARE_GEOIP_CHECKSUM_URL`. | Do the same in `geoIpUpdate.downloadUrl` and `geoIpUpdate.checksumUrl`. |
| A mirror in your own network | Set the two URLs and `KYBERWARE_GEOIP_ALLOW_PRIVATE_SOURCE=true`. If the mirror has no file with the SHA-256, set an empty checksum URL. | Set the two URLs and `geoIpUpdate.allowPrivateSource`. |
| No refresh | Set `KYBERWARE_GEOIP_UPDATE_ENABLED=false`. | Set `geoIpUpdate.enabled` to `false`. Helm then deletes the volume claim of the chart. |

Then run `docker compose up -d` or `helm upgrade`. The control plane downloads a new edition when it starts again.

With Docker Compose, the edge nodes continue to use the last file after you switch the refresh off. The licence of the data still applies: supply new files yourself, or delete the file:

1. In `deploy/.env`, set an empty `KYBERWARE_GEOIP_PATH`, and run `docker compose up -d`.
2. Run `docker compose exec kyberware-control rm /var/lib/kyberware/geoip/geoip.mmdb`.

### Metrics

Both services have metrics, but they do not publish them by default. Select one output.

**OpenTelemetry collector:**

- **Docker Compose:** set `KYBERWARE_OTLP_ENDPOINT` in `deploy/.env`, and run `docker compose up -d`.
- **Helm:** set `config.telemetry.otlpEndpoint`, add the collector to `networkPolicy.edge.extraEgress`, and run `helm upgrade`.

**Prometheus with Docker Compose:**

> **CAUTION — Open Metrics:** Without a token, everybody in the Docker network can read `/metrics`. To prevent this, also set `Kyberware__Telemetry__PrometheusScrapeToken`.

1. In `deploy/docker-compose.override.yml`, set `Kyberware__Telemetry__ExposePrometheusMetrics` to `"true"` in the `environment` of both services.
2. Run `docker compose up -d`.
3. Add your Prometheus server to the Docker network `kyberware_kyberware`, because Caddy does not forward `/metrics`. Its targets are `kyberware-edge:8080` and `kyberware-control:8081`.
4. **Verification:** Prometheus must show both targets as `UP`.

**Prometheus with Helm:**

1. Install the Prometheus Operator.
2. Set `serviceMonitor.enabled` to `true`, and `secrets.metricsScrapeToken` to a random value. With a Kubernetes Secret of your own, put this value into that Secret, under the key `metrics-scrape-token`.
3. If your Prometheus selects ServiceMonitors by a label, set `serviceMonitor.labels`. For kube-prometheus-stack, this is `release: <name of its Helm release>` by default.
4. If Prometheus is not in the namespace `monitoring`, set `networkPolicy.monitoring.namespaceSelector`.
5. Run `helm upgrade` ([Upgrade a Helm Installation](#upgrade-a-helm-installation)).
6. **Verification:** Prometheus must show each `edge` and `control` pod as a target with the state `UP`.

**Metrics for your alerts:**

| Metric | Meaning |
|---|---|
| `kyberware_click_events_dropped_total` | The click events that an edge node lost. The label `reason` is `channel_full`, `write_failed`, or `stopping`. The metric does not count the events in memory when a process stops abnormally. |
| `kyberware_geoip_available` | `0` when the edge node has no GeoIP database. |
| `kyberware_geoip_build_timestamp_seconds` | The time at which the provider built the database. An alert rule for an old database is `time() - kyberware_geoip_build_timestamp_seconds > 30 * 86400`. |
| `kyberware_worker_runs_total` with `outcome="failed"` | The runs of a background job that failed. The refresh of the GeoIP database has the label `job="kyberware.worker.geoip-update"`. Prometheus changes the name of this label to `exported_job`, because it uses `job` for its own target. |
| `kyberware_attribution_rejected_total` with `outcome="network_rate_limited"` | The batches of events that made no attribution, because their network named too many slugs that do not exist ([Rate Limits](#rate-limits)). |

### Rate Limits

A client that exceeds a limit gets HTTP `429`. A **network** is a `/24` range of IPv4 or a `/48` range of IPv6.

| What Kyberware counts | Default | Setting |
|---|---|---|
| **Edge nodes** | | |
| Visits of short links, for each network | 600 per minute | `Kyberware:RateLimits:Edge:Resolve:PermitsPerWindow` |
| Visits of slugs that do not exist, for each network | 40 at once, and then 20 per minute. A network that exceeds this gets HTTP `429` one time, and then `404` for 15 minutes. | `Kyberware:RateLimits:Edge:NotFound` |
| QR codes, for each address | 30 per minute | `Kyberware:RateLimits:Edge:Qr` |
| **Management API** | | |
| New short links, for each API key | 60 per minute. In the first 7 days of a tenant: 10 per minute | `Kyberware:RateLimits:LinkCreatePerMinute`, `Kyberware:RateLimits:NewTenantLinkCreatePerMinute` |
| Requests that read, for each API key | 600 per minute | `Kyberware:RateLimits:ReadPerMinute` |
| Other changes, for each API key | 120 per minute | `Kyberware:RateLimits:WritePerMinute` |
| Bulk imports at the same time, for each tenant | 2 | `Kyberware:RateLimits:BulkConcurrentBatches` |
| Abuse reports, for each address | 5 per hour | `Kyberware:Abuse:ReportsPerHourPerIp` |
| **SDK routes, for each tenant** | | |
| `/v1/resolve`, for each `install_id` | 5 per hour | `Kyberware:RateLimits` |
| `/v1/events`, for each `install_id` | 120 events at once, and then 60 events per minute | `Kyberware:RateLimits` |
| `/v1/resolve-link`, for each `install_id` | 60 at once, and then 30 per minute | `Kyberware:RateLimits` |
| `/v1/resolve-link` without an `install_id`, for each network | 30 per minute | `Kyberware:RateLimits` |
| `/v1/login-hints`, for each network | 60 per minute | `Kyberware:RateLimits` |
| `/v1/resolve`, for each network | 600 per minute | `KYBERWARE_RESOLVE_PER_NETWORK_PER_MINUTE` |
| `/v1/resolve-link`, for each network | 600 per minute | `KYBERWARE_LINK_RESOLVE_PER_NETWORK_PER_MINUTE` |
| `/v1/events`, for each network | 6,000 events per minute | `KYBERWARE_EVENTS_PER_NETWORK_PER_MINUTE` |

- **The last three limits:** They do not apply to private addresses. With Helm, they are in `control.config.rateLimits`. The value `0` switches a limit off.
- **Slugs that do not exist, on the SDK routes:** In one minute, a network can name 20 different ones, in calls of `/v1/resolve-link` and in `link_open` events together. This number is one slug for each 30 calls of the limit of `/v1/resolve-link`.
  - After that, each call of `/v1/resolve-link` gets HTTP `429` until the minute is over.
  - `/v1/events` continues to store each `link_open`, but makes no `direct_open` attribution from it. The statistics count a direct open only by its attribution, so they do not have these opens.
  - Without the limit of `/v1/resolve-link`, each person who has an SDK key can test any number of slugs.
- **Proxy:** The services must see the real addresses of the clients. Configure the forwarded headers of each proxy in front of them. Without these headers, all clients share the network of the proxy.
- **A server of your own that relays the calls of the SDKs:** All its users share one network. Raise the last three limits together.
- **Replicas:** With Valkey, all replicas count together. Without Valkey, each replica counts for itself. The limits of bulk imports and of statistics streams always apply to each replica.

### Webhook Signing Keys

The control plane signs each webhook delivery with an Ed25519 key (`v2` in the `Kyberware-Signature` header). A receiver checks this signature with the public key from `https://<your-domain>/.well-known/jwks.json`.

The control plane replaces the key every 90 days. The new key is in the document one day before it signs. The old key stays in the document for 7 days after its last signature. To change these periods, set `KYBERWARE_KEY_ROTATION_DAYS` and `KYBERWARE_KEY_OVERLAP_DAYS` in `deploy/.env`, or `control.config.keyRotationDays` and `control.config.keyOverlapDays` in the Helm values.

**Rules for a receiver:**

- **Key:** Select the key by the `kid` of the header. If your copy of the document does not have this `kid`, read the document again. Do not store one public key permanently.
- **Other versions and keys:** A later release can add a version to the header, and keys with a different `kty`, `alg`, or `crv` to the document. Ignore each version and each key that you do not know. Check the signature with the ones that you know.
- **Repeated events:** The `id` in the payload identifies the event. It is the same for each attempt and for each webhook that gets this event. Ignore an event if your endpoint already has its `id`.

**To stop the rotation,** set `Kyberware__Workers__KeyRotation__Enabled` to `"false"` for `kyberware-control` ([Change a Setting](#change-a-setting)). A new key that is already in the document still replaces the old one. Thus set the variable before that.

#### Use Your Own Key

Your key signs in place of the keys of Kyberware, and the rotation stops. The old key stays in the document for 7 days. If the rotation never ran, the old key leaves the document when your key starts to sign.

1. Make a private key with `openssl rand -base64 32`.
2. Set the variables of the key:
   - **Docker Compose:** in `deploy/.env`, set `KYBERWARE_WEBHOOK_PRIVATE_KEY` to the private key. Then add these lines to `deploy/docker-compose.override.yml`:
     ```yaml
     services:
       kyberware-control:
         environment:
           Kyberware__Crypto__Keys__0__Kid: own-2027-01
           Kyberware__Crypto__Keys__0__Algorithm: Ed25519
           Kyberware__Crypto__Keys__0__PrivateKey: ${KYBERWARE_WEBHOOK_PRIVATE_KEY:?}
           Kyberware__Crypto__Keys__0__Purpose: webhook
     ```
   - **Helm:** set the same variables in `control.extraEnv`. Read the private key from a Secret (`valueFrom`), and back up this Secret.
3. Run `docker compose up -d` or `helm upgrade`.
4. **Verification:** Open `https://<your-domain>/.well-known/jwks.json`. The document must have the `Kid` of your key.

The `Kid` is a name of 1 to 64 letters, digits, `-`, or `_`. Give each key a new name. These variables are optional:

| Variable | Value |
|---|---|
| `Kyberware__Crypto__Keys__0__NotBefore` | The start of the key, for example `"2027-01-15T12:00:00Z"`. In `docker-compose.override.yml`, write the quotation marks. Without them, Docker Compose changes the time, and the control plane does not start. With more than one control plane pod, use a time after the rollout. Each pod then publishes the key before a pod signs with it. |
| `Kyberware__Crypto__Keys__0__NotAfter` | The end of the key, in the same format. The key signs until this time, and it stays in the document for 7 days more. |
| `Kyberware__Crypto__Keys__0__IsCurrent` | `true` for the key that signs, when you have more than one key. Only one key can have this value. |

#### Replace Your Own Key

1. Add the new key with a free index (`Keys__1`), a new `Kid`, and a variable of its own in `deploy/.env`. With more than one control plane pod, also set its `NotBefore`.
2. Set `IsCurrent` of the new key to `true`, and remove `IsCurrent` from the old key.
3. Run `docker compose up -d` or `helm upgrade`.
4. Seven days after the new key starts to sign, remove the old key.
5. **Verification:** Open `https://<your-domain>/.well-known/jwks.json`. The document must have the `Kid` of the new key, but not the `Kid` of the old key.

#### Go Back to the Rotation

> **CAUTION — Key Without an End:** If you remove your key without an end (`NotAfter`), the first key of Kyberware signs again until the next replacement. This key comes from `KYBERWARE_MASTER_SECRET`, and it signs again also when it leaked before. With more than one control plane pod, receivers can refuse deliveries during the rollout. To prevent this, obey the steps.

1. Make sure that the rotation is on.
2. Set `NotAfter` of your key to a time at least two days later, and run `docker compose up -d` or `helm upgrade`. Before the end of your key, the control plane publishes a new key, which signs after it.
3. Seven days after the end of your key, remove its variables.
4. **Verification:** Open `https://<your-domain>/.well-known/jwks.json`. The document must have a `kid` that starts with `whk-`, but not the `Kid` of your key.

#### Replace a Key That Leaked

1. Set your own key without `NotBefore` ([Use Your Own Key](#use-your-own-key), steps 1 and 2). If your own key leaked, write the new key in its place. Do not keep the leaked key for 7 days.
2. Run `docker compose up -d`, or `helm upgrade` with `--wait`. All control plane pods must have the new key before the next step.
3. End the stored keys: `docker compose exec -T postgres psql -U kyberware -d kyberware -c "UPDATE signing_keys SET is_current = false, not_after = now() WHERE purpose = 'webhook'"`.
4. **Verification:** After 15 minutes, open `https://<your-domain>/.well-known/jwks.json`. The document must not have the `kid` of the leaked key. If it has this `kid`, do step 3 again.

With more than one control plane pod, receivers can refuse deliveries during this rollout. To send them again, an owner of each tenant runs `kyberware webhooks deliveries replay-dead`, because the command acts only on one tenant.

---

## Backup and Restore

Make a backup regularly, and before each upgrade.

### Data That Kyberware Keeps

| Data | Place with Docker Compose | Backup |
|---|---|---|
| Tenants, short links, keys, events, and webhook deliveries | PostgreSQL, in the volume `postgres_data` | Necessary |
| The secrets and passwords | `deploy/.env` | Necessary |
| Your own settings for a service | `deploy/docker-compose.override.yml`, if you made it. Docker Compose reads it together with `docker-compose.yml`. | Necessary |
| Your own changes of the proxy | `deploy/Caddyfile`, if you changed it | Necessary |
| TLS certificates and the local certificate authority | The volumes `caddy_data` and `caddy_config` | Optional, because Caddy can get new certificates |
| The GeoIP database | The volume `geoip_data`, or your directory `deploy/geoip` | Not necessary |
| Cache entries, rate limit counters, and used tokens | Valkey, only in memory | Not necessary |

With Helm, back up your PostgreSQL server with your own tools. Also keep `my-values.yaml` and the two secrets of the installation in safe storage.

The data in PostgreSQL depends on the two secrets, and a backup of the database does not have them:

| Secret | Kyberware uses it for |
|---|---|
| `KYBERWARE_MASTER_SECRET` (`master_secret` with Helm) | The order of new slugs, the token key, the first webhook signing key, and the encryption of the webhook secrets and of the later webhook signing keys |
| `KYBERWARE_EDGE_SECRET` (`edge_secret` with Helm) | The click identifiers, the hashes of IP addresses, and the claim codes |

If you lose or change a secret, the new values do not agree with the stored values from before.

### Back Up the Database and the Secrets

**Prerequisites:** the stack runs, and you have a shell on the server in the `deploy` directory.

1. Run `docker compose exec -T postgres pg_dump -U kyberware -Fc kyberware > kyberware.dump`.

   > **WARNING — Exposed Secrets:** A person who has a copy of `deploy/.env` or `docker-compose.override.yml` can forge tokens and webhook signatures. The dump has the data of all tenants. Keep each copy in encrypted storage with restricted access.
2. Copy `kyberware.dump` and `.env` to safe storage outside of the server. If you have a `docker-compose.override.yml` or a changed `Caddyfile`, copy it too.
3. **Verification:** Run `docker compose exec -T postgres pg_restore --list < kyberware.dump`. The list must have `TABLE DATA public links`.

Then delete `kyberware.dump` on the server.

### Restore the Database

**Prerequisites:**

- A new server that meets the [Prerequisites](#prerequisites) of Option A. The DNS record of your domain must point to this server.
- The `deploy` directory of the same release. Run all commands in this directory.
- `kyberware.dump` and `.env` from the same backup. If the backup has a `docker-compose.override.yml` or a `Caddyfile`, you need it too.

1. Copy `.env` from the backup to `deploy/.env`. Copy `docker-compose.override.yml`, `Caddyfile`, and `kyberware.dump` to `deploy` too.
2. Start only PostgreSQL: `docker compose up -d --wait postgres`.

   > **WARNING — Data Loss:** With `--clean`, `pg_restore` deletes the objects that the database already has. Restore only into a new installation.
3. Restore the dump: `docker compose exec -T postgres pg_restore -U kyberware -d kyberware --clean --if-exists --no-owner --no-privileges < kyberware.dump`.
   - If the command ends with a connection error, wait some seconds and run it again. On a slow server, step 2 can end before the first start of PostgreSQL is complete.
   - If you made PostgreSQL roles of your own, for example for [ClickHouse](docs/clickhouse-sync.md), create them again, and give them their rights.
4. Set the storage parameter of the `links` table again, because a dump can omit it: `docker compose exec -T postgres psql -U kyberware -d kyberware -c "ALTER TABLE links SET (autovacuum_vacuum_scale_factor = 0.02);"`.
5. Start the stack: `docker compose up -d`. The service `migrate` gives the two services their rights again.
6. **Verification:** Do these two checks:
   - Open `https://<your-domain>/healthz`. The response must be HTTP `200`.
   - Run `kyberware links list`. The list must show the short links from the backup.

**Helm:** Restore the database on your server with your own tools, and give all tables to the role `kyberware`. Run the SQL statement of step 4 on this server. Then run `helm upgrade` with the release and the two secrets of the backup. The migration job gives the two services their rights again.

---

## Upgrade and Way Back

### Upgrade

This procedure is for Docker Compose.

> **CAUTION — Changed Settings:** A release can have new names or new default values for settings. Before you start, read the section of the new release in [CHANGELOG.md](CHANGELOG.md). It starts with the steps that are necessary for this release. If you skip a release, also do the steps in the sections of the releases between.

1. If you changed `deploy/docker-compose.yml`, move your changes to `deploy/docker-compose.override.yml`. Step 3 replaces the first file, and you lose each change that you do not move.
   - Put each change below the name of its service. A shared part of the file, for example `x-postgres-connection`, has no effect in `docker-compose.override.yml`.
   - If you use an external PostgreSQL server, set `ConnectionStrings__Postgres` in the `environment` of `kyberware-edge`, `kyberware-control`, and `migrate`.
   - If you have more Compose files of your own, for example `docker-compose.clickhouse.yml`, move their content too. A command without `-f` reads only `docker-compose.yml` and `docker-compose.override.yml`.
2. Back up the database and the secrets ([Back Up the Database and the Secrets](#back-up-the-database-and-the-secrets)). The backup must have your `docker-compose.override.yml`. Without it, a restored installation uses the default values, and for example deletes the click events that are older than 30 days.
3. Replace `deploy/docker-compose.yml` with the file from the Git tag of the new release (`v<release>`). An old file does not give new variables of `.env` to the services.
4. In `deploy/.env`, set `KYBERWARE_VERSION` to the new release. If you have a `docker-compose.override.yml`, run `docker compose config` and make sure that the output has your changes. The output also has your secrets, so do not share it.
5. Run `docker compose pull`.
6. Make sure that no backup (`pg_dump`) runs. The migration waits until it ends, and the short links do not answer during this time.
7. Run `docker compose up -d`. The service `migrate` changes the database first, and then the two services start. The short links do not answer until `kyberware-edge` is ready again, usually for some seconds.
8. **Verification:** Do these checks:
   - Run `docker compose ps -a`. The image of `migrate`, `kyberware-control`, and `kyberware-edge` must have the new release. The service `migrate` must show `Exited (0)`, and the other two must show `healthy`.
   - Open `https://<your-domain>/healthz`. The response must be HTTP `200`.
   - Install the CLI client of the new release ([docs/cli.md](docs/cli.md#upgrade)). A CLI client of a different release can stop with the message `This CLI client is too old for this server.`
   - Run `kyberware links list`. The list must show your short links.

### Upgrade a Helm Installation

> **CAUTION — Changed Settings:** A release can have new names or new default values for settings and chart values. Before you start, read the section of the new release in [CHANGELOG.md](CHANGELOG.md). It starts with the steps that are necessary for this release. If you skip a release, also do the steps in the sections of the releases between.

1. Back up your external PostgreSQL server with your own tools.

   > **CAUTION — Old Images:** An image tag in a values file has priority over the version of the chart. With an old tag, `helm upgrade` ends without an error, but the pods stay on the old release.
2. In every values file that has them, set `image.edge.tag` and `image.control.tag` to the new release, or to an empty string (`""`). An empty tag selects the release of the chart. The file `values-production.yaml` has both tags.

   > **WARNING — Key Loss:** With a different `master_secret` or `edge_secret`, Kyberware cannot work with its stored data ([Data That Kyberware Keeps](#data-that-kyberware-keeps)). Use the two values from the installation.
3. Set the shell variables `master_secret` and `edge_secret` to the two values from your safe storage. If your values file sets `secrets.existingSecret`, omit this step and the two `--set` options of the next step.
4. Run `helm upgrade` in the namespace of the installation. Set `--version` to the new release:
   ```sh
   helm upgrade kyberware oci://ghcr.io/magors-organisation/charts/kyberware --version 1.0.0-a3 \
     -f my-values.yaml \
     --set secrets.masterSecret="$master_secret" \
     --set secrets.edgeSecret="$edge_secret" \
     --wait --timeout 20m
   ```
   - Repeat every values file and every `--set` option of the installation, except `secrets.bootstrapOwnerKey`. Helm does not keep a value that you do not repeat.
   - Do not use `--reuse-values`. This option also keeps the default values of the old chart, so a new value has no default. The command can then end with an error of the values schema.
   - The migration job changes the database before the new pods start. With `--wait`, the command ends when the new pods are ready. If an operation takes longer than `--timeout`, the command ends with an error.
   - The chart can warn that `secrets.bootstrapOwnerKey` is empty. Ignore this warning, because the control plane uses this key only for a database without a tenant.
5. **Verification:** Do these checks:
   - Run `kubectl get pods --output=custom-columns="NAME:.metadata.name,IMAGE:.spec.containers[*].image"` in the same namespace. The image tag of each `edge` and `control` pod must be the new release. A pod that still stops can show the old release for up to one minute.
   - Open `https://<your-domain>/healthz`. The response must be HTTP `200`.
   - Install the CLI client of the new release ([docs/cli.md](docs/cli.md#upgrade)). A CLI client of a different release can stop with the message `This CLI client is too old for this server.`
   - Run `kyberware links list`. The list must show your short links.

### Go Back to the Previous Release

> **CAUTION — New Database:** An old release works with a new database only if the section of the new release in [CHANGELOG.md](CHANGELOG.md) says so. `1.0.0-a2` works with the database of `1.0.0-a3`, and `1.0.0-a3` works with the database of `1.0.0-b1`. If an old release does not work with the new database, use the backup from before the upgrade ([Restore the Database](#restore-the-database)). You then lose the data that is newer than this backup.

Before you start, read what this section says about the way back. It names the steps that you must do first, for example for settings with a new name, and what the old release does differently.

**Docker Compose:**

1. Wait until no backup (`pg_dump`) runs. The migration waits for it, and the short links do not answer during this time. The service `migrate` of `1.0.0-a1` and `1.0.0-a2` waits only 30 seconds, and then ends with an error. In this case, run `docker compose up -d` again after the backup.
2. Replace `deploy/docker-compose.yml` with the file from the Git tag of the previous release (`v<release>`). Keep your `docker-compose.override.yml`.
3. In `deploy/.env`, set `KYBERWARE_VERSION` to the previous release.
4. Run `docker compose pull`, and then `docker compose up -d`.
5. **Verification:** Do the last step of [Upgrade](#upgrade) with the previous release. Use the CLI client of the previous release.

**Helm:**

1. Run `helm history kyberware` in the namespace of the installation. Find the last revision that has the previous release in the column `APP VERSION` and the status `superseded`.
2. Run `helm rollback kyberware <revision> --wait --timeout 20m`. The migration job does not run.
3. **Verification:** Do the last step of [Upgrade a Helm Installation](#upgrade-a-helm-installation) with the previous release. Use the CLI client of the previous release.

---

## Troubleshooting

**Find the reason first:**

1. Look for a service that does not run: `docker compose ps -a`, or `kubectl get pods`.
2. Read the log of this service ([Check the State](#check-the-state)).
3. Look for its message in the table [Messages in a Log](#messages-in-a-log).

### Symptoms

| Symptom | Cause | Remedy |
|---|---|---|
| The bootstrap owner key does not sign in after a new installation. | The database is not ready, or the control plane does not accept the key. | Do the steps of [The Bootstrap Owner Key Does Not Sign In](#the-bootstrap-owner-key-does-not-sign-in). |
| `docker compose up -d` ends with an error, `migrate` shows `Exited (1)`, and the short links do not answer. | The migration cannot do its work. Often a backup or an open transaction locks a table. | Run `docker compose logs migrate` to see the reason. End the backup or the transaction, and then run `docker compose up -d` again. |
| The API answers with HTTP `503`, and so does each short link that is not in a cache. | PostgreSQL does not answer. | Run `docker compose logs postgres` to see the reason. Then run `docker compose up -d postgres`. |
| `/readyz` shows `database: Degraded`, and short links return HTTP `503`. | PostgreSQL does not answer, or the role of the edge nodes has no rights. | Read the log of the edge nodes. For `permission denied`, see [Messages in a Log](#messages-in-a-log). |
| `/readyz` shows `resolve: Degraded`, and country rules do not match. | The edge node has no GeoIP database at `KYBERWARE_GEOIP_PATH`. | Look for `Geographic database` in the log of the edge nodes. If the control plane downloads the file, look for `geoip-update` in its log. |
| The consent form of the interstitial (`POST /_dl/consent`) fails. | Valkey does not answer, so the edge node cannot check the token. | Run `docker compose logs valkey` to see the reason. Then run `docker compose up -d valkey`. |
| Universal Links or App Links do not open the app. | Apple and Google do not trust the certificate, for example with `KYBERWARE_TLS=internal`. | Set `KYBERWARE_TLS` to your e-mail address, and use a public domain. Then run `kyberware domains verify <domain>`. |
| SDK requests return HTTP `429`. | All clients share one network: the one of a proxy without forwarded headers, or the one of your own server that relays the calls. | Read the last points of [Rate Limits](#rate-limits). |
| `kyberware domains verify localhost` fails. | `localhost` is an internal name. | No action is necessary on your own computer. Verify a public domain. |
| `kyberware links qr <link>` fails with the Quick Start. | The local stack serves the edge node over HTTP on port `8080`. | Add `--edge-url http://localhost:8080`. |

### Messages in a Log

| Message | Service | Remedy |
|---|---|---|
| `has a new name since 1.0.0-b1` | Edge node, control plane | A setting has its old name, and its value is not the default. Give the new name in the message the same value, and remove the old name. |
| `Kyberware:Crypto:Keys` | Edge node, control plane | A variable of your own signing key is not correct. The message names the key and the setting. Write a time in quotation marks, and `IsCurrent` as `true` or `false`. Each variable needs the index of the key, for example `Kyberware__Crypto__Keys__0__Kid`. Remove `PublicKey`, because the service calculates it. |
| `ConnectionStrings__PostgresControl`, `ConnectionStrings__PostgresEdge` | `migrate` | A role has no name or no password, its password is wrong, or an external server does not have it. In `deploy/.env`, set the name and the password of both roles. For an external server, see [Database Roles](#database-roles). |
| `password authentication failed for user "kyberware"` | `migrate` | `POSTGRES_PASSWORD` is not the password in PostgreSQL. See [Change a Password](#change-a-password). |
| `WARNING: The role` | `migrate` | A service has a right that it does not need. See [Warnings of the Migration](#warnings-of-the-migration). |
| `permission denied for table links` | Edge node | The role of the edge node has no rights. Run `docker compose run --rm migrate` or `helm upgrade`, because the migration gives the role its rights. |
| `Kyberware:Workers:GeoIpUpdate` | Control plane | A setting of the GeoIP refresh is missing or not valid. The text after it names the setting: `DatabasePath` is `KYBERWARE_GEOIP_PATH`. Correct the setting, and then run `docker compose up -d` or `helm upgrade`. |
| `answered 401` | Control plane | The account ID or the licence key of the GeoIP source is wrong. |
| `cannot write to` | Control plane | The path of the GeoIP database is not in the volume `geoip_data`. |
| `permitted target` | Control plane | The GeoIP source has an internal address. For a mirror of your own, set `KYBERWARE_GEOIP_ALLOW_PRIVATE_SOURCE=true`. |

### The Bootstrap Owner Key Does Not Sign In

1. In the log of the control plane, look for `ControlBootstrapService`. The next line gives the reason.
2. If the bootstrap waits for the database, wait too. The control plane tries again by itself, and you do not have to restart it.
3. If the key is missing or not correct, change `KYBERWARE_BOOTSTRAP_INITIAL_API_KEY` in `deploy/.env`, or `secrets.bootstrapOwnerKey` with Helm.
4. Run `docker compose up -d` or `helm upgrade`. If the key is in a Kubernetes Secret of your own, run `kubectl rollout restart deploy/kyberware-control` instead, because `helm upgrade` does not start a new pod.
5. **Verification:** Run `kyberware login --server <server>`. The command must sign you in with the bootstrap owner key.

---

## Privacy and Data Lifecycle

**Audience:** system administrators, and persons who are responsible for data protection.

### Consent Modes

Each tenant has a consent mode. It decides what Kyberware stores about visitors and app installations, and whether it matches an install to a click.

| | `off` | `aggregate_only` (default) | `full` |
|---|---|---|---|
| **A click event has** | The time, the short link, the channel, and the decision of the routing. It has no data about the visitor. | Also a click identifier, a hash of the IP address, the browser, the operating system, the device class, the country, the region, the language, and the host of the referrer. | The same as `aggregate_only`. With the attribution consent of the visitor, it can also have the network of the visitor. |
| **Data of the SDKs** | Kyberware stores none. | The app installations, and the events that an app sends. | The same as `aggregate_only`. |
| **Match of an install to an earlier click** | Never. | Never. | Only with the attribution consent of the visitor, from the interstitial or from the query parameter `dl_consent`. |
| **A short link opens an installed app** | Kyberware stores nothing about it. The app still opens the correct screen. | The app reports it, and Kyberware stores which installation opened which short link (`direct_open`). | The same as `aggregate_only`. |

[docs/arch.md](docs/arch.md#3-main-data-flows) has the full list of the data. The rate limits use the network or the IP address of a request, its `install_id`, and a slug that does not exist. They keep these values only in memory or in Valkey, for one hour at most by default.

**How to set the consent mode:**

- **Your own tenant:** an owner runs `kyberware workspace edit --consent-mode full`. No setting of the server prevents this. If you operate a server for other organisations, read [docs/cli.md](docs/cli.md#workspace-and-workspaces).
- **A different tenant:** the instance operator runs `kyberware workspaces edit <workspace> --consent-mode full` ([docs/cli.md](docs/cli.md#instance-operator)).
- **A new tenant:** `KYBERWARE_CONSENT_MODE` is the default for the first tenant and for each later tenant without a consent mode of its own. It does not change a tenant that exists.
- **A custom domain** can have a stricter consent mode than its tenant: `kyberware domains edit <domain> --consent-mode off`. A new domain has the consent mode of its tenant. If each domain of a tenant has `off`, no click event has data about the visitor. Kyberware then stores the data of the SDKs, but no `link_open` event with a URL on one of these domains.

**After a change of the consent mode:**

- The new consent mode applies to the next click and to the next request of an SDK. Without Valkey, an edge node can use the old one for up to 30 seconds. If Valkey does not answer during the change, this time is up to 10 minutes.
- With a read replica of PostgreSQL, the old consent mode can stay in use for about 6 seconds. If the replica is more than 3 seconds behind, this time is up to 10 minutes.
- The change does not delete stored data.
- After a change from `off`, the statistics count each app installation as a new install at its first request.

### IP Addresses

Kyberware never writes an IP address to the database. `KYBERWARE_IP_STORAGE` (`config.privacy.ipStorage` with Helm) limits what it derives from the address:

| Value | A click event can have |
|---|---|
| `none` | Nothing from the IP address. |
| `hash_only` (default) | A hash of the IP address. The key of the hash changes each day. |
| `prefix`, `full` | Also the network (`/24` or `/48`), but only in the consent mode `full` and with the attribution consent of the visitor. The two values have the same effect. |

### Consent and Data on the Device

[docs/sdk-consent.md](docs/sdk-consent.md) says what each SDK stores, sends, and deletes when the user gives or withdraws a consent. Two rules are important for your privacy notice:

- The iOS and Android SDKs create a random installation ID (`install_id`) at their first start, in each consent mode. If you need the consent of the user for this ID, start the SDK only after the user agrees.
- By default, the iOS and Android SDKs send only the event `link_open` without the analytics consent. The Web SDK sends no event without it.

### Lifetime of the Data

| Data | Lifetime by default |
|---|---|
| Click events, and events of the SDKs | 30 days (`Kyberware:Privacy:Retention:RawDays`) |
| Hourly and daily statistics | 730 days (`Kyberware:Privacy:Retention:AggregatedDays`) |
| Claim codes | They expire after 60 minutes. Kyberware deletes them one day later. |
| Login hints | They expire after 24 hours. Kyberware deletes them one day later. |
| App installations and attributions | Until you erase them, or remove the app |
| Webhook deliveries | No end. The erasure of an app installation replaces its `install_id` with `[erased]`. |
| Tenants and the audit log | No end. If you delete a tenant, its data stays in the database. |

### Erase the Data of an App Installation

Do this procedure when a person asks you to erase their data. You need an API key with the role `owner`.

> **WARNING — Irreversible Data Loss:** You cannot undo the erasure. Make sure that the installation ID belongs to the person who asks.

1. Get the installation ID (`install_id`) of the person from your app or your website. The SDKs can read it.
2. Run `kyberware privacy erase <install-id>`. The command asks you to type the installation ID.
3. Delete the copies outside of PostgreSQL. Your webhook endpoints, a ClickHouse server, and earlier exports can have them.
4. **Verification:** Run the command of step 2 again. It must say that no data is stored for this installation ID.

The command deletes the installation, its attributions, and its SDK events. It also replaces the `install_id` in the stored webhook deliveries. It does not delete claim codes, login hints, and click events, because these have no `install_id`. The API has the same function: `DELETE /api/v1/privacy/installs/{install_id}`.

### Erase an Old Installation ID

Before `1.0.0-b1`, the control plane stored each `install_id` that a client sent. The API and the CLI client cannot erase an identifier with white space, a control character, or a slash, or the identifiers `.` and `..`. The SDKs send a UUID, so such an identifier comes only from a client of your own. The operator erases it in the database.

**Prerequisites:** the stack runs, and you have a shell on the server in the `deploy` directory. With Helm, run the SQL statements on your PostgreSQL server.

1. Open the database: `docker compose exec postgres psql -U kyberware -d kyberware`.
2. List the old identifiers. The list shows a line break as `\n` and a tab as `\t`.

   ```sql
   SELECT id, tenant_id, to_json(install_id) AS install_id FROM installs
   WHERE install_id ~ '[\u0001-\u0020\u007f-\u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000/]' OR install_id IN ('.', '..');
   ```

   > **WARNING — Irreversible Data Loss:** Step 3 deletes all data of one identifier in one tenant. Without a backup, you cannot get the data back. First compare `tenant_id` and `install_id` in the list with the request of the person.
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

### Export the Data of a Tenant

An owner runs `kyberware export -o kyberware-export.zip` (`GET /api/v1/exports/tenant`). The ZIP archive has the configuration of the tenant, its app installations, attributions, abuse reports, and audit log. It does not have the events. `kyberware stats export` exports the statistics.

---

## Decommission and Erase the Data

> **WARNING — Irreversible Data Loss:** These procedures delete all data and all certificates. Without a backup, you cannot get the data back. All short links and printed QR codes stop to work. If you need the data later, first make a backup ([Backup and Restore](#backup-and-restore)) or [export](#export-the-data-of-a-tenant) each tenant.

**Docker Compose:**

1. Open the `deploy` directory.
2. Run `docker compose down --volumes`. This deletes the volumes `postgres_data`, `caddy_data`, `caddy_config`, and `geoip_data`.
3. Delete the `deploy` directory. It has the secrets, and also your GeoIP file.
4. Delete each backup that you do not need.
5. Remove the DNS records that point your domains to the server.
6. **Verification:** Run `docker volume ls`. The list must not have a volume with the name `kyberware_postgres_data`, `kyberware_caddy_data`, `kyberware_caddy_config`, or `kyberware_geoip_data`.

**Helm:**

1. Run `helm uninstall kyberware`.
2. Run `kubectl delete job,secret,serviceaccount,networkpolicy kyberware-migrate --ignore-not-found`. Helm does not delete these objects, and the Secret has all secrets of the installation.
3. If you used the bundled PostgreSQL, delete its volume claims. Their names start with `data-kyberware-postgresql`.
4. Delete your own Kubernetes Secret, `my-values.yaml`, and each backup that you do not need.
5. Remove the DNS records that point your domains to the Ingress controller.
6. **Verification:** Run `kubectl get deployment,job,secret,pvc`. The list must not have an object of Kyberware.

**External PostgreSQL server:** First do the procedure for Docker Compose or for Helm, because PostgreSQL does not delete a database that is in use.

1. Sign in to the server as an administrator.
2. Delete the database and the three roles:
   ```sql
   DROP DATABASE kyberware;
   DROP ROLE kyberware_edge;
   DROP ROLE kyberware_control;
   DROP ROLE kyberware;
   ```
3. **Verification:** Run `SELECT datname FROM pg_database;`. The list must not have `kyberware`.

Your webhook endpoints, a ClickHouse server, and earlier exports can have copies of the data. Delete them too.

---

## SDK Integration

**Audience:** developers of mobile apps and websites.

| Platform | Package | Minimum version | Guide |
|---|---|---|---|
| **Web** | `@kyberware/web` | ES2020. The build for a script tag has less than 10 kB (gzip). | [sdk/web/README.md](sdk/web/README.md) |
| **Android** | `net.kyberware:kyberware-sdk` | Android 7.0 (API 24) | [sdk/android/README.md](sdk/android/README.md) |
| **iOS** | `KyberwareSDK` (SwiftPM) | iOS 15.0, Swift 6 | [sdk/ios/README.md](sdk/ios/README.md) |

- **SDK key:** Give each app an SDK key of its own (`kybsdk_...`). The key can be public, because it can call only `/v1/resolve`, `/v1/resolve-link`, `/v1/events`, and `/v1/login-hints`. It has no access to `/api/v1/*`.
- **Address:** Set the address of the SDK to the host that sends `/v1/*` to the control plane. By default, this is your custom domain. With `values-production.yaml`, it is the host in `ingress.controlHost`.
- **Consent:** Give each decision of the user to the SDK ([docs/sdk-consent.md](docs/sdk-consent.md)).

---

## Management API Reference

**Audience:** developers of API clients.

- **OpenAPI document:** [`src/Kyberware.Control/openapi/kyberware-control.json`](src/Kyberware.Control/openapi/kyberware-control.json) has the credential, the role, the answers, and the permitted values of each route.
- **Interactive reference:** The control plane serves `/openapi/v1.json` and `/scalar/v1` on port `8081` in the environment `Development`. In a different environment, it serves them only when `Kyberware:Control:ExposeApiDocs` is `true`. By default, your public domain does not have these paths.
- **Conventions and stability:** [docs/api-stability.md](docs/api-stability.md) has the rules for names, times, lists, changes, and errors. The API, the webhooks, the public routes of the edge node, and the configuration keys are stable from `1.0.0-b1`. The document says how they can change.
- **Authentication:** Send an API key in the header `Authorization: Bearer kyberware_...`. The CLI client can also sign in through an identity provider ([docs/cli.md](docs/cli.md#single-sign-on)).
- **Repeated requests:** With the header `Idempotency-Key` (1 to 255 characters), you can safely send a request again. The OpenAPI document says which routes accept it: the ones that create, change, or delete a short link, a campaign, a domain, an app, a tenant, or a key.
  - The header `Idempotency-Replayed: true` marks a stored answer. A repeated bulk import with the same key imports nothing, and its answer is the summary of the first import.
  - The control plane shows a new key only one time, and stores only its Argon2id hash. Thus a repeated request for a new API key or SDK key returns HTTP `409` (`one_time_secret`).

---

## Known Limitations

- **Beta Pre-Release:** The behavior can change before `1.0.0-RC1`. From `1.0.0-b1`, the API and the configuration keys change only by the rules in [docs/api-stability.md](docs/api-stability.md). Kyberware uses the released versions of .NET 11, Entity Framework Core 11.0.1, and Npgsql 11.0.0.
- **Unsigned CLI Binaries:** The release binaries have no Authenticode signature and no Apple notarization. Windows SmartScreen and macOS Gatekeeper show a warning at the first start. Verify the Sigstore signatures as [docs/cli.md](docs/cli.md#verify-the-download) describes.
- **SDK Registry Distribution:** The SDKs are not on npm or Maven Central yet. Each release from `1.0.0-b1` has the Web SDK and the Android SDK as signed files. SwiftPM gets `KyberwareSDK` from this repository. CocoaPods trunk is read-only, so the project does not use it.
- **Single-Domain TLS/Ingress:** Docker Compose and Helm configure TLS and routing for one custom domain. Until version `1.1`, each additional domain needs a change that you make yourself ([Add a Custom Domain](#add-a-custom-domain)).
- **Helm Without Valkey:** The protection against a repeated `POST /_dl/consent` works only in one pod, and a change does not reach the caches of the other pods.
- **GeoIP Refresh in Kubernetes:** The automatic refresh needs a volume with the access mode `ReadWriteMany`. Without it, supply the file yourself.
- **ClickHouse Provider:** The provider is experimental and only reads. Kyberware writes all events to PostgreSQL. You operate the replication to ClickHouse yourself ([docs/clickhouse-sync.md](docs/clickhouse-sync.md)).
- **Key Rotation:** The control plane replaces only the webhook signing key. The key of the consent token on the edge nodes changes only when you change `KYBERWARE_EDGE_SECRET`. No command replaces a key immediately ([Webhook Signing Keys](#webhook-signing-keys)).
- **Deferred Deep Links Without an Interstitial:** A deferred deep link needs an `app_or_store` rule without `interstitial: never`. A `store_only` rule always goes to the store, without the consent form and without a claim code. An `app_or_store` rule with `interstitial: never` does the same, except in an in-app browser. The import from Firebase makes such a rule for iOS when a link has a forced redirect and goes to the App Store.
- **Firebase Dynamic Links Import:** The import does not take the iPad settings and the minimum app versions of a link. A short link with a path before the slug (`/share/abcd`) needs a redirect in your proxy. If two slugs differ only in upper and lower case, you can keep only one of them ([docs/cli.md](docs/cli.md#move-from-firebase-dynamic-links)).
- **Languages of the Pages:** The interstitial and the error pages have four languages. No setting adds a language, changes a text, or gives a short link a fixed language. The words that Kyberware adds to an Open Graph preview or a QR code are only in English, and so are the JSON errors. An Open Graph preview shows your title and your description without a change.
- **Web Smart Banner Icon:** In `data-banner`, `iconUrl` must be an absolute `https://` URL. The Web SDK ignores a relative path.
- **Web SDK Without Attribution Consent:** When a visitor gives only the analytics consent, the events have a temporary `install_id` that changes at each page load. The statistics then count each page load with events as one install.

---

## Build and Test from Source

**Audience:** contributors. [CONTRIBUTING.md](CONTRIBUTING.md) has the rules for a change.

**Prerequisites:** .NET SDK 11, Node.js 22 or later (for `sdk/web`), Python 3.12 (for the scripts in `.github/scripts` and `tests/upgrade`), and Docker (for the integration tests and `tests/upgrade`).

| Folder | Contents |
|---|---|
| `src/Kyberware.Edge`, `src/Kyberware.Control`, `src/Kyberware.Cli` | The edge node, the control plane, and the CLI client |
| `src/Kyberware.Domain`, `src/Kyberware.Crypto` | The routing engine, the consent rules, and the cryptography |
| `src/Kyberware.Persistence`, `src/Kyberware.Persistence.Fast` | The database model with its migrations, and the fast reads and writes of the edge node |
| `src/Kyberware.Analytics.Postgres`, `src/Kyberware.Analytics.ClickHouse` | The statistics, with their retention and export |
| `tests` | The test suites, a driver for fuzz tests, the load test (`load`), and the upgrade test (`upgrade`) |
| `deploy` | The Compose file, the Dockerfiles, the Helm chart, and a .NET Aspire host for local work |
| `sdk` | The Web SDK, the Android SDK, and the iOS SDK |

Build the solution, and run the test suites:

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

- **CLI client from source:** `dotnet run --project src/Kyberware.Cli -- --help`
- **Archive of the CLI client:** `python .github/scripts/cli-package.py package --rid win-x64 --out artifacts/cli --smoke always`
- **Upgrade of the last release to your source, and back (Linux):** `python3 tests/upgrade/upgrade.py compose --build --restore` ([Database migrations and upgrades](CONTRIBUTING.md#database-migrations-and-upgrades))

---

## Contributions, Security, and License

- **Contributions:** Read [CONTRIBUTING.md](CONTRIBUTING.md), and sign the Contributor License Agreement ([CLA.md](CLA.md)) before you open a pull request.
- **Security:** Report a vulnerability privately, as [SECURITY.md](SECURITY.md) describes: with an e-mail to `security@kyberware.net`, or with the private vulnerability reporting of GitHub.
- **Changes:** [CHANGELOG.md](CHANGELOG.md) has all changes and the rules for version numbers.
- **License of the engine** (everything outside of `sdk/` and `Package.swift`): [GNU Affero General Public License v3.0 only](LICENSE). See [NOTICE](NOTICE).
- **License of the SDKs** (`sdk/` and `Package.swift`): MIT. You can use the SDKs in closed-source and commercial apps.
- **Commercial terms:** The maintainer can also license Kyberware under commercial terms ([CLA.md](CLA.md)).
