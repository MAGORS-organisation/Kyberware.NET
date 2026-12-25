# Changelog

All notable changes to Kyberware are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## Versioning

Kyberware uses `MAJOR.MINOR.PATCH` with phpBB-style pre-releases:

`X.Y.Z-aN` (Alpha) → `X.Y.Z-bN` (Beta) → `X.Y.Z-RCN` (Release Candidate) → `X.Y.Z` (stable)

- `N` starts at 1 and goes up to 9 per stage (`-a1` … `-a9`). Above 9, package managers sort `a10` before `a2`.
- Labels as in phpBB: `a` and `b` in lowercase, `RC` in capitals: `1.0.0-a1`, `1.0.0-b1`, `1.0.0-RC1`. Never `-rc1`, `-A1` or `-B1`.
- Known cost: npm and strict SemVer compare labels in ASCII order, so they sort `1.0.0-RC1` before `1.0.0-a1`. NuGet ignores case and sorts correctly. In `sdk/web`, refer to a pre-release by exact version or dist-tag, never by a range.
- Text for people writes `Alpha N`, `Beta N` and `RC N`: `1.0.0 Beta 2`, `1.0.0 RC 1`. Write `RC` in capitals. Never write `rc` or `Release Candidate N` in text.
- An in-progress build carries the next pre-release plus `-dev` (for example `1.0.0-a2-dev`). `-dev` versions are never released, tagged or listed here.
- Each release gets its own section: `## [X.Y.Z-aN] - YYYY-MM-DD`. Move the entries from `[Unreleased]` into it on release day.
- This file is the technical source of truth. The customer-facing release notes come from this file.

## [Unreleased]

<!-- Each part of 1.0.0-a3 replaces its own comment, so that parallel pull requests do not conflict. -->

### Added

<!-- tenants -->

<!-- firebase -->

<!-- keys -->

- **GeoIP database, automatic refresh:** the control plane can download the GeoIP database and refresh it
  every 7 days. The edge nodes load the new file without a restart. This is off by default, and you need a
  MaxMind account with a licence key. `README.md` has the procedure.
  - Docker Compose: the new volume `geoip_data` is writable for `kyberware-control` and read-only for
    `kyberware-edge`. Set `KYBERWARE_GEOIP_PATH`, `KYBERWARE_GEOIP_UPDATE_ENABLED`,
    `KYBERWARE_GEOIP_ACCOUNT_ID` and `KYBERWARE_GEOIP_LICENSE_KEY`. A file of your own in the host directory
    `KYBERWARE_GEOIP_DIR` works as before.
  - Helm: set `geoIpUpdate.enabled`, `geoIpUpdate.accountId` and `secrets.geoIpLicenseKey`. The chart creates
    a volume claim, or it uses `edge.config.geoIp.existingClaim`. The storage class must have the access mode
    `ReadWriteMany`.
  - The control plane compares the download with the SHA-256 file of the provider, limits its size and its
    time, and replaces the file in one step. It refuses a download that is not a City or a Country edition.
    After an error, the old database stays, and the control plane tries again within 6 hours.
- **Edge node (`kyberware-edge`), metrics:** `kyberware_geoip_build_timestamp_seconds` is the time at which
  the provider built the loaded GeoIP database. Use it for an alert on old data.

<!-- languages -->

<!-- privacy -->

<!-- integrity -->

<!-- platform -->

### Changed

<!-- tenants -->

<!-- firebase -->

<!-- keys -->

