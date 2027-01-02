# Kyberware

Kyberware is a self-hosted engine for deep links and attribution. It uses .NET 11, EF Core 11, and PostgreSQL. With Kyberware, you run short links on your own domain:

- **Routing:** Each visitor goes to a mobile app, an app store, or a web page. Rules, campaigns, and A/B tests select the target.
- **Association files:** Kyberware publishes the files that iOS Universal Links and Android App Links require.
- **Deferred deep links:** A newly installed app learns which short link brought the visitor in.
- **Attribution:** Kyberware counts clicks, installs, and conversions, and sends signed webhooks to your backend.
- **Tenants:** More than one organization can use one installation. Each tenant has its own custom domains, keys, and consent mode.

You manage Kyberware with a CLI client or a REST API. Kyberware does not send click data to third-party vendors, so you keep full ownership of your infrastructure and your visitor data. It replaces link services that come to an end, for example Firebase Dynamic Links (January 11, 2027).

> **NOTICE — Alpha Release (`1.0.0-a3`):** This release is an early preview. Automated pipelines build and test the containers, the CLI client, and the SDKs. From `1.0.0-b1`, the API, the SDKs, and the configuration change only by the rules in [docs/api-stability.md](docs/api-stability.md). The behavior can change before `1.0.0-RC1`. Read [Known Limitations](#known-limitations) before you deploy this release.

| You want to | Read |
|---|---|
| Understand Kyberware | [How Kyberware Works](#how-kyberware-works) |
| Try it on your computer | [Quick Start](#quick-start-local-development), and then [First Configuration](#first-configuration) |
| Install and operate it | The sections from [Prerequisites](#prerequisites) to [Decommission and Erase the Data](#decommission-and-erase-the-data), in this order |
| Upgrade it, or go back | [Upgrade and Way Back](#upgrade-and-way-back) |
| Correct a problem | [Troubleshooting](#troubleshooting) |
| Decide which personal data it stores | [Privacy and Data Lifecycle](#privacy-and-data-lifecycle) |
| Manage short links in a terminal | [docs/cli.md](docs/cli.md) |
| Move your links from Firebase Dynamic Links | [docs/cli.md](docs/cli.md#move-from-firebase-dynamic-links) |
| Add it to an app or a website | [SDK Integration](#sdk-integration) |
| Write a client of the API | [Management API Reference](#management-api-reference) |
| Change its source | [Build and Test from Source](#build-and-test-from-source) |

[docs/glossary.md](docs/glossary.md) defines the terms of this manual.

---

## How Kyberware Works

**Audience:** readers who are new to Kyberware, and system architects.

### From the Click to the App

- **You create a short link** with the CLI client or the API. It has a slug and a target URL. It can also have a deep link path, UTM parameters, Open Graph metadata, a validity window, and routing rules.
- **A visitor opens the short link, and the device has the app.** The operating system opens the app directly, through Universal Links or App Links.
- **A visitor opens the short link, and the device does not have the app.** An edge node answers:
  - A desktop browser goes to the target URL.
  - With an `app_or_store` rule, a mobile browser gets an interstitial. This page has an app button and a link to the store.
  - A known social crawler gets an Open Graph preview.
- **The visitor opens the new app for the first time.** The SDK calls `POST /v1/resolve`, and the control plane connects the app installation with the earlier click. For this, it uses the Google Play install referrer, a six-character claim code (iOS), or a login hint from your website. As an option, it can also use a [probabilistic match](#switch-on-the-probabilistic-match) on device signals.
- **You read the results** with `kyberware stats` and `kyberware watch`, or you export them as CSV or Parquet. Your backend gets webhooks, for example `link.created`, `link.updated`, and `attribution.created`.

The control plane matches an app installation to a click only in the consent mode `full`, and only with the attribution consent. [Consent Modes](#consent-modes) has the rules.

The interstitial and the error pages are in English, Slovak, Czech, or German. The `Accept-Language` header of the browser selects the language. The default is English.

### Components

Kyberware has two services: the edge node (`kyberware-edge`) and the control plane (`kyberware-control`).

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
| **Control plane** (`kyberware-control`) | Manages tenants, custom domains, apps, short links, and keys. It also takes the data of the SDKs, matches app installations to clicks, sends webhooks, and runs the background jobs. |
| **PostgreSQL** 16 or later | Stores all data. The Compose file has PostgreSQL 19. |
| **Valkey** 8 | Has the shared cache and the counters of the rate limits, and carries messages between the services. |
| **ClickHouse** (optional, experimental) | Answers analytics queries. Kyberware only reads from it ([docs/clickhouse-sync.md](docs/clickhouse-sync.md)). |

- **Speed:** The load test opens 2,000 short links per second. Its limits are 25 ms for the p95 latency and 50 ms for the p99 latency.
- **No calls to third parties:** An edge node makes an Open Graph preview from stored metadata, without an outbound HTTP call.
- **Background jobs:** You can run more than one replica of the control plane. A lock in PostgreSQL makes sure that only one of them does a job at a time.
- **Security:** Both services run as a non-root user with a read-only root file system. .NET diagnostics are off (`DOTNET_EnableDiagnostics=0`). The edge nodes never get `KYBERWARE_MASTER_SECRET`.

[docs/arch.md](docs/arch.md) has the details.

### Cache Levels

An edge node looks for a short link in L1, then in L2, and then in L3. It copies an answer from L3 into both caches.

| Level | Where | Who uses it | Lifetime by default |
|---|---|---|---|
| **L1** | HybridCache (.NET 11), in the memory of an edge node | This edge node | 30 seconds (`L1Seconds`) |
| **L2** | Valkey, in memory | All edge nodes | 10 minutes (`L2Minutes`) |
| **L3** | PostgreSQL, on disk | The complete installation | No end |

- **Size of L1:** L1 takes at most a quarter of the memory limit of an edge node. When it is full, the edge node first deletes the entries that it did not use for the longest time.
- **Other lifetimes:** An association file stays in the caches for 15 minutes. A slug or an association file that does not exist stays there for 15 seconds. An address that asks for too many of these slugs gets HTTP `404` for each short link of this domain for 15 minutes. A network has a limit of its own ([Rate Limits](#rate-limits)).
- **Changes:** When you change a short link or a custom domain, the control plane first writes the change to PostgreSQL. Then it deletes the entries of this short link or domain in Valkey, and tells all edge nodes to delete their own copies (channel `kyberware:cache:invalidation`).
- **Read replica of PostgreSQL** (`ConnectionStrings__PostgresRead`): A replica gets each change a little later. Thus the edge nodes delete the entries a second time, 3 to 6 seconds later. If the replica is more than 3 seconds behind, an old value can stay in use for up to 10 minutes.
- **Clicks:** A redirect never waits for the statistics. An edge node keeps up to 100,000 click events in memory. It writes them to PostgreSQL when it has 5,000 events, or after 250 ms. If the process stops abnormally, it loses the events in memory.

### Behavior During an Outage

**Valkey does not answer:**

- The short links continue to work, because the edge nodes read them from L1 and from PostgreSQL. A visitor does not wait for a stopped Valkey. If Valkey hangs, a visitor waits for about one second at most.
- Each replica counts the rate limits for itself.
- The consent form of the interstitial (`POST /_dl/consent`) does not work, because an edge node cannot check its single-use token.
- The edge nodes do not hear about a change. The control plane stores the change and writes a warning to its log. An edge node can use the old value for up to 30 seconds, and an old association file for up to 15 minutes.
- A different replica of the control plane can accept a revoked key for up to 60 seconds (`Kyberware:Identity:CredentialCacheSeconds`).
- When a service is connected to Valkey again, it deletes all entries in its own cache. But if Valkey only hangs for some seconds, the connection can stay. An old value can then be in use for up to 10 minutes.

**PostgreSQL does not answer:**

- The edge nodes serve each short link that is in L1 or L2, until its entry expires.
- All other short links get HTTP `503`. If PostgreSQL hangs, a visitor waits between 5 and 16 seconds for this answer.
- The edge nodes lose the click events of this time.
- The API and the SDK routes answer with HTTP `503`. If PostgreSQL hangs, this can take about two minutes.
- The control plane keeps a checked key in memory for 60 seconds at most. After that, it must check the key again, and this is not possible now. A network that sends more than 10 requests with this key in one minute then gets HTTP `429` for the further ones. This applies to an API key and to an SDK key, also to a correct one.
- After a `503` or a `429`, the SDKs keep their events and send them later.
- When PostgreSQL answers again, the first query of an edge node can still fail, because its connection is old. One visitor then gets HTTP `503`, or the edge node loses the click events of up to 250 ms.

---

## Prerequisites

**Audience:** system administrators. This section and the next ones follow the life of an installation, up to [Decommission and Erase the Data](#decommission-and-erase-the-data).

For each installation, you need:

- **CLI client:** the `kyberware` CLI client on your computer, with the same release as the server ([docs/cli.md](docs/cli.md#install)).
- **Domain:** a domain for the short links, for example `go.example.com`, and the right to change its DNS records.
- **Certificate:** a publicly trusted certificate for this domain. Apple and Google get association files only over HTTPS, and only with such a certificate. With Docker Compose, Caddy gets the certificate for you.
- **Safe storage:** encrypted storage with restricted access, outside of the server, for the secrets and the backups.

| | Option A: Docker Compose | Option B: Helm |
|---|---|---|
| Computers | A Linux server (x64 or Arm64) with 2 CPUs, 4 GB of memory, and 20 GB of disk space | A cluster with Kubernetes 1.29 or later, and nodes with x64 or Arm64. By default, the pods request 1.2 CPUs and 1.1 GB of memory in total. |
| Tools | Docker Engine 24 or later with Docker Compose v2, `git`, and `openssl` | Helm 3.14 or later, `kubectl`, and `openssl` |
| Rights | The user `root`, or a user that can run `docker` | An account that can create objects in one namespace, for example Deployments, Secrets, and NetworkPolicies |
| Databases | The Compose file has them. | PostgreSQL 16 or later, with an administrator that can create roles. The server must permit the extension `citext`. Valkey 8. |
| Inbound ports | `80/TCP`, `443/TCP`, and `443/UDP` from the internet | The ports of your Ingress controller |
| Outbound ports | `443/TCP` to the internet, and DNS | The same |

- **Docker Engine:** Use 29.8.2 or later if you can. It fixes CVE-2026-92543, which concerns the download of images.
- **Kubernetes 1.29:** Switch on the feature gate `PodLifecycleSleepAction`, or set `edge.preStopSleepSeconds` and `control.preStopSleepSeconds` to `0`. Later versions do not need this.
- **Automatic scaling:** By default, the chart runs 3 to 20 edge pods, and their CPU load decides the number. For this, the cluster needs a metrics server (`metrics.k8s.io`).
- **Outbound connections:** The images come from `ghcr.io` and `docker.io`. Caddy asks a certificate authority. The control plane sends webhooks and checks your custom domains. The edge nodes only ask DNS, to check whether a search crawler is real.

---

## Installation

| Way | Use it for |
|---|---|
| [Quick Start](#quick-start-local-development) | A test or development on your own computer |
| [Option A](#option-a-single-server-docker-compose) | One server with all components |
| [Option B](#option-b-kubernetes-helm) | A Kubernetes cluster, with a PostgreSQL server and a Valkey server of your own |

The images and the Helm chart have signatures. [SECURITY.md](SECURITY.md#verifying-releases) says how to verify them.

### Quick Start (Local Development)

**Prerequisites:**

- Docker Engine 24 or later with Docker Compose v2, on Linux, macOS, or Windows. Use 29.8.2 or later if you can, because it fixes CVE-2026-92543.
- The source of a release: `git clone --depth 1 --branch v<release> https://github.com/MAGORS-organisation/Kyberware.NET.git`.
- The `kyberware` CLI client of the same release ([docs/cli.md](docs/cli.md#install)).
- For the newest source, clone the branch `develop`. Its server can refuse the CLI client of a release. Thus install the .NET SDK 11, and write `dotnet run --project src/Kyberware.Cli --` in place of `kyberware`.
- Free TCP ports on `127.0.0.1`: `8080` (edge node), `8081` (control plane), `5432` (PostgreSQL), and `6379` (Valkey).
- Free ports `80/TCP`, `443/TCP`, and `443/UDP` for Caddy. To use different ports, first run the script of step 2 without its option. Then set `KYBERWARE_HTTP_PORT` and `KYBERWARE_HTTPS_PORT` in `deploy/.env`.

1. Open the `deploy` directory.

   > **CAUTION — Not for Production:** This stack uses the environment `Development` and a certificate that no browser trusts. Do not use it for a public server.
2. Run `bash setup-dev.sh --build` on Linux or macOS. On Windows, run `powershell -ExecutionPolicy Bypass -File .\setup-dev.ps1 -Build`.

   The script makes `deploy/.env` with random secrets, `KYBERWARE_DOMAIN=localhost`, and `KYBERWARE_TLS=internal`. Then it builds the images and starts the stack. The file `docker-compose.dev.yml` binds the ports of the services to `127.0.0.1`.
3. **Verification:** Open `http://localhost:8080/healthz` and `http://localhost:8081/healthz` in a browser. Each page must show `Healthy`.

Continue with [First Configuration](#first-configuration). After a change in `deploy/.env`, run the script again with `--up` in place of `--build` (Windows: `-Up`).

To remove the stack with its data, run `docker compose down --volumes` in the `deploy` directory. The images that you built have the names `kyberware-edge:dev` and `kyberware-control:dev`. To remove them too, run `docker image rm kyberware-edge:dev kyberware-control:dev`.

### Option A: Single Server (Docker Compose)

In addition to the [Prerequisites](#prerequisites), you need:

- A DNS record of the type A that points your domain to the IPv4 address of the server. The domain must have no AAAA record. The network of the Compose file has only IPv4, so the services see each visitor with IPv6 as the Docker gateway.
- The `deploy` directory of the release: `git clone --depth 1 --branch v<release> https://github.com/MAGORS-organisation/Kyberware.NET.git`.
- These values for the file `.env`:

| Variable | Value |
|---|---|
| `KYBERWARE_DOMAIN` | The domain of your short links, for example `go.example.com`. |
| `KYBERWARE_TLS` | Your e-mail address, for the certificate authority (ACME). With the value `internal`, Universal Links and App Links do not work. |
| `POSTGRES_PASSWORD`, `KYBERWARE_CONTROL_DB_PASSWORD`, `KYBERWARE_EDGE_DB_PASSWORD`, `VALKEY_PASSWORD` | Four different passwords of letters and digits. Make each one with `openssl rand -hex 24`. |
| `KYBERWARE_MASTER_SECRET`, `KYBERWARE_EDGE_SECRET` | Two different secrets of 32 characters or more. Make each one with `openssl rand -base64 48`. |
| `KYBERWARE_BOOTSTRAP_INITIAL_API_KEY` | The bootstrap owner key, for the first start. Its comment in `.env.example` has the command that makes it. |

1. Open the `deploy` directory.
2. Copy `.env.example` to `.env`. Then run `chmod 600 .env`, so that only you can read the secrets.

   > **WARNING — Data Loss:** If you set `POSTGRES_IMAGE` to PostgreSQL 16 or 17, you lose all data at the next `docker compose down`. The Compose file mounts the data path of PostgreSQL 18 and later. Keep `postgres:19`, or use an external server ([Database Roles](#database-roles)).
3. Set every `REQUIRED` variable in `.env`, and `KYBERWARE_BOOTSTRAP_INITIAL_API_KEY`. The table above has the values.

   > **WARNING — Key Loss:** A backup of the database does not have `KYBERWARE_MASTER_SECRET` and `KYBERWARE_EDGE_SECRET`. If you lose or change one of them, Kyberware cannot use its stored webhook secrets, webhook signing keys, click identifiers, and claim codes anymore. Copy `.env` to safe storage before you do step 4.
4. Run `docker compose up -d`.
5. **Verification:** Do these two checks:
   - Run `docker compose ps -a`. The service `migrate` must show `Exited (0)`, and each other service must show `healthy`. If a service shows `health: starting`, wait 20 seconds and run the command again.
   - Open `https://<your-domain>/healthz`. The response must be HTTP `200`. Caddy gets the certificate after its first start. If the browser shows a certificate error, wait one minute and try again.

Continue with [First Configuration](#first-configuration).

### Option B: Kubernetes (Helm)

In addition to the [Prerequisites](#prerequisites), you need:

- A DNS record that points your domain to your Ingress controller.
- cert-manager with an issuer, or a certificate of your own for your domain.

The commands use the release name `kyberware` and your current namespace. Use the same name and the same namespace in all later procedures.

Helm stores the values of an installation in the cluster, also the secrets. For production, use [a Kubernetes Secret of your own](#use-a-kubernetes-secret-of-your-own) in place of step 4.

1. Create the database and the three roles of Kyberware on your PostgreSQL server. Do steps 1 and 2 for an external PostgreSQL server in [Database Roles](#give-each-service-a-role-of-its-own).
2. Create `my-values.yaml` with your domain, your certificate, the connection strings, and the networks of your two servers:
   ```yaml
   ingress:
     className: nginx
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
   - **Ingress controller:** the example is for ingress-nginx in the namespace `ingress-nginx`. For a different one, change `ingress.className`, and also set `ingress.controller` and `networkPolicy.ingressController`.
   - **Large bulk imports:** an import can have 64 MiB. If your Ingress controller or a proxy in front of it limits the size of a request, permit this size for the path `/api/v1/links/bulk`. For ingress-nginx, the chart does this with an Ingress of its own. By default, Traefik ends a request when its body needs more than 60 seconds (`respondingTimeouts.readTimeout`). An API client of your own must send a `Content-Length` or use HTTP/2, because some proxies end a large import without them.
   - **Valkey:** keep the connection string in this file. Helm divides a value of `--set` at each comma.
   - **Bundled PostgreSQL and Valkey (only for an evaluation):** omit `externalPostgres`, `externalValkey` and `networkPolicy`. Set `postgresql.enabled` and `valkey.enabled` to `true`, and set `postgresql.auth.password` and `valkey.auth.password`. For each password, use the output of `openssl rand -hex 24`. Without them, the chart stops with a message.
   - **Network policy:** the edge nodes and the migration job can connect only to the servers in `networkPolicy`. If a server does not use the port `5432` or `6379`, also set `networkPolicy.postgres.port` or `networkPolicy.valkey.port`.
3. Generate a bootstrap owner key and two secrets:
   ```sh
   owner_key="kyberware_$(LC_ALL=C tr -dc A-Za-z0-9 </dev/urandom | head -c 8)_$(LC_ALL=C tr -dc A-Za-z0-9 </dev/urandom | head -c 43)"
   master_secret="$(openssl rand -base64 48)"
   edge_secret="$(openssl rand -base64 48)"
   ```

   > **WARNING — Key Loss:** A backup of the database does not have `master_secret` and `edge_secret`. If you lose or change one of them, Kyberware cannot use its stored webhook secrets, webhook signing keys, click identifiers, and claim codes anymore. Copy the three values to safe storage before you continue.
4. Install the chart:
   ```sh
   helm install kyberware oci://ghcr.io/magors-organisation/charts/kyberware --version 1.0.0-a3 \
     -f my-values.yaml \
     --set secrets.masterSecret="$master_secret" \
     --set secrets.edgeSecret="$edge_secret" \
     --set secrets.bootstrapOwnerKey="$owner_key"
   ```
5. **Verification:** Do these three checks:
   - Run `kubectl get pods`. The migration job must show `Completed`. The `edge` and `control` pods must show `Running`, and all their containers must be ready.
   - Check the log of the migration job and the roles of the services. Do steps 5 and 6 for an external PostgreSQL server in [Database Roles](#give-each-service-a-role-of-its-own), but without `helm upgrade`.
   - Open `https://<your-domain>/healthz`. The response must be HTTP `200`.

Continue with [First Configuration](#first-configuration).

#### Use a Kubernetes Secret of Your Own

With a Secret of your own, the chart reads all secrets and connection strings from it. Do these steps in place of step 4 of the installation.

1. Get the file `deploy/helm/kyberware/values-production.yaml` from the Git tag of the release (`v<release>`).
2. Create a Kubernetes Secret with all secrets and connection strings. The comment above `secrets` in this file lists its keys.
3. Change each part of the file that has the comment `CHANGE ME`. The host in `ingress.controlHost` needs a DNS record too.

   > **WARNING — Too Many Rights:** If you omit the next step, both services use the role that owns the tables. A person who takes control of an edge node can then read and change all data.
4. Remove the comment sign and one space in front of `keys` and of the two key names, below `secrets`.
5. Remove `externalPostgres` and `externalValkey` from `my-values.yaml`. The chart does not use them with a Secret of your own. If you use the bundled Valkey (`valkey.enabled=true`), its password must be the same in two places: in `valkey.auth.password`, and in the connection string in your Secret.
6. Run the command `helm install` of step 4 above without the three `--set` options. Write `-f values-production.yaml` in front of `-f my-values.yaml`, because the last file has priority.
7. **Verification:** Do step 5 of the installation.

---

## First Configuration

**Prerequisites:**

- An installation that passed its verification.
- The bootstrap owner key: the value of `KYBERWARE_BOOTSTRAP_INITIAL_API_KEY` in `deploy/.env`, or the value of `owner_key` with Helm.
- The address of the API, and the domain of your short links:

| Installation | `<server>` | `<your-domain>` |
|---|---|---|
| Quick Start | `http://localhost:8081` | `localhost` |
| Option A | `https://go.example.com` | `go.example.com` |
| Option B | `https://go.example.com`, or the host in `ingress.controlHost` if you set it | `go.example.com` |

### Replace the Bootstrap Owner Key

On an empty database, the control plane creates the tenant `default`. It gives this tenant the bootstrap owner key, with the name `root-bootstrap`. The CLI client calls a tenant a workspace.

> **WARNING — Full Control:** A person who has the bootstrap owner key has full control of the tenant. Replace it immediately after your first sign-in. Never commit `deploy/.env` to version control.

1. Run `kyberware login --server <server>`.
2. Paste the bootstrap owner key at the prompt.
3. Run `kyberware keys create --name <your-name> --role owner`. The command shows the new key only one time.
4. Copy the new key to safe storage.
5. Make a second owner key: do steps 3 and 4 again with a different name. If you lose the first key, the second one gives you access.
6. Do steps 1 and 2 again with the first new key.
7. Run `kyberware whoami`. The output must show the name of this key.

   > **WARNING — Loss of Access:** If you lose all owner keys, nobody can manage the tenant, and without single sign-on no command restores the access. Do step 8 only if step 7 shows the new key and you saved both keys.
8. Run `kyberware keys revoke root-bootstrap`.
9. **Verification:** Run `kyberware keys list`. The list must have your two new keys, but not `root-bootstrap`.

### Create Your First Short Link

As an alternative to this procedure and the next one, run `kyberware setup`. It asks you for each value ([docs/cli.md](docs/cli.md#first-steps)).

1. Run `kyberware domains add <your-domain>`.
2. If the command shows a DNS TXT record, publish this record at your DNS provider.
3. Run `kyberware domains verify <your-domain>`. Each check must pass. With the Quick Start, omit this step, because the checks always fail for `localhost`.
4. Run `kyberware links create https://example.com/welcome`. The output has the address of the new short link.
5. **Verification:** Open the short link in a browser. With the Quick Start, open `http://localhost:8080/<slug>`. The browser must go to `https://example.com/welcome`.

### Open Your App from a Short Link

1. Run `kyberware apps add ios <bundle-id> --team-id <team-id> --store-id <store-id>` for an iOS app.
2. Run `kyberware apps add android <package> --fingerprint <sha256>` for an Android app.
3. Run `kyberware apps sdk-keys create <app>` for each app. If both apps have the same name, write `ios:<bundle-id>` and `android:<package>`.
4. Copy each SDK key, because the command shows it only one time.
5. Run `kyberware links create https://example.com/welcome --app <app>`. Repeat `--app` if the two apps have different names.
6. If you need deferred deep links, first read [Consent Modes](#consent-modes). Then run `kyberware workspace edit --consent-mode full`.
7. **Verification:** Do these two checks:
   - Run `kyberware links test <link> --preset iphone-safari`, or use the preset `android-chrome`. The result must be the interstitial.
   - Open `https://<your-domain>/.well-known/apple-app-site-association` (iOS) or `https://<your-domain>/.well-known/assetlinks.json` (Android). The response must be HTTP `200` with the content type `application/json`.

> **NOTICE — Old Association Files:** After a change of an app or a domain, a device can keep the old association file for up to 7 days. A device with Android 14 or older reads the new file only when the user installs or updates the app.

**Next steps:**

- **Your apps and websites:** Their developers continue with [SDK Integration](#sdk-integration).
- **Other organizations on your installation:** Give each one a tenant of its own ([docs/cli.md](docs/cli.md#workspace-and-workspaces)). A new tenant has no API key, so its people need single sign-on.
  - **Proof of a domain:** From the second tenant on, each new domain needs a DNS TXT record before it becomes active. A domain that is active stays active. To change this rule, set `KYBERWARE_REQUIRE_DOMAIN_OWNERSHIP_VERIFICATION` in `deploy/.env`, or `control.config.requireDomainOwnershipVerification` in the Helm values.
- **Single sign-on:** Your colleagues can sign in through your identity provider ([docs/cli.md](docs/cli.md#what-the-identity-provider-needs)).

---

## Operation and Maintenance

These rules apply to all procedures from here on:

- Run each `docker compose` command in the `deploy` directory on the server.
- If you changed `POSTGRES_USER` or `POSTGRES_DB`, write your values in place of `kyberware` in each `psql`, `pg_dump`, and `pg_restore` command.
- With an external PostgreSQL server, run each SQL statement on your server.
- `helm upgrade` always means step 3 and step 4 of [Upgrade a Helm Installation](#upgrade-a-helm-installation). The command needs the secrets and the values files of the installation.
- `docker compose up -d` and `helm upgrade` also start the database migration, and the migration waits until no backup (`pg_dump`) runs. With Docker Compose, a service with a changed setting does not run during this time. Thus do not use these commands while a backup runs.
- After `docker compose up -d`, a service can show `health: starting`, and the API can answer with HTTP `503`. Wait 20 seconds, and do the check again.

### Check the State

| You want to see | Docker Compose | Helm |
|---|---|---|
| The state of the services | `docker compose ps -a` | `kubectl get pods` |
| The log of the edge nodes | `docker compose logs kyberware-edge` | `kubectl logs -l app.kubernetes.io/component=edge --tail=-1` |
| The log of the control plane | `docker compose logs kyberware-control` | `kubectl logs -l app.kubernetes.io/component=control --tail=-1` |
| The log of the database migration | `docker compose logs migrate` | `kubectl logs job/kyberware-migrate`, for 10 minutes after its end |

- **`--tail=-1`:** Without this option, `kubectl` shows only the last 10 lines of each pod.
- **`https://<your-domain>/healthz`** returns HTTP `200` when an edge node runs. This check does not look at PostgreSQL.
- **`https://<your-domain>/readyz`** has one line for each check of an edge node. It also returns HTTP `200` when a line shows `Degraded`:
  - `database: Degraded` means that the edge node cannot read the short links in PostgreSQL.
  - `resolve: Degraded` means that the edge node does not have the GeoIP database that you configured, or that it lost click events since its start.
- **`kyberware status`** shows what you did not set up yet, and what needs your attention.

To stop Kyberware without a loss of data, run `docker compose stop`. To start it again, run `docker compose up -d`.

### Change a Setting

These files have the settings with their default values:

- **Docker Compose:** `deploy/.env.example`.
- **Helm:** `deploy/helm/kyberware/values.yaml`.
- **More settings of the services:** the file `appsettings.json` of the [edge node](src/Kyberware.Edge/appsettings.json) and of the [control plane](src/Kyberware.Control/appsettings.json). As a variable, such a setting has two underscores in place of each colon. For example, `Kyberware:Telemetry:ExposePrometheusMetrics` is `Kyberware__Telemetry__ExposePrometheusMetrics`.

Write each name exactly. A service ignores a name that it does not know, and it shows no message.

**Docker Compose:**

1. Set the variable in `deploy/.env`. If `.env.example` does not have it, write it into `deploy/docker-compose.override.yml`. Make this file if it does not exist:
   ```yaml
   services:
     kyberware-control:
       environment:
         Kyberware__Telemetry__ExposePrometheusMetrics: "true"
   ```

   > **CAUTION — Short Interruption:** When a setting of the edge nodes changes, Docker Compose replaces all edge nodes at the same time. The short links then do not answer for about 10 seconds. Do step 2 when you have few visitors.
2. Run `docker compose up -d`. Do not use `docker compose restart`, because the services then keep the old values.
3. **Verification:** Do these two checks:
   - Run `docker compose config`. The `environment` of the service must have your value. The output also has your secrets, so do not share it.
   - Run `docker compose ps -a`. The service `migrate` must show `Exited (0)`, and each other service must show `healthy`. With a value that is not valid, a service does not start, and its log names the setting.

**Helm:**

1. Set the value in `my-values.yaml`. If `values.yaml` does not have it, write the variable into `edge.config.extra` or `control.config.extra`.
2. Run `helm upgrade` (step 3 and step 4 of [Upgrade a Helm Installation](#upgrade-a-helm-installation)).
3. **Verification:** Do these two checks:
   - Run `kubectl get pods`. Each `edge` and `control` pod must be ready.
   - If the setting is below `config`, `edge.config`, or `control.config`, run `kubectl get configmap kyberware-edge kyberware-control --output=yaml`. The output must have its variable with your value.

### Update PostgreSQL, Valkey, and Caddy

This procedure is for Docker Compose. Do it regularly, to get the security fixes of PostgreSQL 19, Valkey 8, and Caddy 2. It does not change the release of Kyberware, because `KYBERWARE_VERSION` names an exact release.

1. Make sure that no backup (`pg_dump`) runs.
2. Run `docker compose pull`. The command must end without an error. `docker compose up -d` alone does not look for newer images.
3. Run `docker compose up -d`. The short links do not answer for some seconds.
4. **Verification:** Do these two checks:
   - Run `docker compose ps -a`. The service `migrate` must show `Exited (0)`, and each other service must show `healthy`.
   - Run `docker compose exec -T postgres postgres --version`. Compare the version with the [newest release of PostgreSQL 19](https://www.postgresql.org/support/versioning/).

### Add a Custom Domain

Docker Compose and Helm configure TLS and routing for one domain. You configure each additional domain yourself in the proxy, which is Caddy or your Ingress controller.

**Docker Compose:**

1. Add a DNS record of the type A that points the new domain to the server. The domain must have no AAAA record ([Option A](#option-a-single-server-docker-compose)).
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
3. Check the file: `docker compose run --rm --no-deps caddy caddy validate --config /etc/caddy/Caddyfile`. The output must have the line `Valid configuration`.

   > **WARNING — Complete Outage:** With a mistake in `Caddyfile`, Caddy does not start, and no domain answers. Do step 4 only if step 3 shows `Valid configuration`.
4. Run `docker compose restart caddy`. The short links do not answer for some seconds.
5. Run `kyberware domains add go2.example.com`. If the command shows a DNS TXT record, publish this record.
6. **Verification:** Run `kyberware domains verify go2.example.com`. Each check must pass.

**Helm:**

1. Add a DNS record that points the new domain to your Ingress controller.

   > **CAUTION — Refused Association Files:** Apple and Google refuse an association file that comes with a redirect. Do not redirect a path below `/.well-known`.
2. Make Ingress objects of your own for the new domain, with the rules of [ingress.yaml](deploy/helm/kyberware/templates/ingress.yaml).
3. Run `kyberware domains add go2.example.com`. If the command shows a DNS TXT record, publish this record.
4. **Verification:** Run `kyberware domains verify go2.example.com`. Each check must pass.

### Database Roles

Kyberware signs in to PostgreSQL with three roles:

| Role | Who uses it | Rights |
|---|---|---|
| `kyberware` | The database migration, and you for a backup or an SQL command | It owns the tables. With Docker Compose, this is `POSTGRES_USER`, a superuser of the database server. |
| `kyberware_control` | The control plane | It reads and writes the data. It cannot change the schema, and it cannot change or delete an entry of the audit log. |
| `kyberware_edge` | The edge nodes | It reads short links, domains, apps, and tenants, and it writes clicks and claim codes. It cannot read a key, an app installation, or a click. |

Each run of the database migration gives the two services their rights again. Thus a new release needs no `GRANT` from you. [docs/arch.md](docs/arch.md#5-deployment) has more information.

A new installation has the three roles from the start. An installation from before `1.0.0-b1` uses only the first role, for all services. This continues to work, but a person who takes control of an edge node can then read and change all data. To prevent this, give each service a role of its own.

#### Give Each Service a Role of Its Own

**Docker Compose with the PostgreSQL of the Compose file:**

1. Add these lines to `deploy/.env`. Set two different new passwords of letters and digits, for example from `openssl rand -hex 24`:
   ```sh
   KYBERWARE_CONTROL_DB_USER=kyberware_control
   KYBERWARE_CONTROL_DB_PASSWORD=
   KYBERWARE_EDGE_DB_USER=kyberware_edge
   KYBERWARE_EDGE_DB_PASSWORD=
   ```
2. Make sure that no backup (`pg_dump`) runs until the end of step 4. The migration waits for it, and in step 4 the short links do not answer during this time.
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
   - The list can also have `kyberware-analytics`, a part of the control plane. It must have the role `kyberware_control` too.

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
   - **Helm with a Kubernetes Secret of your own:** add two keys, each with the connection string of one service. Write their names into `secrets.keys.postgresControlConnectionString` and `secrets.keys.postgresEdgeConnectionString`.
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

   > **WARNING — Too Many Rights:** If the edge nodes read from a replica and you omit step 4, they keep the password of the role `kyberware`. This role can change all data.
4. If the edge nodes read from a replica, use the role `kyberware_edge` for the replica too:
   - **Helm:** set `externalPostgres.readConnectionString`.
   - **Helm with a Kubernetes Secret of your own:** add a third key, for example `postgres-edge-read-connection-string`. Write its name into `secrets.keys.postgresReadConnectionString`. Do not change a key that the pods use now, because the new role has no rights before step 5. An edge pod that starts earlier answers HTTP `503` for each short link that is not in a cache.
   - **Docker Compose:** set `ConnectionStrings__PostgresRead` of `kyberware-edge` in `deploy/docker-compose.override.yml`.
5. Apply the configuration:
   - **Helm:** run `helm upgrade` (step 3 and step 4 of [Upgrade a Helm Installation](#upgrade-a-helm-installation)). Within 10 minutes, run `kubectl logs job/kyberware-migrate | grep -E 'uses the role|WARNING: The role'`. The output must have the role of each service. If it has `WARNING`, do the steps of [Warnings of the Migration](#warnings-of-the-migration).
   - **Docker Compose:** do steps 2 to 4 of the procedure above.
6. **Verification:** Open `https://<your-domain>/readyz` and, if you have one, a short link. The edge node must show `database: Healthy`. Then run the `SELECT` statement above on your server. Each service must have its role. If the edge nodes read from a replica, run the statement on the replica too. The application `kyberware-edge-read` must have the role `kyberware_edge`.

**Bundled PostgreSQL of the Helm chart (only for an evaluation):**

1. In `my-values.yaml`, set `postgresql.auth.controlPassword` and `postgresql.auth.edgePassword`. Use two different new passwords of letters and digits.

   > **CAUTION — No Answer for Some Minutes:** With the bundled PostgreSQL, the migration job runs after the new pods start. Until it ends, the two services have no rights, and the API does not answer. Without Valkey, no short link answers either. With Valkey, only the short links that are not in its cache do not answer. Do step 2 when you have few visitors.
2. Run `helm upgrade` (step 3 and step 4 of [Upgrade a Helm Installation](#upgrade-a-helm-installation)). The PostgreSQL pod starts again and creates the two roles.
3. **Verification:** Open one of your short links. Then run `kubectl exec -it kyberware-postgresql-primary-0 -- psql -h 127.0.0.1 -U kyberware -d kyberware`, and the `SELECT` statement above. Each service must have its role.

#### Change a Password

> **CAUTION — Refused Connections:** When PostgreSQL has the new password, it refuses each new connection with the old one. Do the steps of a procedure immediately one after the other.

**A service, with the PostgreSQL of the Compose file:**

1. In `deploy/.env`, set `KYBERWARE_CONTROL_DB_PASSWORD` or `KYBERWARE_EDGE_DB_PASSWORD` to the new password.
2. Do steps 2 to 4 for Docker Compose in [Give Each Service a Role of Its Own](#give-each-service-a-role-of-its-own). In step 3, the migration sets the new password.
3. **Verification:** Do step 5 of the same procedure.

**The role `kyberware`, with the PostgreSQL of the Compose file:**

1. Run `docker compose exec -T postgres psql -U kyberware -d kyberware -c "ALTER ROLE kyberware PASSWORD '<new-password>'"`. Use letters and digits. PostgreSQL reads `POSTGRES_PASSWORD` only at its first start.
2. In `deploy/.env`, set `POSTGRES_PASSWORD` to the new password.
3. Run `docker compose up -d`. PostgreSQL starts again. For some seconds, the API and the short links that are not in a cache do not answer.
4. **Verification:** Run `docker compose ps -a`. The service `migrate` must show `Exited (0)`.

**A role on an external server:**

1. Set the new password in the configuration. Do steps 3 and 4 for an external PostgreSQL server in [Give Each Service a Role of Its Own](#give-each-service-a-role-of-its-own).
2. Run `ALTER ROLE kyberware_edge PASSWORD 'REPLACE_ME';` on the server. For a different role, use its name.
3. Apply the configuration (step 5 of the same procedure). With a Kubernetes Secret of your own, `helm upgrade` does not start new pods. Run `kubectl rollout restart deployment kyberware-edge kyberware-control` instead.
4. **Verification:** Do step 6 of the same procedure.

**A service, with the bundled PostgreSQL of the Helm chart:**

1. Run `kubectl get secret kyberware-postgresql --output=jsonpath='{.data.postgres-password}' | base64 --decode`. The output is the password of the superuser `postgres`.
2. In `my-values.yaml`, set the new password.

   > **CAUTION — Wrong Order:** The PostgreSQL pod does not change the password of a role that exists. If you do step 4 before step 3, the new pods cannot sign in, and the short links do not answer.
3. Run `kubectl exec -it kyberware-postgresql-primary-0 -- psql -h 127.0.0.1 -U postgres`, and then `ALTER ROLE kyberware_edge PASSWORD 'REPLACE_ME';`. For the control plane, use the role `kyberware_control`.
4. Run `helm upgrade`.
5. **Verification:** Do step 3 for the bundled PostgreSQL in [Give Each Service a Role of Its Own](#give-each-service-a-role-of-its-own).

#### Go Back to One Role for All Services

**With the PostgreSQL of the Compose file:**

1. Remove the four variables from `deploy/.env`.
2. Run `docker compose up -d`. The short links do not answer for some seconds. The two roles stay in PostgreSQL, but no service uses them.
3. **Verification:** Do step 5 for Docker Compose in [Give Each Service a Role of Its Own](#give-each-service-a-role-of-its-own). Each service must have the role `kyberware`.

**With an external server:**

1. Give the two services the connection string of the role `kyberware` again:
   - **Helm:** remove `externalPostgres.controlConnectionString` and `externalPostgres.edgeConnectionString`.
   - **Helm with a Kubernetes Secret of your own:** remove the two key names from `secrets.keys`.
   - **Docker Compose:** set the role `kyberware` and its password for both services in `deploy/docker-compose.override.yml`. Then remove the four variables from `deploy/.env`.
2. If the edge nodes read from a replica, set the role `kyberware` for the replica too. The migration does not give new rights to the role `kyberware_edge` anymore.
3. Run `helm upgrade` or `docker compose up -d`. With Docker Compose, the short links do not answer for some seconds.
4. **Verification:** Do step 6 for an external PostgreSQL server in [Give Each Service a Role of Its Own](#give-each-service-a-role-of-its-own). Each service must have the role `kyberware`.

#### Warnings of the Migration

A line with `WARNING: The role` names a right that a service does not need. The migration cannot take this right away, because the service has it through everybody (`PUBLIC`) or through a different role. Do these steps as an administrator of the PostgreSQL server:

1. If the line has an SQL statement, run it in the database of Kyberware.
2. If the line has no statement, find the source of the right:
   - Take the rights of `PUBLIC` away, for example with `REVOKE ALL ON ALL TABLES IN SCHEMA public FROM PUBLIC;`.
   - If the service is a member of a different role, end this membership, for example with `REVOKE pg_read_all_data FROM kyberware_edge;`.
3. **Verification:** Start the migration again with `docker compose run --rm migrate` or `helm upgrade`. Its output must not have `WARNING: The role`.

#### Objects of a Service

The migration ends with `because this belongs to the role` when a service owns a part of the database. A person who took control of the service can have made some of its objects. If you gave such an object to the role `kyberware`, its code could run with all rights. Therefore look at each object first. Do these steps in the database of Kyberware, as a superuser of the PostgreSQL server:

1. List everything that the role in the message owns. Do not omit the first statement. Without it, PostgreSQL can run code of the service with your rights.
   ```sql
   SET search_path = pg_catalog, pg_temp;
   SELECT object.type, object.identity
   FROM pg_shdepend, pg_identify_object(classid, objid, objsubid) AS object
   WHERE deptype = 'o' AND refobjid = 'kyberware_control'::regrole
     AND dbid IN (0, (SELECT oid FROM pg_database WHERE datname = current_database()));
   SELECT tablename, rulename FROM pg_rules WHERE schemaname = 'public';
   ```
2. If the message has the words `also owns other objects`, look at each object that it names. Also look at each rule in the second list: Kyberware has no rules. If Kyberware did not make an object, drop it, or give it to a role that no service uses. If Kyberware made it, change its owner, for example with `ALTER FUNCTION public.kyberware_uuidv7() OWNER TO kyberware;`.
3. Start the migration again with `docker compose run --rm migrate` or `helm upgrade`.
4. If the message now has a statement with `REASSIGN OWNED BY`, run this statement. The role then owns only objects of Kyberware. If your managed service has no superuser, first run `GRANT kyberware_control, kyberware TO CURRENT_USER;`.
5. **Verification:** Start the migration again. Its output must have the line `The control plane uses the role kyberware_control.` For the edge nodes, the line names `kyberware_edge`.

#### PgBouncer

- **Edge nodes:** PgBouncer can use `pool_mode = transaction`.
- **Control plane:** connect it directly to PostgreSQL, or use `pool_mode = session`. Its workers have locks that belong to a session. With `transaction`, two replicas can do the same work at the same time.
- **Database migration:** connect it directly to PostgreSQL.

### Supply and Refresh the GeoIP Database

Country rules and country statistics need a GeoIP database in the MaxMind format, a City or a Country edition. Rules and statistics for regions need a City edition. Kyberware does not include such a database. You can supply the file yourself, or the control plane downloads it and refreshes it every 7 days.

Each edge node looks at the file every 5 minutes, and loads a new file without a restart. If the new file is not correct, the edge node keeps its data. The edge node holds the file in memory. For a large City edition, increase its memory limit by two times the size of the file. The settings are `KYBERWARE_EDGE_MEMORY`, and `edge.resources.limits.memory` with Helm. When the memory is too small for a file, the edge node does not load it, and its log names these settings.

> **NOTICE — License of the Data:** You use the data under the license of its provider, for example the [GeoLite license](https://www.maxmind.com/en/geolite2/eula). This license asks you to name the source. An example is "This product includes GeoLite Data created by MaxMind, available from https://www.maxmind.com". It also asks you to delete an old database within 30 days after a newer one is available.

#### Supply the File Yourself

**Docker Compose:**

1. Put the file into the directory `deploy/geoip`. The user ID `1654` must be able to read it.
   - Docker makes this directory for the user `root`. If you use a different user, write `sudo` before your copy command.
   - To use a different directory, set `KYBERWARE_GEOIP_DIR` in `deploy/.env`.
2. In `deploy/.env`, set `KYBERWARE_GEOIP_PATH` to `/geoip/<file name>`.
3. Run `docker compose up -d`. The short links do not answer for some seconds.
4. **Verification:** Run `docker compose logs kyberware-edge`. The log of each edge node must have the line `Geographic database /geoip/<file name> loaded`.

**Helm:**

1. Put the file on a volume that all `edge` pods can mount. If the pods run on more than one node, its claim needs the access mode `ReadOnlyMany` or `ReadWriteMany`.
2. Set `edge.config.geoIp.existingClaim` to the name of the claim, and `edge.config.geoIp.path` to `/geoip/<file name>`.
3. Run `helm upgrade` ([Upgrade a Helm Installation](#upgrade-a-helm-installation)).
4. **Verification:** Read the log of each `edge` pod. It must have the line `Geographic database /geoip/<file name> loaded`.

If you have no such volume, omit `existingClaim`. Mount the file with `edge.extraVolumes` and `edge.extraVolumeMounts`, for example from a directory that each node has (`hostPath`).

#### Let the Control Plane Download the File

**Prerequisites:**

- A MaxMind account with a license key. The [GeoLite account](https://www.maxmind.com/en/geolite2/signup) is free.
- The control plane can open `443/TCP` connections to `download.maxmind.com` and to `*.r2.cloudflarestorage.com`, where MaxMind redirects each download. It does not use an HTTP proxy.
- For Helm: a storage class with the access mode `ReadWriteMany`, for example on NFS. The user ID `1654` must be able to write to its volumes.

**Docker Compose:**

1. In `deploy/.env`, set these variables:
   ```sh
   KYBERWARE_GEOIP_PATH=/var/lib/kyberware/geoip/geoip.mmdb
   KYBERWARE_GEOIP_UPDATE_ENABLED=true
   KYBERWARE_GEOIP_ACCOUNT_ID=<account ID>
   KYBERWARE_GEOIP_LICENSE_KEY=<license key>
   ```

   > **CAUTION — Stop of the Control Plane:** If one of these settings is absent or not valid, for example a relative path, `kyberware-control` does not start. The API, the CLI client, and the SDK routes then do not work until you correct the setting. This does not affect the short links.
2. Run `docker compose up -d`. The short links do not answer for some seconds.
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
2. Set `secrets.geoIpLicenseKey` to the license key. With a Kubernetes Secret of your own, put this value into that Secret, under the key `geoip-license-key`.

   > **CAUTION — Volume Without `ReadWriteMany`:** The volume claim then stays `Pending`, the new pods do not start, and `helm upgrade` ends with an error. The old pods continue. To go back, set `geoIpUpdate.enabled` to `false`, and run `helm upgrade` again. Then supply the file yourself.
3. Run `helm upgrade` ([Upgrade a Helm Installation](#upgrade-a-helm-installation)).
4. **Verification:** Run `kubectl get pvc`. The claim that ends with `-geoip` must show `Bound`. After 6 minutes, the log of each `edge` pod must have the line `Geographic database /geoip/geoip.mmdb loaded`.

#### Change the Source

1. Set these values:

   | You want | Docker Compose | Helm |
   |---|---|---|
   | The City edition | Write `GeoLite2-City` in `KYBERWARE_GEOIP_DOWNLOAD_URL` and `KYBERWARE_GEOIP_CHECKSUM_URL`. | Write it in `geoIpUpdate.downloadUrl` and `geoIpUpdate.checksumUrl`. |
   | A mirror in your own network | Set the two URLs, and `KYBERWARE_GEOIP_ALLOW_PRIVATE_SOURCE=true`. | Set the two URLs, and `geoIpUpdate.allowPrivateSource` to `true`. |

   If the mirror has no file with the SHA-256, set an empty checksum URL.
2. Run `docker compose up -d` or `helm upgrade`. The control plane downloads the new file when it starts.
3. **Verification:** After 6 minutes, read the log of the edge nodes. The last line with `Geographic database` must name your edition, for example `GeoLite2-City`.

#### Switch the Refresh Off

**Docker Compose:** The license of the data also applies to the last file. Thus delete it, or supply new files yourself.

1. In `deploy/.env`, set `KYBERWARE_GEOIP_UPDATE_ENABLED=false` and an empty `KYBERWARE_GEOIP_PATH`. If the path is not empty, the edge nodes continue to use the last file.
2. Run `docker compose up -d`. The short links do not answer for some seconds.
3. Run `docker compose exec kyberware-control rm /var/lib/kyberware/geoip/geoip.mmdb`.
4. **Verification:** Run `docker compose exec kyberware-control ls /var/lib/kyberware/geoip/geoip.mmdb`. The answer must be `No such file or directory`.

**Helm:**

1. Set `geoIpUpdate.enabled` to `false`.
2. Run `helm upgrade` ([Upgrade a Helm Installation](#upgrade-a-helm-installation)). Helm deletes the volume claim of the chart, and the file with it.
3. **Verification:** Run `kubectl get pvc`. The list must not have a claim that ends with `-geoip`.

### Metrics

Both services have metrics, but they do not publish them by default. Select one output.

**OpenTelemetry collector:**

1. Set `KYBERWARE_OTLP_ENDPOINT` in `deploy/.env`. With Helm, set `config.telemetry.otlpEndpoint`, and add the collector to `networkPolicy.edge.extraEgress`.
2. Run `docker compose up -d` or `helm upgrade`. With Docker Compose, the short links do not answer for some seconds.
3. **Verification:** Your collector must get metrics from the services `kyberware-edge` and `kyberware-control`.

**Prometheus with Docker Compose:**

1. In `deploy/docker-compose.override.yml`, set `Kyberware__Telemetry__ExposePrometheusMetrics` to `"true"` in the `environment` of both services.

   > **CAUTION — Open Metrics:** Everybody in the Docker network can read `/metrics`. To prevent this, also set `Kyberware__Telemetry__PrometheusScrapeToken` for both services.
2. Run `docker compose up -d`. The short links do not answer for some seconds.
3. Add your Prometheus server to the Docker network `kyberware_kyberware`, because Caddy does not forward `/metrics`. Its targets are port `8080` of `kyberware-edge` and port `8081` of `kyberware-control`. The name `kyberware-edge` has one address for each edge node.
4. **Verification:** Prometheus must show each edge node and the control plane with the state `UP`.

**Prometheus with Helm:**

1. Install the Prometheus Operator.
2. Set `serviceMonitor.enabled` to `true`, and `secrets.metricsScrapeToken` to a random value. With a Kubernetes Secret of your own, put this value into that Secret, under the key `metrics-scrape-token`.
3. If your Prometheus selects ServiceMonitors by a label, set `serviceMonitor.labels`. For kube-prometheus-stack, this is `release: <name of its Helm release>` by default.
4. If Prometheus is not in the namespace `monitoring`, set `networkPolicy.monitoring.namespaceSelector`.
5. Run `helm upgrade` ([Upgrade a Helm Installation](#upgrade-a-helm-installation)).
6. **Verification:** Prometheus must show each `edge` and `control` pod with the state `UP`.

**Metrics for your alerts:** A new release can change the names of the metrics and their labels. [CHANGELOG.md](CHANGELOG.md) names each change.

| Metric | What it shows |
|---|---|
| `kyberware_click_events_dropped_total` | The click events that an edge node lost. The label `reason` is `channel_full`, `write_failed`, or `stopping`. The metric does not count the events in the memory of a process that stops abnormally. |
| `kyberware_geoip_available` | The value is `0` when an edge node has no GeoIP database. |
| `kyberware_geoip_build_timestamp_seconds` | The time at which the provider built the GeoIP database. An alert rule for an old database is `time() - kyberware_geoip_build_timestamp_seconds > 30 * 86400`. |
| `kyberware_edge_domain_verification_failures` | The registered domains whose association file an edge node could not make at its last try. Without this file, a short link of the domain opens the website and not the app. |
| `kyberware_worker_runs_total` with `outcome="failed"` | The background jobs that failed. The refresh of the GeoIP database has the label `job="kyberware.worker.geoip-update"`. In Prometheus, this label is `exported_job`, because Prometheus uses `job` for its own target. |
| `kyberware_attribution_rejected_total` with `outcome="network_rate_limited"` | The requests of SDKs that one of the last three limits in [Rate Limits](#rate-limits) refused. It also counts the requests of a network that named too many unknown slugs. The statistics then do not have the direct opens of this network, and no other metric shows this. |

### Rate Limits

A client that exceeds a limit gets HTTP `429`. A **network** is a `/24` range of IPv4 or a `/48` range of IPv6.

| Kyberware counts | Default | Setting |
|---|---|---|
| **Edge nodes** | | |
| Visits, for each network | 600 per minute | `Kyberware:RateLimits:Edge:Resolve:PermitsPerWindow` |
| Visits of slugs that do not exist, for each address and domain | 40 at once, and then 20 per minute | `Kyberware:RateLimits:Edge:NotFound` |
| Visits of slugs that do not exist, for each network and domain | 200 at once, and then 100 per minute | 5 times the two values above |
| QR codes, for each address | 30 per minute | `Kyberware:RateLimits:Edge:Qr` |
| **Management API** | | |
| New short links, for each API key | 60 per minute, but 10 per minute in the first 7 days of a tenant | `Kyberware:RateLimits:LinkCreatePerMinute`, `Kyberware:RateLimits:NewTenantLinkCreatePerMinute` |
| Requests that read, for each API key | 600 per minute | `Kyberware:RateLimits:ReadPerMinute` |
| Other changes, for each API key | 120 per minute | `Kyberware:RateLimits:WritePerMinute` |
| Bulk imports at the same time, for each tenant | 2 | `Kyberware:RateLimits:BulkConcurrentBatches` |
| Statistics streams at the same time, for each tenant | 10 | None |
| Statistics reports at the same time, for each tenant | 4. At most 2 of them are counts of its streams. | None |
| Statistics reports at the same time, for each replica | 12 | None |
| Statistics exports at the same time | 1 for each tenant, and 2 for each replica | None |
| Exports of a tenant (`GET /api/v1/exports/tenant`) at the same time | 1 for each tenant, and 8 for each replica | None |
| Checks of an API key or an SDK key, for each network and key | 10 at once, and then 10 per minute | `Kyberware:RateLimits:AuthAttemptBurst`, `Kyberware:RateLimits:AuthAttemptsPerMinute` |
| Checks of all keys together, for each network | 60 at once, and then 60 per minute | 6 times the two values above |
| Checks of keys at the same time, for all networks together | One for each processor, but at least 2 and at most 8 | None |
| Abuse reports, for each address | 5 per hour | `Kyberware:Abuse:ReportsPerHourPerIp` |
| **SDK routes and claim codes, for each tenant** | | |
| `/v1/resolve`, for each `install_id` | 5 per hour | See below |
| `/v1/events`, for each `install_id` | 120 events at once, and then 60 events per minute | See below |
| `/v1/resolve-link`, for each `install_id` | 60 at once, and then 30 per minute | See below |
| `/v1/resolve-link` without an `install_id`, for each network | 30 per minute | See below |
| `/v1/login-hints`, for each network | 60 per minute | See below |
| Wrong claim codes, for each network | 10 per minute | See below |
| New claim codes (`POST /api/v1/claim-codes`) | 60 per minute | See below |
| `/v1/resolve`, for each network | 600 per minute | `KYBERWARE_RESOLVE_PER_NETWORK_PER_MINUTE` |
| `/v1/resolve-link`, for each network | 600 per minute | `KYBERWARE_LINK_RESOLVE_PER_NETWORK_PER_MINUTE` |
| `/v1/events`, for each network | 6,000 events per minute | `KYBERWARE_EVENTS_PER_NETWORK_PER_MINUTE` |

- **"See below":** The setting is in the section `Kyberware:RateLimits` of the control plane. [AttributionOptions.cs](src/Kyberware.Control/Features/Attribution/AttributionOptions.cs) has its name. A new release can change these names.
- **The last three limits:** With Helm, they are in `control.config.rateLimits`. All clients of a tenant without a public address share 20 times each of these limits (see "Proxy" below). The value `0` switches a limit off for all clients. Without the limit of `/v1/resolve-link`, each person who has an SDK key can test any number of slugs.
- **Slugs that do not exist, on the edge nodes:**
  - Above the limit, the address gets HTTP `429` one time. Then it gets HTTP `404` for each short link of this domain for 15 minutes, also for a short link that exists. With IPv6, an address is a `/64` range.
  - Above the limit of a network, the same applies to all its addresses, also to an address that did not open such a slug. One address alone cannot get there, because its own limit is lower.
  - A browser marks its requests for images and for other parts of a web page (`Sec-Fetch-Dest`). It also marks a request that it sends before a person opens the link (`Sec-Purpose`). All these requests have a limit of their own. Above it, a person can still open the short links.
  - A script can open a short link without a click on its page. A browser then sends `Sec-Fetch-Site` without `Sec-Fetch-User`. These requests also have a limit of their own. Above it, a page that redirects with a script gets HTTP `404`, but a person can still click on the short links.
  - This protection needs HTTPS and a current browser. Without these headers, and after a click on such a page, a request counts for the person.
- **Checks of a key:** After a check, the control plane keeps a correct key in memory for 60 seconds, and does not check it again during this time (`Kyberware:Identity:CredentialCacheSeconds`). Requests with the same key that arrive during a check wait for its result. When the key is correct, they do not count. Above the limit, nobody checks the key, and the request gets HTTP `429`, also with a correct key. The SDKs keep their events then, and send them later.
- **Checks of keys at the same time:** Each check needs about 19 MiB of memory and one processor. When a replica makes its largest number of checks, the next 100 wait for up to 3 seconds. Requests with the same key wait together as one check. A request whose check does not get its turn receives HTTP `429` with `Retry-After: 10`, also with a correct key. A correct key in memory needs no check, so its requests do not wait.
- **Reports at the same time:** A report counts for its tenant until the client has the complete answer. A request above the limit waits up to 10 seconds. At most 16 requests of a tenant can wait. Each other request gets HTTP `429`, and `Retry-After` says when the client can send it again. A stream waits for each count as long as necessary, and it does not end. If `Maximum Pool Size` in `ConnectionStrings:Postgres` is less than 14, a replica permits two reports fewer than this number, but at least one. Thus the background jobs always find a database connection.
- **Exports at the same time:** An export keeps its place until the client has the complete file. The next export of the same tenant gets HTTP `429` at once. When other tenants use all places of the replica, a request waits up to 30 seconds. Then it also gets HTTP `429`. `Retry-After` says when the client can send it again. If `Kyberware:Persistence:MaxPoolSize` is less than 32, a replica permits one export of a tenant for each 4 connections, but at least one.
- **End of an export:** The control plane closes the connection in the cases below. The client then gets an error and not a complete file. Correct the cause, and start the export again.
  - The client is too slow. After the first 30 seconds, it must take at least 64 KiB per second on average. The time of the database queries does not count.
  - A statistics export takes longer than 15 minutes, or an export of a tenant takes longer than 30 minutes.
  - The key is revoked or expired, the token of a person is expired, or the tenant is not active. The control plane checks this at least every 30 seconds.
  - An error occurs, for example when the connection to the database breaks.
- **Unknown slugs, on the SDK routes:** A slug on one of your domains is unknown when no short link has it. It is also unknown when its short link is switched off, has not started, has ended, or is in quarantine. A network can name 20 different ones in one minute, in calls of `/v1/resolve-link` and `/v1/login-hints` and in `link_open` events together. This is one slug for each 30 calls that the limit of `/v1/resolve-link` permits. All clients of a tenant without a public address share 20 times this number, that is 400. The same slug counts one time, also when many people open the same ended short link. After these slugs, and until the minute is over:
  - Each call of `/v1/resolve-link` gets HTTP `429`, and so does each call of `/v1/login-hints` that needs its `url`.
  - `/v1/events` stores each `link_open` as usual, but makes no `direct_open` attribution from it. The statistics count a direct open only by its attribution, so they do not have these opens.
- **Large requests of the SDKs:** A request with many events can have a body of up to 1 MiB. For the limit of a network, it counts as at least one event for each 10 KiB. A replica takes at most 32 requests with a body of more than 128 KiB at the same time, because they need much memory. From one network, it takes at most 4 of them. From all clients of a tenant without a public address together, it takes at most 8. The next ones get HTTP `429`, and the SDKs send them again some seconds later. A normal request is much smaller.
- **Proxy:** The services must see the public address of each client. Configure the forwarded headers of each proxy in front of them. Without these headers, all clients share the network of the proxy. On the SDK routes, all clients of a tenant without a public address share their limits, because a private address says nothing about the client. They share 20 times the last three limits, 20 times the unknown slugs, and 8 places for large requests. For each other limit of these routes, they count as one network. Thus one client can cause HTTP `429` for all others, and only their public addresses prevent this. The control plane writes one warning into its log when such a request arrives ([Messages in a Log](#messages-in-a-log)). With Helm, `edge.config.network.forwardLimit` is the number of these proxies, and the Ingress controller is one of them.
- **Your own server that relays the calls of the SDKs:** All its users share the limits of one network. If the server has a private address, they share 20 times the last three limits. Raise these three limits together. The limit for the checks of a key can stay: every 60 seconds, each replica checks the SDK key again, and one check is enough for all users. But each request with a revoked SDK key needs a check. If many users still have a version of your app with such a key, also raise `Kyberware:RateLimits:AuthAttemptBurst` and `Kyberware:RateLimits:AuthAttemptsPerMinute`.
- **Replicas:** With Valkey, all replicas count together. Without Valkey, each replica counts for itself. The limits of bulk imports, of statistics streams, of reports and exports, of large requests, and of checks at the same time always apply to each replica.

### Webhook Signing Keys

The header `Kyberware-Signature` of each webhook delivery has two signatures. A receiver must check one of them:

| Part | Algorithm and key | Signed bytes |
|---|---|---|
| `v1` | HMAC-SHA-256 with the signing secret of the webhook. Decode the secret from base64 first. | `<t>.<body>` |
| `v2` | Ed25519. The public key is in `https://<your-domain>/.well-known/jwks.json`. | `<t>.<webhook ID>.<body>` |

- **`<t>`:** The value of the part `t`. Refuse a delivery with a `t` that is more than 5 minutes old.
- **`<webhook ID>`:** The `id` in the answer to `POST /api/v1/webhooks`, in the same form: lower case, with hyphens. For a webhook that you already have, `kyberware webhooks list --json` shows it.
- **`<body>`:** The bytes of the body as they arrive. Do not parse and write the JSON first.

> **WARNING — Forged Events:** All tenants of an installation share the key of `v2`. Only the webhook ID says that a delivery is for you. Store the ID when you create the webhook, and use the stored one for the check. Never take an ID from the request. This includes `subscription_id` of a test event.

For example, `v2` of a delivery signs these bytes:

```text
1767225600.0193a7c2-9f53-7d84-bf61-3a7c2d5e8f17.{"event":"link.created","id":"…","occurred_at":"…","data":{…}}
```

This Python function checks `v2`. It needs the package `cryptography`:

```python
import base64, time
from cryptography.exceptions import InvalidSignature
from cryptography.hazmat.primitives.asymmetric.ed25519 import Ed25519PublicKey

def is_from_kyberware(header: str, body: bytes, webhook_id: str, jwks: dict) -> bool:
    parts = dict(part.strip().split("=", 1) for part in header.split(",") if "=" in part)
    key = next((key for key in jwks["keys"] if key["kid"] == parts.get("kid") and key["alg"] == "Ed25519"), None)
    try:
        if key is None or abs(time.time() - int(parts["t"])) > 300:
            return False
        public = Ed25519PublicKey.from_public_bytes(base64.urlsafe_b64decode(key["x"] + "="))
        public.verify(base64.b64decode(parts["v2"]), f"{parts['t']}.{webhook_id}.".encode() + body)
        return True
    except (InvalidSignature, KeyError, ValueError):
        return False
```

The control plane replaces the key of `v2` every 90 days. The new key is in the document one day before it signs. The old key stays in the document for 7 days after its last signature. To change these periods, set `KYBERWARE_KEY_ROTATION_DAYS` and `KYBERWARE_KEY_OVERLAP_DAYS` in `deploy/.env`, or `control.config.keyRotationDays` and `control.config.keyOverlapDays` in the Helm values.

To stop the rotation, set `Kyberware__Workers__KeyRotation__Enabled` to `"false"` for `kyberware-control` ([Change a Setting](#change-a-setting)). Do this before a new key is in the document, because such a key still replaces the old one.

**Rules for a receiver:**

- **Key:** Select the key by the `kid` of the header. If your copy of the document does not have this `kid`, read the document again. Do not store one public key permanently.
- **Other parts and keys:** A later release can add a part to the header, for example a version or the identifier of a key. It can also add keys with a different `kty`, `alg`, or `crv` to the document. Ignore each part and each key that you do not know. Check the signature with the ones that you know.
- **Repeated events:** The `id` in the payload identifies the event. It is the same for each attempt and for each webhook that gets this event. Ignore an event if your endpoint already has its `id`.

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
| `Kyberware__Crypto__Keys__0__NotBefore` | The start of the key, for example `"2027-01-15T12:00:00Z"`. |
| `Kyberware__Crypto__Keys__0__NotAfter` | The end of the key, in the same format. The key signs until this time, and it stays in the document for 7 days more. |
| `Kyberware__Crypto__Keys__0__IsCurrent` | `true` for the key that signs, when you have more than one key. Give this value to one key only. |

- **Quotation marks:** In `docker-compose.override.yml`, write a time in quotation marks. Without them, Docker Compose changes the time, and the control plane does not start.
- **More than one control plane pod:** Set `NotBefore` to a time after the rollout. Each pod then publishes the key before a pod signs with it.

#### Replace Your Own Key

1. Add the new key with a free index (`Keys__1`), a new `Kid`, and a variable of its own in `deploy/.env`. With more than one control plane pod, also set its `NotBefore`.
2. Set `IsCurrent` of the new key to `true`, and remove `IsCurrent` from the old key.
3. Run `docker compose up -d` or `helm upgrade`.
4. Seven days after the new key starts to sign, remove the variables of the old key.
5. Do step 3 again. The old key stays in the document until you do this.
6. **Verification:** Open `https://<your-domain>/.well-known/jwks.json`. The document must have the `Kid` of the new key, but not the `Kid` of the old key.

#### Go Back to the Rotation

1. Make sure that `Kyberware__Workers__KeyRotation__Enabled` is not `"false"`.
2. Set `NotAfter` of your key to a time at least two days later.
3. Run `docker compose up -d` or `helm upgrade`. Before the end of your key, the control plane publishes a new key, which signs after it.

   > **CAUTION — Key Without an End:** If you remove a key without `NotAfter`, the first key of Kyberware signs again until the next replacement. This key comes from `KYBERWARE_MASTER_SECRET`, and it signs again also when it leaked before. With more than one control plane pod, receivers can refuse deliveries during the rollout. Do not omit steps 2 and 3.
4. Seven days after the end of your key, remove its variables, and do step 3 again.
5. **Verification:** Open `https://<your-domain>/.well-known/jwks.json`. The document must have a `kid` that starts with `whk-`, but not the `Kid` of your key.

#### If a Signing Key Leaks

1. Set your own key without `NotBefore` (steps 1 and 2 of [Use Your Own Key](#use-your-own-key)). If your own key leaked, write the new key in its place. Do not keep the leaked key for 7 days.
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
| Secrets and passwords | `deploy/.env` | Necessary |
| Your own settings for a service | `deploy/docker-compose.override.yml`, if you made this file. Docker Compose reads it together with `docker-compose.yml`. | Necessary |
| Your own changes of the proxy | `deploy/Caddyfile`, if you changed this file | Necessary |
| TLS certificates and the local certificate authority | The volumes `caddy_data` and `caddy_config` | Optional, because Caddy can get new certificates |
| GeoIP database | The volume `geoip_data`, or your own directory `deploy/geoip` | Not necessary, because you can download it again |
| Cache entries, rate limit counters, and used tokens | Valkey, only in memory | Not necessary |

If you use an external PostgreSQL server, with Helm or with Docker Compose, back up this server with your own tools. The procedure below copies only the PostgreSQL of the Compose file. With Helm, also keep `my-values.yaml` and the two secrets of the installation in safe storage.

A part of the stored data works only with the two secrets of the installation:

| Secret | Kyberware uses it for |
|---|---|
| `KYBERWARE_MASTER_SECRET`, with Helm `master_secret` | The order of new slugs, the token key, and the first webhook signing key. It also encrypts the webhook secrets and the later webhook signing keys. |
| `KYBERWARE_EDGE_SECRET`, with Helm `edge_secret` | The click identifiers, the hashes of IP addresses, and the claim codes. |

If you lose or change a secret, Kyberware cannot use the stored data in its row anymore.

### Back Up the Database and the Secrets

This procedure is for the PostgreSQL of the Compose file. If Docker Compose uses an external PostgreSQL server, copy only the other files of step 2, and back up the server with your own tools.

**Prerequisites:** the stack runs, and you have a shell on the server in the `deploy` directory.

1. Run `docker compose exec -T postgres pg_dump -U kyberware -Fc kyberware > kyberware.dump`.

   > **WARNING — Exposed Secrets:** A person who has a copy of `.env` or `docker-compose.override.yml` can forge tokens and webhook signatures. The dump has the data of all tenants. Keep each copy in encrypted storage with restricted access.
2. Copy `kyberware.dump` and `.env` to safe storage outside of the server. If you have a `docker-compose.override.yml` or a changed `Caddyfile`, copy it too. Keep the backup from before until step 3 passes.
3. **Verification:** Do these two checks:
   - Run `docker compose exec -T postgres pg_restore --list < kyberware.dump`. The list must have `TABLE DATA public links`.
   - Run `cat kyberware.dump | docker compose exec -T postgres pg_restore --file=/dev/null`. This command reads the complete file, and it must end without an error.

Then delete `kyberware.dump` on the server.

### Restore the Database

This procedure is for the PostgreSQL of the Compose file. For an external PostgreSQL server, see the end of this section.

**Prerequisites:**

- A new server that meets the [Prerequisites](#prerequisites) of Option A. The DNS record of your domain points to this server.
- The `deploy` directory of the same release. Run all commands in this directory.
- `kyberware.dump` and `.env` from the same backup, and the other files of this backup.

1. Copy `.env` from the backup to `deploy/.env`. Copy all other files of the backup to `deploy` too.
2. Start only PostgreSQL: `docker compose up -d --wait postgres`.

   > **WARNING — Data Loss:** With `--clean`, `pg_restore` deletes the objects that the database already has. Restore only into a new installation.
3. Restore the dump: `docker compose exec -T postgres pg_restore -U kyberware -d kyberware --clean --if-exists --no-owner --no-privileges < kyberware.dump`.
   - On a slow server, step 2 can end before the first start of PostgreSQL is complete. If step 3 then ends with a connection error, wait some seconds and do step 3 again.
   - If you made PostgreSQL roles of your own, for example for [ClickHouse](docs/clickhouse-sync.md), create them again, and give them their rights.
4. Set the storage parameter of the `links` table, if a different tool than `pg_dump` made the dump: `docker compose exec -T postgres psql -U kyberware -d kyberware -c "ALTER TABLE links SET (autovacuum_vacuum_scale_factor = 0.02);"`. A dump from `pg_dump` has this parameter.
5. Start the stack: `docker compose up -d`. The service `migrate` gives the two services their rights again.
6. **Verification:** Do these two checks:
   - Open `https://<your-domain>/healthz`. The response must be HTTP `200`.
   - Run `kyberware links list`. The list must show the short links from the backup.

The backup also has the personal data that you erased later. Thus do each [erasure](#erase-the-data-of-an-app-installation) again that is newer than the backup.

**External PostgreSQL server (Docker Compose or Helm):**

1. Restore the backup into an empty database on your PostgreSQL server, with your own tools. All tables must belong to the role `kyberware`.
2. Run the SQL statement of step 4 above in this database.
3. Start the release of the backup with the settings and the two secrets of the backup. The migration gives the two services their rights again.
   - **Docker Compose:** do step 1 above, and then run `docker compose up -d`.
   - **Helm:** run `helm install` or `helm upgrade` with the values file of the backup.
4. **Verification:** Do step 6 above.

---

## Upgrade and Way Back

Only the newest release gets security fixes ([SECURITY.md](SECURITY.md)). Thus upgrade soon after each new release.

### Upgrade

This procedure is for Docker Compose.

> **CAUTION — Changed Settings:** A release can have new names or new default values for settings. Before you start, read the section of the new release in [CHANGELOG.md](CHANGELOG.md). It starts with the steps that are necessary for this release. If you skip a release, also do the steps in the sections of the releases between.

1. If you changed `deploy/docker-compose.yml`, move your changes to `deploy/docker-compose.override.yml`. Step 3 replaces the first file, and you lose each change that you do not move.
   - Put each change below the name of its service. A shared part of the file, for example `x-postgres-connection`, has no effect in `docker-compose.override.yml`.
   - If you use an external PostgreSQL server, set `ConnectionStrings__Postgres` in the `environment` of `kyberware-edge`, `kyberware-control`, and `migrate`.
   - If you have more Compose files of your own, for example `docker-compose.clickhouse.yml`, move their content too. A command without `-f` reads only `docker-compose.yml` and `docker-compose.override.yml`.
2. Back up the database and the secrets ([Back Up the Database and the Secrets](#back-up-the-database-and-the-secrets)). For an external PostgreSQL server, use your own tools. If you have a `docker-compose.override.yml`, the backup must have it too. Without it, a restored installation uses the default values. For example, it deletes the click events that are older than 30 days.
3. Replace `deploy/docker-compose.yml` with the file from the Git tag of the new release (`v<release>`). An old file does not give new variables of `.env` to the services. In the clone from [Option A](#option-a-single-server-docker-compose), run these commands in the `deploy` directory:
   ```sh
   git fetch --depth 1 origin tag v<release>
   git checkout v<release> -- docker-compose.yml
   ```
4. In `deploy/.env`, set `KYBERWARE_VERSION` to the new release. If you have a `docker-compose.override.yml`, run `docker compose config`. Make sure that the output has your changes. It also has your secrets, so do not share it.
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
2. In every values file that has them, set `image.edge.tag` and `image.control.tag` to the new release, or to `""`. An empty tag selects the release of the chart. The file `values-production.yaml` has both tags.

   > **WARNING — Key Loss:** With a different `master_secret` or `edge_secret`, Kyberware cannot use its stored webhook secrets, webhook signing keys, click identifiers, and claim codes anymore. Use the two secrets from the installation.
3. Set the shell variables `master_secret` and `edge_secret` to the two values from your safe storage. If your values file sets `secrets.existingSecret`, omit this step and the two `--set` options of step 4.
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
   - The migration job changes the database before the new pods start. With `--wait`, the command ends when the new pods are ready. If one operation takes longer than `--timeout`, it ends with an error.
   - The chart can warn that `secrets.bootstrapOwnerKey` is empty. Ignore this warning, because the control plane uses this key only for a database without a tenant.
5. **Verification:** Do these checks:
   - Run `kubectl get pods --output=custom-columns="NAME:.metadata.name,IMAGE:.spec.containers[*].image"` in the same namespace. The image tag of each `edge` and `control` pod must be the new release. A pod that still stops can show the old release for up to one minute.
   - Open `https://<your-domain>/healthz`. The response must be HTTP `200`.
   - Install the CLI client of the new release ([docs/cli.md](docs/cli.md#upgrade)). A CLI client of a different release can stop with the message `This CLI client is too old for this server.`
   - Run `kyberware links list`. The list must show your short links.

### Go Back to the Previous Release

> **CAUTION — New Database:** An old release works with a new database only if the section of the new release in [CHANGELOG.md](CHANGELOG.md) says so. `1.0.0-a2` works with the database of `1.0.0-a3`, and `1.0.0-a3` works with the database of `1.0.0-b1`. If an old release does not work with the new database, use the backup from before the upgrade ([Restore the Database](#restore-the-database)). You then lose the data that is newer than this backup.

The same section says what the old release does differently, and which steps you must do before you go back. Do these steps first.

**Docker Compose:**

1. Wait until no backup (`pg_dump`) runs. The migration waits for it, and the short links do not answer during this time. The service `migrate` of `1.0.0-a1` and `1.0.0-a2` waits only 30 seconds, and then ends with an error. The short links then do not answer until you run `docker compose up -d` again after the backup.
2. Replace `deploy/docker-compose.yml` with the file from the Git tag of the previous release, as in step 3 of [Upgrade](#upgrade). Keep your `docker-compose.override.yml`.
3. In `deploy/.env`, set `KYBERWARE_VERSION` to the previous release.
4. Run `docker compose pull`, and then `docker compose up -d`.
5. **Verification:** Do the last step of [Upgrade](#upgrade) with the previous release. Use the CLI client of the previous release.

**Helm:**

1. Run `helm history kyberware` in the namespace of the installation. Find the last revision that has the previous release in the column `APP VERSION` and the status `superseded`.
2. Run `helm rollback kyberware <revision> --wait --timeout 20m`. The migration job does not run.
3. **Verification:** Do the last step of [Upgrade a Helm Installation](#upgrade-a-helm-installation) with the previous release. Use the CLI client of the previous release.

---

## Troubleshooting

First find the service that does not work, and read its log ([Check the State](#check-the-state)). Then look for its message in [Messages in a Log](#messages-in-a-log).

### Symptoms

| Symptom | Cause | Remedy |
|---|---|---|
| The bootstrap owner key does not sign in after a new installation. | The database is not ready, or the control plane does not accept the key. | [The Bootstrap Owner Key Does Not Sign In](#the-bootstrap-owner-key-does-not-sign-in) |
| `docker compose up -d` ends with an error, `migrate` shows `Exited (1)`, and the short links do not answer. | The log of `migrate` has the reason. Often a backup or an open transaction locks a table that the migration changes. | End the backup or the transaction, and then run `docker compose up -d` again. |
| `docker compose up -d` ends with `dependency failed to start`, and `caddy` shows `Created`. | A service needed too long for its start, for example on a slow server. | Wait until `docker compose ps -a` shows `healthy` for the edge nodes and the control plane, and then run `docker compose up -d` again. If a service does not become healthy, read its log. |
| No domain answers, and `docker compose ps -a` shows that `caddy` starts again and again. | `deploy/Caddyfile` has a mistake. | Do steps 3 and 4 for Docker Compose in [Add a Custom Domain](#add-a-custom-domain). Step 3 names the mistake. |
| The API and the short links that are not in a cache return HTTP `503`. `/readyz` shows `database: Degraded`. | PostgreSQL does not answer, or the role of the edge nodes has no rights. | Run `docker compose logs postgres`, and then `docker compose up -d postgres`. If the log of the edge nodes has `permission denied`, see the next table. |
| Country rules do not match, and `/readyz` shows `resolve: Degraded`. | An edge node has no GeoIP database at `KYBERWARE_GEOIP_PATH`. | Look for `Geographic database` in the log of the edge nodes. If the control plane downloads the file, look for `geoip-update` in its log. |
| All short links of a domain return HTTP `404`, but only for some visitors. | Their address, or the addresses of their network together, opened too many slugs that do not exist ([Rate Limits](#rate-limits)). | Wait 15 minutes. If this occurs frequently, make sure that the edge nodes see the real address of each visitor. |
| The consent form of the interstitial (`POST /_dl/consent`) fails. | Valkey does not answer. | Run `docker compose logs valkey`, and then `docker compose up -d valkey`. |
| Universal Links or App Links do not open the app. | Apple and Google do not trust the certificate, for example with `KYBERWARE_TLS=internal`. | Set `KYBERWARE_TLS` to your e-mail address, and use a public custom domain. Then run `kyberware domains verify <domain>`. |
| SDK requests return HTTP `429`. | All clients share the network of a proxy or of your own server, or the control plane sees no public address. | See the points "Proxy" and "Your own server" of [Rate Limits](#rate-limits). |
| The server says `The host does not resolve, or not all of its addresses are public`, but the host has a DNS record. | The DNS server of the control plane gives an internal address for this host, or it does not know the host. | Look for `is not a permitted destination` in the log of the control plane. This line has the reason and the addresses. Then correct the DNS record. |
| Visitors with IPv6 share one limit, or their country is not known, with Docker Compose. | The domain has an AAAA record, but the network of the Compose file has only IPv4. The services see the address of the Docker gateway. | Remove the AAAA record of the domain. |
| `kyberware domains verify localhost` fails. | `localhost` is an internal name. | No action is necessary on your own computer. |
| `kyberware links qr <link>` fails with the Quick Start. | This stack serves the edge node over HTTP on port `8080`. | Add `--edge-url http://localhost:8080`. |

### Messages in a Log

| Service | Message | Remedy |
|---|---|---|
| Edge node, control plane | `has a new name since 1.0.0-b1` | A setting has its old name, and its value is not the default. Give the new name in the message the same value. Then you can remove the old name. |
| Edge node, control plane | `Kyberware:Crypto:Keys` | A variable of your own signing key is not correct, and the message names it ([Correct Your Own Signing Key](#correct-your-own-signing-key)). |
| Edge node | `has memory for` | The GeoIP database is too large for the memory of the edge node. Increase `KYBERWARE_EDGE_MEMORY`, or `edge.resources.limits.memory` with Helm, by two times the size of the file. |
| Edge node | `permission denied for table links` | Run `docker compose run --rm migrate` or `helm upgrade`. The migration gives the role of the edge nodes its rights. |
| `migrate` | `ConnectionStrings__PostgresControl` or `ConnectionStrings__PostgresEdge` | A role has no name or no password, its password is wrong, or it does not exist on an external server. Set the name and the password of both roles in `deploy/.env` ([Database Roles](#database-roles)). |
| `migrate` | `password authentication failed for user "kyberware"` | `POSTGRES_PASSWORD` is not the password in PostgreSQL ([Change a Password](#change-a-password)). |
| `migrate` | `WARNING: The role` | [Warnings of the Migration](#warnings-of-the-migration) |
| Control plane | `could not check a key in time` | Too many different keys needed a check at the same time ([Rate Limits](#rate-limits)). If this occurs without an attack, give the control plane more processors or more replicas. |
| `migrate` | `because this belongs to the role` | [Objects of a Service](#objects-of-a-service) |
| Control plane | `Kyberware:Workers:GeoIpUpdate` | A setting of the GeoIP refresh is absent or not valid. The text after it names the setting: `DatabasePath` is `KYBERWARE_GEOIP_PATH`. Correct it, and then run `docker compose up -d` or `helm upgrade`. |
| Control plane | `came from an address that is not public` (event ID 5304) | All clients of a tenant without a public address share 20 times the limits of one network, so one client can cause HTTP `429` for all others. If a proxy is in front of the control plane, configure its forwarded headers ("Proxy" in [Rate Limits](#rate-limits)). For your own server in a private network, see "Your own server" there. With the Quick Start, this message is normal. |
| Control plane | `answered 401` | The account ID or the license key of the GeoIP source is wrong. |
| Control plane | `cannot write to` | The path of the GeoIP database is not in the volume `geoip_data`. |
| Control plane | `is not a permitted destination` | A short link, a webhook, a domain, or the GeoIP source has this host. The line says that the host does not resolve, or it names the addresses. Correct the DNS record of the host. The answer to the tenant does not say which of the two it is. |
| Control plane | `permitted target`, or `is not a permitted destination` with the host of the GeoIP source | The GeoIP source has an internal address. For your own mirror, set `KYBERWARE_GEOIP_ALLOW_PRIVATE_SOURCE=true`. |

### The Bootstrap Owner Key Does Not Sign In

1. In the log of the control plane, look for `ControlBootstrapService`. The next line gives the reason.
2. If the bootstrap waits for the database, wait too. The control plane tries again by itself, and a restart is not necessary.
3. If the key is absent or not correct, change `KYBERWARE_BOOTSTRAP_INITIAL_API_KEY` in `deploy/.env`, or `secrets.bootstrapOwnerKey` with Helm.
4. Run `docker compose up -d` or `helm upgrade`. If the key is in a Kubernetes Secret of your own, `helm upgrade` does not start a new pod. Run `kubectl rollout restart deploy/kyberware-control` instead.
5. **Verification:** Run `kyberware login --server <server>`. The command must sign you in.

### Correct Your Own Signing Key

The log names the key and the setting. Look for one of these mistakes, and then start the service again:

- **Time:** In a Compose file, write a time in quotation marks.
- **`IsCurrent`:** Write `true` or `false`.
- **Index:** Each variable needs the index of the key, for example `Kyberware__Crypto__Keys__0__Kid`.
- **`PublicKey`:** Remove it. The service calculates the public key, and does not start when the two keys do not belong together.

### Report a Problem

If these tables do not help, open an issue in the [GitHub repository](https://github.com/MAGORS-organisation/Kyberware.NET/issues). Name the release, your steps, and the messages in the log. First remove each secret and all personal data, because everybody can read an issue. Report a vulnerability only privately ([SECURITY.md](SECURITY.md)).

---

## Privacy and Data Lifecycle

**Audience:** system administrators, and persons who are responsible for data protection.

### Consent Modes

Each tenant has a consent mode. It decides what Kyberware stores about visitors and app installations, and whether it matches an app installation to a click.

| | `off` | `aggregate_only` (default) | `full` |
|---|---|---|---|
| **A click event has** | The time, the short link, the channel, and the decision of the routing. It has no data about the visitor. | Also a click identifier, a hash of the IP address, the browser, the operating system, and the device class. It has the country, the region, the language, and the host of the referrer too. | The same data. With the attribution consent of the visitor, it can also have the network of the visitor. |
| **Data of the SDKs** | Kyberware stores none. | The app installations, and the events that an app sends. | The same data. |
| **Match of an app installation to an earlier click** | Never. | Never. | Only with the attribution consent. The visitor gives it on the interstitial, or the query parameter `dl_consent` has it. The app must also send the consent of its user. |
| **A short link opens an installed app** | The app opens the correct screen. Kyberware stores nothing about it. | The app opens the correct screen and reports it. Kyberware stores which app installation opened which short link (`direct_open`). | The same as `aggregate_only`. |

[docs/arch.md](docs/arch.md#3-main-data-flows) has the full list of the data.

The rate limits work in each consent mode. They use the network or the IP address of a request, its `install_id`, and the unknown slugs. They keep these values only in memory or in Valkey, for one hour at most by default.

**How to set the consent mode:**

- **Your own tenant:** An owner runs `kyberware workspace edit --consent-mode full`. No setting of the server prevents this. If you operate a server for other organizations, read [docs/cli.md](docs/cli.md#workspace-and-workspaces).
- **A different tenant:** The instance operator runs `kyberware workspaces edit <workspace> --consent-mode full` ([docs/cli.md](docs/cli.md#instance-operator)).
- **A new tenant:** `KYBERWARE_CONSENT_MODE` is the consent mode of the first tenant, and of each later tenant without a consent mode of its own. It does not change a tenant that exists.
- **A custom domain:** A domain can have a stricter consent mode than its tenant: `kyberware domains edit <domain> --consent-mode off`. A new domain has the consent mode of its tenant. If each domain of a tenant has `off`, no click event has data about the visitor. Kyberware then stores the data of the SDKs, but no `link_open` event with a URL on one of these domains.

**After a change of the consent mode:**

- The new consent mode applies to the next click and to the next request of an SDK. Without Valkey, an edge node can use the old consent mode for up to 30 seconds. If Valkey does not answer during the change, this time is up to 10 minutes.
- With a read replica of PostgreSQL, the old consent mode can stay in use for about 6 seconds. If the replica is more than 3 seconds behind, this time is up to 10 minutes.
- The change does not delete stored data.
- After a change from `off`, the statistics count each app installation that Kyberware does not know yet as a new install at its first request.

[docs/sdk-consent.md](docs/sdk-consent.md) says what each SDK stores on the device, sends, and deletes when the user gives or withdraws a consent. The iOS and Android SDKs create an installation ID (`install_id`) at their first start, in each consent mode.

### IP Addresses

Kyberware never writes an IP address to the database. `KYBERWARE_IP_STORAGE` (`config.privacy.ipStorage` with Helm) limits what a click event has instead:

| Value | A click event can have |
|---|---|
| `none` | No hash, and no network. |
| `hash_only` (default) | A hash of the IP address. The salt of the hash changes each day. |
| `prefix`, `full` | Also the network (`/24` or `/48`), but only in the consent mode `full` and with the attribution consent of the visitor. The two values have the same effect. |

The country and the region of a click event also come from the IP address, through the GeoIP database. This setting does not change them. Without a GeoIP database, or in the consent mode `off`, a click event does not have them.

#### Switch On the Probabilistic Match

The probabilistic match is off by default. It compares the network, the version of the operating system, and the language of a new app installation with the earlier clicks. It can select a wrong click, so each match has a confidence, which goes down with the time after the click. With the default values, a match is possible until about 19 minutes after the click.

1. Set `KYBERWARE_IP_STORAGE` to `prefix`. With Helm, this is `config.privacy.ipStorage`. Without the network, the confidence is too low for a match.
2. Set these variables for `kyberware-control` ([Change a Setting](#change-a-setting)):
   ```yaml
   Kyberware__Attribution__Probabilistic__Enabled: "true"
   Kyberware__Attribution__Strategies__<index>: probabilistic
   ```
   Write the next free index of the list in place of `<index>`. With the default list, this is `3`.
3. Run `docker compose up -d` or `helm upgrade`. With Docker Compose, the short links do not answer for some seconds.
4. Let each app send its device signals ([SDK Integration](#sdk-integration)).
5. **Verification:** After the first installs, run `kyberware stats quality`. The row `Estimated` must have installs.

### Lifetime of the Data

| Data | Lifetime by default |
|---|---|
| Click events and SDK events | 30 days (`Kyberware:Privacy:Retention:RawDays`) |
| Hourly and daily statistics | 730 days (`Kyberware:Privacy:Retention:AggregatedDays`) |
| Claim codes | A claim code expires after 60 minutes. Kyberware deletes it about one day later. |
| Login hints | A login hint expires after 24 hours. Kyberware deletes it about one day later. |
| App installations and attributions | Until you erase them, or remove the app |
| Webhook deliveries, and the audit log | No end |
| Tenants | No end. When you delete a tenant, its data stays in the database. |

### Erase the Data of an App Installation

Use this procedure when a person asks you to erase their data. You need the role `owner` in the tenant of the app.

1. Get the installation ID (`install_id`) from the app or the website of the person. The SDKs can read it.
2. Let the app or the website delete the data of its SDK ([docs/sdk-consent.md](docs/sdk-consent.md#erase-the-data-of-an-installation)). If it does not, the SDK sends the installation ID again.

   > **WARNING — Irreversible Data Loss:** You cannot undo the erasure. Make sure that the installation ID belongs to the person who asks.
3. Run `kyberware privacy erase <install-id>`.
4. Type the installation ID when the command asks for it. The output must have a line with `Erased` and the number of erased objects. If it says `No installs, attributions or SDK events are stored`, compare the installation ID and the tenant with the request.
5. Delete the copies outside of PostgreSQL. Your webhook endpoints, a ClickHouse server, and earlier exports can have them.
6. **Verification:** Do steps 3 and 4 again. This time, the output must say `No installs, attributions or SDK events are stored`.

- The command erases the app installation, its attributions, and its SDK events. [docs/cli.md](docs/cli.md#privacy) says which data stays, and why.
- A backup has the data until you delete this backup.
- A server of your own can erase the data through the API ([docs/sdk-consent.md](docs/sdk-consent.md#erase-the-data-of-an-installation)).

### Erase an Old Installation ID

Before `1.0.0-b1`, the control plane stored each `install_id` that a client sent. The API and the CLI client cannot erase an ID with white space, a control character, or a slash, or the IDs `.` and `..`. The SDKs send a UUID, so such an ID comes only from a client of your own. You can erase it only in the database.

**Prerequisites:** the stack runs, and you have a shell on the server in the `deploy` directory. With Helm, run the SQL statements on your PostgreSQL server.

1. Open the database: `docker compose exec postgres psql -U kyberware -d kyberware`.
2. List the old installation IDs. The list shows a line break as `\n` and a tab as `\t`.

   ```sql
   SELECT id, tenant_id, to_json(install_id) AS install_id FROM installs
   WHERE install_id ~ '[\u0001-\u0020\u007f-\u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000/]' OR install_id IN ('.', '..');
   ```

   > **WARNING — Irreversible Data Loss:** Step 3 deletes all data of one installation ID in one tenant. Without a backup, you cannot get the data back. First compare `tenant_id` and `install_id` in the list with the request of the person.
3. Erase one installation ID. Write the `id` of its row in place of `<id>`. The last `DELETE` also removes the attributions. These statements write no entry to the audit log.

   ```sql
   BEGIN;
   CREATE TEMPORARY TABLE erased ON COMMIT DROP AS SELECT tenant_id, install_id FROM installs WHERE id = '<id>';
   DELETE FROM sdk_events s USING erased e WHERE s.tenant_id = e.tenant_id AND s.install_id = e.install_id;
   UPDATE webhook_deliveries d SET payload = jsonb_set(d.payload, '{data,install_id}', '"[erased]"')
   FROM erased e WHERE d.tenant_id = e.tenant_id AND d.payload->'data'->>'install_id' = e.install_id;
   DELETE FROM installs i USING erased e WHERE i.tenant_id = e.tenant_id AND i.install_id = e.install_id;
   COMMIT;
   ```
4. **Verification:** Run the statement of step 2 again. The list must not have the installation ID.

### Export the Data of a Tenant

An owner runs `kyberware export -o kyberware-export.zip` (`GET /api/v1/exports/tenant`). [docs/cli.md](docs/cli.md#export) says what the ZIP file has, and what it does not have.

---

## Decommission and Erase the Data

After these procedures, your short links and your printed QR codes do not work anymore. If you need the data later, first make a [backup](#back-up-the-database-and-the-secrets), or [export](#export-the-data-of-a-tenant) each tenant.

**Docker Compose:**

1. Open the `deploy` directory.

   > **WARNING — Irreversible Data Loss:** Step 2 deletes the volumes `postgres_data`, `caddy_data`, `caddy_config`, and `geoip_data`. Without a backup, you cannot get the data back.
2. Run `docker compose down --volumes`.
3. Delete the `deploy` directory. It has your secrets.
4. Delete each backup that you do not need.
5. Remove the DNS records that point your domains to the server.
6. **Verification:** Run `docker volume ls`. The list must not have a volume with a name that starts with `kyberware_`.

**Helm:**

1. Run `helm uninstall kyberware`.
2. Run `kubectl delete job,secret,serviceaccount,networkpolicy kyberware-migrate --ignore-not-found`. Helm does not delete these objects, and this Secret has all secrets of the installation.

   > **WARNING — Irreversible Data Loss:** The volume claims of the bundled PostgreSQL have all data of Kyberware. Without a backup, you cannot get the data back after step 3.
3. If you used the bundled PostgreSQL, delete its volume claims. Their names start with `data-kyberware-postgresql`.
4. Delete your own Kubernetes Secret, and each TLS Secret with a name that starts with `kyberware-tls`.
5. Delete `my-values.yaml`, and each backup that you do not need.
6. Remove the DNS records that point your domains to the Ingress controller.
7. **Verification:** Run `kubectl get deployment,job,secret,pvc`. The list must not have an object of Kyberware.

**External PostgreSQL server:** First do the procedure above for Docker Compose or Helm. PostgreSQL does not delete a database that a service uses.

1. Sign in to the server as an administrator.

   > **WARNING — Irreversible Data Loss:** Step 2 deletes all data of Kyberware. Without a backup, you cannot get the data back.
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
| **Web** | `@magors/kyberware-web` | ES2020. The build for a script tag has less than 10 kB (gzip). | [sdk/web/README.md](sdk/web/README.md) |
| **Android** | `net.kyberware:kyberware-sdk` | Android 7.0 (API 24) | [sdk/android/README.md](sdk/android/README.md) |
| **iOS** | `KyberwareSDK` (SwiftPM) | iOS 15.0, Swift 6 | [sdk/ios/README.md](sdk/ios/README.md) |

- **SDK key:** Give each app an SDK key of its own (`kybsdk_...`). An SDK key can call only `/v1/resolve`, `/v1/resolve-link`, `/v1/events`, and `/v1/login-hints`, so you can publish it with your app.
- **Endpoint:** Set the endpoint of the SDK to the host that sends `/v1/*` to the control plane. By default, this is your custom domain. With `values-production.yaml`, it is the host in `ingress.controlHost`.
- **Consent:** Give each decision of the user to the SDK ([docs/sdk-consent.md](docs/sdk-consent.md)).
- **Stability:** From `1.0.0-b1`, the public classes and functions of the three SDKs change only by the rules in [docs/api-stability.md](docs/api-stability.md).

---

## Management API Reference

**Audience:** developers of API clients.

- **OpenAPI document:** [`src/Kyberware.Control/openapi/kyberware-control.json`](src/Kyberware.Control/openapi/kyberware-control.json) has the credential, the role, the answers, and the permitted values of each route. A generated client takes the names of its methods and types from this document, and a new release can change these names.
- **Interactive reference:** The control plane serves `/openapi/v1.json` and `/scalar/v1` on port `8081` in the environment `Development`. In a different environment, it serves them only when `Kyberware:Control:ExposeApiDocs` is `true`. By default, your public custom domain does not have these paths.
- **Conventions and stability:** [docs/api-stability.md](docs/api-stability.md) has the rules for names, times, lists, limits, changes, and errors. It also says how the API, the webhooks, the public routes of the edge node, the SDKs, and the configuration keys can change. They are stable from `1.0.0-b1`.
- **Times:** Write a time as `2026-12-24T18:00:00Z`. A time without `Z` and without an offset is in UTC.
- **Authentication:** Send an API key in the header `Authorization: Bearer kyberware_...`. The CLI client can also sign in through your identity provider ([docs/cli.md](docs/cli.md#single-sign-on)).
- **Repeated requests:** With the header `Idempotency-Key` (1 to 255 characters), you can send a request again within 24 hours without a second effect (`Kyberware:Persistence:IdempotencyRetentionHours`). The OpenAPI document says which routes accept this header. The routes of short links, campaigns, domains, apps, tenants, and keys that create, change, or delete an object accept it.
  - The header `Idempotency-Replayed: true` marks a stored answer. For a repeated bulk import, the answer is the summary of the first import.
  - If the control plane stops abnormally during the first request, each repeated request gets HTTP `409` (`in_progress`) until the 24 hours are over. Look for the object. If it does not exist, send the request with a new key.
  - The control plane shows a new key only one time, and stores only its Argon2id hash. Thus a repeated request for a new API key or SDK key returns HTTP `409` (`one_time_secret`).

---

## Known Limitations

- **Beta Pre-Release:** The behavior can change before `1.0.0-RC1`. From `1.0.0-b1`, the API, the SDKs, and the configuration keys change only by the rules in [docs/api-stability.md](docs/api-stability.md). Kyberware uses the final releases of .NET 11, Entity Framework Core 11.0.1, and Npgsql 11.0.0.
- **Unsigned CLI Programs:** The programs of the CLI client have no signature of Apple or Microsoft, so macOS and Windows can block the first start. [docs/cli.md](docs/cli.md#if-your-system-blocks-the-program) says what to do.
- **SDK Registry Distribution:** The Web SDK is not on npm yet. Each release from `1.0.0-b1` has the Web SDK and the Android SDK as signed files on its release page. SwiftPM gets `KyberwareSDK` from this repository. CocoaPods trunk is read-only, so the project does not use it.
- **Single-Domain TLS/Ingress:** Docker Compose and Helm configure TLS and routing for one custom domain. Until version `1.1`, you must configure each additional domain yourself ([Add a Custom Domain](#add-a-custom-domain)).
- **Helm Without Valkey:** Each pod protects the consent form (`POST /_dl/consent`) against a repeated token only for itself. A change does not reach the caches of the other pods.
- **ClickHouse Provider:** The provider is experimental and only reads. Kyberware writes all events to PostgreSQL, and you operate the replication to ClickHouse yourself.
- **Late Events in the Statistics:** The control plane adds up the installs and the conversions of an hour until about three hours after its end. A conversion or a match can come later, for example after an offline period of the device. It can be missing in a report for whole days in UTC, and in a time series for whole hours. It can also be missing in each report that starts more than 30 days ago. The other reports count the single events, so they have it.
- **Key Rotation:** The control plane replaces only the webhook signing key. The key of the consent token on the edge nodes changes only when you change `KYBERWARE_EDGE_SECRET`. No command replaces a key immediately ([Webhook Signing Keys](#webhook-signing-keys)).
- **Deferred Deep Links Without an Interstitial:** A deferred deep link needs an `app_or_store` rule without `interstitial: never`. A `store_only` rule always goes to the store, without the consent form and without a claim code. An `app_or_store` rule with `interstitial: never` does the same, except in an in-app browser. On Android, these rules also work when the address of the short link already has the consent of the user (`dl_consent=all`).
- **Firebase Dynamic Links Import:** The import does not use all values of a link, and you must correct some links yourself. [docs/cli.md](docs/cli.md#limits-of-the-import) has the limits.
- **Languages of the Pages:** No setting adds a language, changes a text, or gives a short link a fixed language. The words that Kyberware adds to an Open Graph preview or a QR code are only in English, and so are the JSON errors. An Open Graph preview shows your title and your description without a change.
- **Web SDK Without Attribution Consent:** When a visitor gives only the analytics consent, the statistics count each page load with events as one install. The [guide of the Web SDK](sdk/web/README.md#what-the-sdk-stores-and-sends) has the reason.
- **Refused Events:** The control plane refuses an event that is not valid, for example one with a time more than 5 minutes in the future or more than 30 days in the past, and stores the other events of the request. The SDKs do not report a refused event to your app or your page.
- **Probabilistic Match:** This method is off by default. It works only at the first `resolve()` of an installation, so it finds no match when an app makes this call before the user gives the attribution consent. It also needs `KYBERWARE_IP_STORAGE=prefix` or `full`, and not the default `hash_only` ([Switch On the Probabilistic Match](#switch-on-the-probabilistic-match)).

---

## Build and Test from Source

**Audience:** contributors. [CONTRIBUTING.md](CONTRIBUTING.md) has the rules for a change.

**Prerequisites:**

- .NET SDK 11.
- Node.js 22 or later, for `sdk/web`.
- Python 3.12, for the scripts in `.github/scripts` and `tests/upgrade`.
- Docker, for the integration tests and `tests/upgrade`.

| Folder | Contents |
|---|---|
| `src/Kyberware.Edge`, `src/Kyberware.Control`, `src/Kyberware.Cli` | The edge node, the control plane, and the CLI client |
| `src/Kyberware.Domain`, `src/Kyberware.Crypto` | The routing engine, the consent rules, and the cryptography |
| `src/Kyberware.Persistence`, `src/Kyberware.Persistence.Fast` | The database model with its migrations, and the fast reads and writes of the edge node |
| `src/Kyberware.Analytics.Postgres`, `src/Kyberware.Analytics.ClickHouse` | The statistics, their retention, and their export |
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
- **Changes:** [CHANGELOG.md](CHANGELOG.md) has the history of the releases and the rules for version numbers.
- **License of the engine** (everything outside of `sdk/` and `Package.swift`): [GNU Affero General Public License v3.0 only](LICENSE). See [NOTICE](NOTICE).
- **License of the SDKs** (`sdk/` and `Package.swift`): MIT. You can use the SDKs in closed-source and commercial apps.
- **Commercial terms:** The maintainer can also license Kyberware under commercial terms ([CLA.md](CLA.md)).