- **Edge node (`kyberware-edge`), GeoIP database:**
  - The edge node holds the file in memory. Before, it mapped the file. The memory use increases by the size
    of the file, and by two times the size for 5 minutes after a new file. For a large City edition, increase
    `KYBERWARE_EDGE_MEMORY` or `edge.resources.limits.memory`.
  - It looks at the file every 5 minutes (`Kyberware:Edge:GeoIp:RefreshMinutes`). Before, this was 60
    minutes.
  - It refuses an edition that is not a City or a Country edition, for example ASN or Enterprise, and writes
    an error to the log. Before, it reported such a file as available, but no visitor had a country.
  - Without `KYBERWARE_GEOIP_PATH`, it does not write a warning every hour anymore. A file that is missing or
    broken gives one line, not one for each look.
  - The log events 1010, 1011, 1012 and 1014 have new texts. If you have a log alert on the text of one of
    them, change it to the number of the event.
  - The local stack (`docker-compose.dev.yml`) also uses `KYBERWARE_GEOIP_PATH`. Before, the `Development`
    environment ignored it.
- **Control plane (`kyberware-control`), `Kyberware:Workers:GeoIpUpdate`:** if you set these keys by hand,
  change them. No deployment file had them before.
  - `LicenseKey` needs the new key `AccountId`. The control plane sends the two as HTTP Basic authentication,
    and not in the URL anymore. Use the new URLs of MaxMind, for example
    `https://download.maxmind.com/geoip/databases/GeoLite2-Country/download?suffix=tar.gz`.
  - A source in your own network, or a source with `http`, needs `AllowPrivateSource=true`. The download does
    not use an HTTP proxy.
  - `RunAtStartup` is now `true`, and `IntervalMinutes` is the age at which the control plane downloads the
    database again. `TimeoutSeconds` is now 600, and it limits the whole refresh.
  - The control plane does not start when the refresh is on and one of its settings is missing or not valid,
    for example a `TimeoutSeconds` above 3600. The API is then not available, and the log names the setting.
    Before, the control plane wrote to the log that the worker is disabled, or it used the value.

<!-- languages -->

<!-- privacy -->

<!-- integrity -->

<!-- platform -->

### Removed

<!-- tenants -->

<!-- firebase -->

<!-- keys -->

<!-- geoip -->

<!-- languages -->

<!-- privacy -->

<!-- integrity -->

<!-- platform -->

### Fixed

<!-- tenants -->

<!-- firebase -->

<!-- keys -->

- **Edge node (`kyberware-edge`), crash during a change of the GeoIP database:** the edge node does not stop
  anymore when you overwrite the database file in place, for example with `cp`. In `1.0.0-a2`, a visitor who
  came while you copied the file ended the process of the edge node. After the copy, the country of a visitor
  could be wrong for up to 60 minutes. You do not need to change anything.
- **Control plane (`kyberware-control`), GeoIP refresh:**
  - The first download starts with the control plane. Before, it started after 7 days, and each restart began
    these 7 days again.
  - A source that stops in the middle of the download does not hold the refresh for ever. Before, the time
    limit ended when the answer began.

<!-- languages -->

<!-- privacy -->

<!-- integrity -->

<!-- platform -->

### Security

<!-- tenants -->

<!-- firebase -->

<!-- keys -->

- **Control plane (`kyberware-control`), GeoIP refresh:** the download goes through the same guard against
  internal addresses as a webhook, also for each redirect. The licence key goes only to the server that the
  configured URL names. The size limit also counts the content of a compressed file.

<!-- languages -->

<!-- privacy -->

<!-- integrity -->

<!-- platform -->

## [1.0.0-a2] - 2026-12-24

This version has no database migration. When you upgrade from `1.0.0-a1`:

- With Docker Compose, set `KYBERWARE_VERSION=1.0.0-a2` in your `deploy/.env`. This file still has
  `1.0.0-a1`, and with this value `docker compose pull` gets the old images again.
- With Helm, set the image tags in your values files to `1.0.0-a2`, or to an empty string.
- After the upgrade, send the dead webhook deliveries again with
  `kyberware webhooks deliveries replay-dead`. The deliveries that `1.0.0-a1` reported as sent are
  still dead.
- Change a log alert on event 1005 of the edge node to event 4202. Check the alert rules that use the
  metric `kyberware_click_events_dropped_total`, because it has a new label.
- If your privacy notice uses the old texts about the consent modes, correct it.

The entries below give the details.

### Added

- **Documentation:**
  - `README.md` has a procedure to upgrade a Helm installation. An old image tag in your values file
    keeps the pods on the old release: set the tag to the new release, or to an empty string.
  - `README.md` names the settings that make the metrics available. `/metrics` is off by default.
  - `sdk/android/README.md` says that an app needs Kotlin 2.4 or later. Android Gradle plugin 9.0 to
    9.5 uses Kotlin 2.2.10 by default, so an app with such a plugin must set a newer version.

### Changed

- **Edge node (`kyberware-edge`), lost click events:**
  - The `kyberware_click_events_dropped_total` metric also counts the events of a batch that
    PostgreSQL did not accept (up to 5,000 events), and the events that arrive while the edge node
    stops. Before, it counted only the events for which the channel had no room. The new label
    `reason` is `channel_full`, `write_failed`, or `stopping`. An alert rule for any loss (`> 0`)
    continues to work. A rule that combines this metric with another metric, or compares it with a
    number greater than zero, must first add up the reasons, for example with
    `sum without (reason) (...)`.
  - The edge node does not write a log line for each dropped click event (event 1005) anymore. While
    the channel is full, it writes at most one line per 10 seconds (event 4202). When the channel is
    empty again, one more line gives the total. Change a log alert on event 1005 to event 4202. The
    log category is now `Kyberware.Persistence.Fast.Telemetry.ClickEventBatchWriter`.
- **Control plane (`kyberware-control`), audit log:**
  - A bulk import (`POST /api/v1/links/bulk`) writes a `link.created` entry for each link that it
    creates. Before, it wrote only the `link.bulk_imported` entry for the batch, which stays.
    Kyberware does not delete audit entries, so a large bulk import makes the audit log and the
    tenant export larger.
  - `POST /api/v1/domains/{id}/verify` writes a `domain.ownership_verified` entry when it proves the
    ownership of a domain and activates it. Before, only `verify-ownership` wrote this entry.
- **Control plane (`kyberware-control`), bulk import:** the time for one link does not increase with
  the size of the batch anymore.

### Fixed

- **Control plane (`kyberware-control`), audit log:**
  - An administrative change and its audit entry are one database transaction. Before, the control
    plane stored the change first and the entry second. An error, a closed connection, or a restart
    between the two left a change without an entry, for example a quarantined link or a revoked key.
    Now the control plane stores both or none. If it cannot store the entry, it refuses the change,
    and the caller gets an error. This is also true for a quarantine and for the revocation of a key.
  - An operation with more than one step is also one transaction. The control plane stores a new
    application together with its domains. It takes a host from another domain only when the new
    registration gets it.
    There are two exceptions. A bulk import is one transaction for each link.
    `POST /api/v1/domains/{id}/verify` uses two transactions when it activates the domain: one for the
    activation, and then one for the results of the checks.
  - A bulk import that stops early leaves an entry for each link that it created. Before, it left no
    entry at all.
- **Control plane (`kyberware-control`), webhooks:** `POST /api/v1/webhooks/deliveries/replay-dead`
  and `kyberware webhooks deliveries replay-dead` send the dead deliveries again. Before, they
  reported the deliveries as sent and wrote an audit entry, but the deliveries stayed dead. The
  deliveries that `1.0.0-a1` reported as sent are still dead, so run the command again after the
  upgrade. By default, one run of the CLI client sends up to 10,000 deliveries. If you have a large
  backlog, set a smaller number with `--limit`.
- **Control plane (`kyberware-control`), API keys:**
  - An API key cannot revoke itself while no other active key can manage API keys. A key can manage
    them when its role is `owner` and it has no scopes, or the scope `keys:write`. Before, each active
    owner key counted, and a tenant could keep only a key that cannot issue a new one. The CLI
    already had this rule.
  - Two owner keys that revoke themselves at the same time cannot leave a tenant without such a key.
    The second call now gets `409`.
  - When two calls revoke the same key at the same time, the second one gets `404` and the audit log
    has one entry. Before, both got `204` and the audit log had two entries.
- **Control plane (`kyberware-control`), links:** when two calls delete the same link at the same time,
  the second one gets `404`. Before, it could get `500`.
- **Control plane (`kyberware-control`), abuse reports:**
  - A report that arrives while its link is deleted does not disappear with the link anymore. The
    link stays, and the deletion gets `409` until the report is closed. The same is true for a closed
    report that the operator opens again at that moment.
  - If the deletion comes first, the reporter gets the usual `202` answer, and an operator who decides
    a report of the link at that moment gets `404`. Before, both could get `500`.
- **Control plane (`kyberware-control`), domains**, only with
  `KYBERWARE_REQUIRE_DOMAIN_OWNERSHIP_VERIFICATION=true`:
  - The owner of a host can take it from a domain of another tenant. This domain must be switched off,
    and its DNS ownership was never verified. Publish the DNS TXT record that the `409` answer of
    `POST /api/v1/domains` names, and register the host again. Before, the call got `409` in the first
    24 hours after the registration of the other domain. After that, it got `500` when the other domain
    had a link, so one link kept the owner of the host out. A domain keeps its host while a link that
    visitors used is in quarantine and its clicks are stored (30 days by default): the operator
    decides then.
  - Without this record, a tenant can still register the host of such a domain, from 24 hours after the
    registration of this domain. Now the domain must also have no links and no applications.
  - The other tenant keeps its domain and the links. The domain gets a new host that ends with
    `.invalid`, it is not the default domain anymore, and the audit log of this tenant says why. Before,
    the domain was deleted.
  - A tenant that registers a host of its own again gets `409`, also after its claim expired. Before,
    the control plane then deleted the domain and created a new one.
- **Control plane (`kyberware-control`), domain changes:** a change of a domain
  (`PATCH /api/v1/domains/{id}`) and a verification of its ownership do not undo each other anymore.
  Before, each of them stored the whole domain as it was when the call began, and a verification waits
  for DNS. A consent mode that somebody tightened in the meantime was lost. A successful verification
  still switches the domain on. When the domain loses its host or is deleted during a verification,
  the answer says so. Before, the call got `500`, or it reported the old host.
- **Control plane (`kyberware-control`), claim codes and login hints:**
  - A match has the link and the deep link path of the stored click. Before, a claim code had the
    `link_id` that your server sent. A login hint had the link of its `url` when the click was not
    stored at that moment. A claim code without `link_id` gave a match without a link, and a wrong link
    gave a match with the wrong link. The consent mode of the clicked domain was then not checked.
    When the click is not stored, the link of the request still counts.
  - A claim code or a login hint for a click of another tenant does not count. Before, it could match,
    and the other tenant lost the attribution of this click.
- **Control plane (`kyberware-control`), OpenAPI document:** it lists the `409` answer of
  `DELETE /api/v1/api-keys/{id}` and `DELETE /api/v1/links/{id}`. The copy in the repository also
  lists `play_signing_fingerprints` for a new application. The API already accepted this field.
- **Control plane (`kyberware-control`), attribution (`POST /v1/resolve`, `POST /v1/events`):**
  - A claim code is spent only in the database transaction that stores the attribution decision.
    Before, when a different install already had the click, the code was spent outside that
    transaction. A database error could then use up the code and store no decision.
  - The control plane repeats the attribution transaction after a temporary database error, for
    example a deadlock. Before, the repeat could send `attribution.created` two times, or answer
    with a match that was not stored.
  - When two calls for one install run at the same time and the install has a stored `none`, the
    first match stays. Before, the second match replaced it and `attribution.created` was sent for
    both. A second call with the same claim code now gets the stored match, not `none`.
  - The `kyberware.attribution.claim_code` metric counts each redeemed code with the outcome
    `redeemed`. Before, it did not count these codes.
- **Edge node (`kyberware-edge`), click events:** the click event of a short link that is not found has
  no data about the visitor anymore, because it has no tenant. Before, it had the data of the consent
  mode `aggregate_only`, for example the hash of the IP address and the browser. A link that is
  switched off, expired or not started yet can also answer `404`. Its click event did not change: it
  follows the consent mode.
- **Documentation, consent mode:**
  - `README.md` and `SECURITY.md` say which data a click event has in each consent mode. Before, they
    said that `off` stores no per-click data and that `aggregate_only` stores no individual visitor
    signals. In fact, `off` stores one row without data about the visitor for each click.
    `aggregate_only` also stores a click identifier, the hash of the IP address and general data, for
    example the browser and the country. The data of these events did not change. If your privacy
    notice uses the old texts, correct it. `docs/arch.md` lists the data, also those of the SDKs.
  - `README.md` says that `KYBERWARE_CONSENT_MODE` is also the default for a later tenant. Before, it
    named only the first tenant.
- **CBOM:** it names `Kyberware:Crypto:IpSaltRotationHours` as the setting for the rotation of the IP
  hash salt, and 60 minutes as the lifetime of a claim code from `POST /v1/claim-codes`. Before, it
  named a key that no service reads, and 15 minutes.

### Removed

- **Configuration (`appsettings.json`):** keys in `Kyberware:Privacy` that had no effect, because the
  service did not read them. These are `IpSaltRotationHours` and `IpStorage` of the control plane, and
  `IpSaltRotationHours` and `ConsentMode` of the edge node. To change the rotation of the IP hash
  salt, set `Kyberware:Crypto:IpSaltRotationHours` of the edge node. This version changes no other
  configuration key and no database schema.

### Security

- **Control plane (`kyberware-control`), consent (`POST /v1/resolve`, `POST /v1/login-hints`):** when the
  clicked link is quarantined, deleted or not known, the strictest consent mode among the domains of the
  tenant applies, also to an install referrer without a match. Before, this was so only for a login hint
  whose click is not stored yet. In the other cases only the consent mode of the tenant applied, and a
  click identifier could be stored although the domain of the click forbids it.
- **Edge node (`kyberware-edge`) and control plane (`kyberware-control`):** updated StackExchange.Redis
  from 2.7.27 to 2.13.26, which corrects
  [GHSA-xwcw-j975-4rq6](https://github.com/seredis/StackExchange.Redis/security/advisories/GHSA-xwcw-j975-4rq6),
  and limited a reply of Valkey to 2 MiB. Before, a compromised Valkey server, or an attacker between
  the two, could fill the memory of a node with one reply.
- **Control plane (`kyberware-control`):** updated Snappier from 1.3.1 to 1.3.3, which corrects three
  [advisories](https://github.com/brantburnett/Snappier/security/advisories) about decompression. The
  control plane only writes Parquet files, so it did not use the affected code.
- **CLI (`kyberware`):** updated YamlDotNet from 18.1.1 to 18.1.2, which corrects
  [GHSA-r5w3-c3gf-w53h](https://github.com/advisories/GHSA-r5w3-c3gf-w53h) (stack exhaustion in
  `YamlStream.Load`). The CLI does not call the affected code: it reads routing rules with the
  low-level parser only.
- **Documentation (`SECURITY.md`):** the rule about attribution integrity now says what attribution
  checks. Before, it promised that a click after the install does not count, but no version checked
  this. For the web SDK such a click is a normal case, because a browser keeps its `install_id`.
  `docs/arch.md` describes the limit.

## [1.0.0-a1] - 2026-12-19

### Added

- **Edge node (`kyberware-edge`, AGPL-3.0-only):** slim ASP.NET Core host on .NET 11 serving short
  links, platform routing rules (web redirect, app-or-store, store-only, block, A/B split, time
  window, country, language, channel, app version), English interstitials, Open Graph previews,
  SVG/PNG QR codes, and `/.well-known/apple-app-site-association` plus `assetlinks.json` (including
  Android Dynamic App Links rules excluding reserved Kyberware paths). L1 in-process HybridCache
  (30 s), L2 Valkey (10 min) with `tenant:{id}` invalidation tags and distributed-read metrics, L3
  plain Npgsql against PostgreSQL 16+ (default image PostgreSQL 19), and non-blocking batched
  `COPY` click-event ingestion.
- **Control plane (`kyberware-control`, AGPL-3.0-only):** multi-tenant management REST API
  (`/api/v1/*`, OpenAPI document + Scalar reference), Argon2id-hashed API keys (`kyberware_*`) with
  roles and scopes, restricted SDK keys (`kybsdk_*`) for `/v1/*` ingestion only, signed `kybt`
  click/claim tokens, idempotent writes (`Idempotency-Key`), signed webhooks with SSRF-guarded
  HTTPS dispatch and background retries (8 attempts over about 10.6 minutes), a transactional
  outbox that writes every event in the same database transaction as its state change, tenant
  consent modes with per-domain overrides that are checked before any click identifier (install
  referrer, login hint) is stored, abuse reports, tenant data export, per-install privacy
  erasure (including scrubbing `install_id` from `webhook_deliveries`), analytics rollups/retention
  with CSV and Parquet export, optional read-only ClickHouse analytics query provider (`FINAL` on
  `ReplacingMergeTree`), and PostgreSQL advisory-locked background workers.
- **CLI client (`kyberware`, AGPL-3.0-only):** English cross-platform command-line tool covering
  the full `/api/v1` surface (`login` with API key or OIDC SSO, OS keyring/file credentials,
  `setup`, `status`, `links` with rules/templates/import/QR/simulator, `domains`, `apps`,
  `sdk-keys`, `keys`, `webhooks`, `stats`, live `watch` panel, `abuse`, `privacy`, `workspaces`,
  `export`, and `completion` for PowerShell, bash, zsh, and fish). Releases publish self-contained
  single-file binaries for Windows, Linux, and macOS (x64 and Arm64) with SHA-256 checksums and
  Sigstore bundles.
- **Client SDKs (MIT):**
  - Web SDK (`sdk/web`, `@kyberware/web`): ESM, CJS, and IIFE script-tag build (9.85 kB gzip).
  - Android SDK (`sdk/android`, `net.kyberware:kyberware-sdk`, API 24+) with Play Install Referrer
    support and optional `linkHosts` App Links validation.
  - iOS SDK (`sdk/ios`, SwiftPM `KyberwareSDK`, iOS 15+) with claim-code and login-hint deferred
    deep linking and persisted consent state.
- **Deployment and supply chain:** Docker Compose stack behind Caddy (PostgreSQL 19, Valkey 8,
  non-root containers, read-only root filesystems, `DOTNET_EnableDiagnostics=0`), Kubernetes Helm
  chart (`deploy/helm/kyberware`) with NetworkPolicies, `.helmignore`, and optional Bitnami
  subcharts for evaluation installs (PostgreSQL 18 and Valkey 9, pinned by image digest; Bitnami
  publishes no PostgreSQL 19), .NET Aspire local app host (`deploy/aspire/Kyberware.AppHost`),
  multi-arch (`linux/amd64`, `linux/arm64`) cosign-signed container images, CycloneDX SBOMs, CBOM,
  Dependabot configuration, CodeQL, Trivy, OWASP ZAP baseline gates, and a fork-safe GitHub Actions
  `CLA` gate (`CLA.md` for MAGØRS, organisation.).
- **Internal documentation:** `docs/arch.md`, `docs/clickhouse-sync.md`, `docs/glossary.md`, and
  `RELEASE_NOTES_TEMPLATE.md`.

[Unreleased]: https://github.com/MAGORS-organisation/Kyberware.NET/compare/v1.0.0-a2...HEAD
[1.0.0-a2]: https://github.com/MAGORS-organisation/Kyberware.NET/releases/tag/v1.0.0-a2
[1.0.0-a1]: https://github.com/MAGORS-organisation/Kyberware.NET/releases/tag/v1.0.0-a1
