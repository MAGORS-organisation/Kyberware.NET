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

`1.0.0-b1` is the first beta. From this version, the API, the webhooks, the public routes of the edge node, the
configuration keys, and the public classes and functions of the SDKs change only by the rules in
[docs/api-stability.md](docs/api-stability.md). Thus this version has many breaking changes, most of them in the
management API. The steps are for an upgrade from `1.0.0-a3`. From `1.0.0-a2`, also do the steps of `1.0.0-a3`, and from
`1.0.0-a1`, also the ones of `1.0.0-a2`. Where such a step names its own version, use `1.0.0-b1`.

- **Operators:** make a backup, correct the settings that have a new name or a new value, do the upgrade procedure, and
  install the CLI client `1.0.0-b1`. The three lists for operators have these steps.
- **Developers of API clients, webhook endpoints, and scripts:** prepare your changes before the upgrade.
- **Developers of apps and websites:** the old SDKs continue to work. Do your list when you update the SDK.

**Operators, before the upgrade:**

- **Backup:** with Docker Compose, first move your own changes of `deploy/docker-compose.yml` to
  `deploy/docker-compose.override.yml`. Then back up the database, `deploy/.env`, and this file. A backup
  without this file does not have your changes. With Helm, back up your external PostgreSQL server. If you
  also read the steps of `1.0.0-a3`, use the order of this step.
- **New names of three settings:** if an old name has a value that is not the default, the service does not start, and its
  log has the new name. For the Helm value, `helm upgrade` stops before it changes something. Before you run
  `docker compose up -d` or `helm upgrade`, look for the old names in `deploy/.env`, in your
  `docker-compose.override.yml`, and in your Helm values. Add the new name with the same value:
  - `KYBERWARE_ALLOW_TENANT_SELF_SERVICE` is now `KYBERWARE_SINGLE_TENANT`. The Helm value
    `control.config.allowTenantSelfService` is now `control.config.singleTenant`, and the variable
    `Kyberware__Control__AllowTenantSelfService` is now `Kyberware__Control__SingleTenant`.
  - `Kyberware__Edge__Interstitial__AutoRedirectMs` is now `Kyberware__Edge__Interstitial__AutoRedirectMilliseconds`.
  - `Kyberware__Edge__BotDetection__VerificationTimeoutMs` is now
    `Kyberware__Edge__BotDetection__VerificationTimeoutMilliseconds`.

  An old name with the default (`false`, `1200`, or `750`) changes nothing, and so does an old name that has the same value
  as the new one. You can remove it. If you keep it, `1.0.0-a3` finds it when you go back.
- **Valkey with Docker Compose:** if your `deploy/.env` has `KYBERWARE_VALKEY_CPUS=0.25`, which was the default,
  set it to `0.5`. The edge nodes now count each visit in Valkey.
- **Your own signing key (`Kyberware:Crypto:Keys`):** if you set `PublicKey`, remove it. The control plane and the edge
  node calculate the public key from `PrivateKey`, and they do not start anymore when the two do not belong together.
- **Helm:** if an `extra` map of your values sets `Kyberware__RateLimits__ResolvePerNetworkPerMinute` or
  `Kyberware__RateLimits__EventsPerNetworkPerMinute`, move the value to `control.config.rateLimits`.
- **Bundled Valkey of the Helm chart (`valkey.enabled=true`):** set `valkey.auth.password` in your values file, for
  example to the output of `openssl rand -hex 24`. A comma and white space are not permitted. Without a password,
  `helm upgrade` stops with a message and changes nothing.
  - If you use `secrets.existingSecret`, also change the connection string in your Secret. Its key is
    `valkey-connection-string` by default. The value is `<release>-valkey-primary:6379,password=<the same password>`.
  - To keep a Valkey without a password, set `valkey.auth.enabled` to `false`. Do this only in a cluster in which you
    trust each pod.
- **Proof of new domains, with more than one tenant:** `KYBERWARE_REQUIRE_DOMAIN_OWNERSHIP_VERIFICATION` (Helm
  `control.config.requireDomainOwnershipVerification`) is empty by default now. A new domain then needs a DNS TXT record
  as soon as the installation has more than one tenant. Look for the old default `false` in `deploy/.env` and in your Helm
  values, and remove it. If you keep `false`, no domain needs the record, and a tenant can register the free host of a
  different tenant. An installation with one tenant needs no step.
- **Single sign-on, `KYBERWARE_OIDC_AUDIENCE` (Helm `control.config.oidc.audience`):** the new CLI client asks each user a
  question if this value is not the address that the user gives with `--server`.
  - If your identity provider permits it, set the value to this address, for example `https://kyberware.example.com`.
    Change the audience at the identity provider at the same time. Each user must then sign in again.
  - Otherwise, for example with Microsoft Entra ID, keep the value and give it to your users. See [What the Identity
    Provider Needs](docs/cli.md#what-the-identity-provider-needs).
- **Memory of the edge nodes with a GeoIP database:** if your GeoIP database has more than 80 MiB, compare its size with
  the memory limit of the edge nodes. The limit must be 384 MiB and two times the size of the file. The settings are
  `KYBERWARE_EDGE_MEMORY`, and `edge.resources.limits.memory` with Helm. With less memory, an edge node can refuse the
  next refresh of the file, or the file itself. See "GeoIP database that is too large" in the section Security.
- **Limits of the edge nodes and of the management API:** compare them with your traffic, also if you have only
  one replica. With Valkey, one network and one API key now get the configured limit. Before, one replica
  permitted it two times, and each further replica permitted it one time more. See "exact rate limits" in the
  section Changed.
- **`Kyberware:RateLimits:EventsBurstLimit`:** if you set it to less than 100, set it to 100 or more. Otherwise, the
  control plane does not start, and its log names the setting. `Kyberware:RateLimits:EventsPerNetworkPerMinute` must be
  `0` or at least as large. With a smaller value, an Android app or an iOS app with more waiting events could not send
  any of them.
- **Public address of the clients:** make sure that the control plane sees the public address of each client of the SDKs.
  The limits of `/v1/resolve`, `/v1/resolve-link`, and `/v1/events` now also apply to clients without a public address.
  All these clients of a tenant share 20 times the limits of one network. With a wrong configuration, one client can use
  these limits up, and all others then get HTTP `429`.
  - Each proxy in front of the control plane must send `X-Forwarded-For`, and `Kyberware:Control:Network` must trust it.
    `deploy/docker-compose.yml` and the Helm chart have these settings for their own proxy. If you have one more proxy,
    see "Proxy" in [Rate Limits](README.md#rate-limits).
  - With Docker Compose, your domains must have no AAAA record. The network of the Compose file has only IPv4, so the
    services see each visitor with IPv6 as the Docker gateway.
- **Your own server that relays calls of the SDKs:** `/v1/resolve-link` now has a limit for each network, as `/v1/resolve`
  and `/v1/events` have. The three limits now also apply to a server with a private address, which gets 20 times their
  values. If this is not sufficient for all your users, raise the three limits together. See "limits for each caller
  network" in the section Added.
- **Proxy in front of the control plane:** if your proxy removes answer headers that it does not know, let
  `Kyberware-Api-Version` pass. The CLI client needs this header. If your proxy limits the size of a request, permit 64
  MiB for the path `/api/v1/links/bulk`. For ingress-nginx, the Helm chart does this (see "large bulk imports" in the
  section Fixed). If you made an Ingress of your own for this path, remove it before the upgrade, because ingress-nginx
  refuses a second one for the same host and path.
- **A PostgreSQL role of your own for the control plane:** do this step only if `kyberware-control` signs in to PostgreSQL
  with a different role than `migrate`. The control plane made the analytics tables, so they belong to this role, and the
  database migration ends with an error that has the words `must be owner of` or `because this belongs to the role`.
  1. Name the role in the configuration, as "Database Roles" in `README.md` describes: the migration gives the
     control plane its rights only when it knows the role.
  2. Immediately before the upgrade, sign in to the database of Kyberware as a superuser. List everything that the role of
     the control plane owns, with the two `SELECT` statements of [Objects of a Service](README.md#objects-of-a-service).
     Do not omit the `SET search_path` in front of them.
  3. Look for an object in the two lists that `1.0.0-a3` did not make. The control plane of `1.0.0-a3` made no rule, and
     only these objects: the tables `click_rollup_*`, `install_rollup_*`, `attribution_quality_daily`,
     `analytics_rollup_state`, and `analytics_retention_runs`, their sequences, and the function
     `kyberware_platform_of(text, text)`. If you do not know a different object, look at it, and drop it.
  4. Then run `REASSIGN OWNED BY <role of the control plane> TO <role of migrate>;`. It gives each object in the list to
     the role of `migrate`. If your managed service has no superuser, use an administrator, and first run
     `GRANT <role of the control plane>, <role of migrate> TO CURRENT_USER;`.
  5. If the role of the control plane is a member of the role of `migrate`, also run
     `REVOKE <role of migrate> FROM <role of the control plane>;`. The migration refuses such a member, because it can do
     everything that the role of `migrate` can do.

**Operators, during the upgrade:**

- **Upgrade:** do all steps of [Upgrade](README.md#upgrade) (Docker Compose) or of
  [Upgrade a Helm Installation](README.md#upgrade-a-helm-installation). For this version, they include:
  - **Docker Compose:** replace `deploy/docker-compose.yml` with the file of this version, and set
    `KYBERWARE_VERSION=1.0.0-b1` in your `deploy/.env`. The short links do not answer until `kyberware-edge` is ready
    again, usually for some seconds.
  - **Helm:** set the image tags in your values files to `1.0.0-b1`, or to an empty string. Do not use `--reuse-values`,
    because the chart has new values.
  - **Database:** let a running backup (`pg_dump`) end first. The database migration waits for it, and with Docker
    Compose the short links do not answer during this time.
- **Helm:** while the pods of the control plane change, the old release and the new one answer at the same time. Stop
  your own clients of the management API during this time: the old release ignores the new names, and the new one
  refuses the old names. A CLI client can stop with a message about a different release. Run the command again
  after the upgrade.
- **Bundled PostgreSQL of the Helm chart:** its pod restarts one time during the upgrade, because the chart
  adds a volume to it. Until PostgreSQL is ready again, the API and the short links that are not in a cache do
  not answer.
- **Bundled Valkey of the Helm chart:** its pod restarts one time, because it gets a password. Its cache is empty after
  that, and the services fill it again.
  - While the pods change, some of them cannot sign in to Valkey. They then work as during an outage of Valkey: the short
    links continue to work, but the consent form of the interstitial does not.
  - If your cluster applies network policies, only the edge and control pods of the release can then connect to Valkey. If
    a pod of your own uses this Valkey, add it to `valkey.networkPolicy.extraIngress`.

**Operators, after the upgrade:**

- **CLI client:** install the CLI client `1.0.0-b1` before you run the first command. The control plane refuses the CLI
  clients `1.0.0-a1`, `1.0.0-a2`, and `1.0.0-a3`, and most commands of the new CLI client refuse an older control plane.
  Both messages say what to install. If you have scripts with the CLI client, also read "CLI client" in the section
  Changed.
- **Removed configuration keys:** delete the six keys that the section Removed names. They have no effect
  anymore.
- **Alerts:** check the ones that use one of these values:
  - the HTTP status of a request for a path that does not exist. It is `404` now, and not `401` or `403`;
  - the HTTP status of a request whose network has no check of a key left. It is `429` now, and not `401`;
  - the HTTP status of a request to the SDK routes whose body does not arrive in time. It is `408` now, and not `413`;
  - the metrics `kyberware_resolve_duration` and `aspnetcore.rate_limiting`. Their values change (see "exact rate
    limits" in the section Changed);
  - the label `actor` of the metric `kyberware_abuse_quarantines_total` (see "actor in the audit log" in the section
    Fixed);
  - the metric `kyberware_attribution_rejected_total` with the label `outcome="network_rate_limited"`. It counts more
    requests now (see "`POST /v1/resolve-link`" in the section Changed);
  - the log events of the control plane. The events 6302, 6500, and 6501 do not exist anymore. These warnings are new:
    - 5304: see "clients without a public address" in the section Changed;
    - 6210: see "end of an export" in the section Changed;
    - 6307: see "daily partitions after a gap" in the section Fixed;
    - 5621: see "one tenant could stop a job for all tenants" in the section Security;
    - 5651: see "store URL of an application" in the section Security;
    - 5904 and 5905: see "revoked keys" in the section Security;
    - 5908: see "many keys at the same time" in the section Security;
  - the log events of the edge nodes. The warning 1004 has a new text with the network and the host, because the ban is
    for one address on this host. The warning 1018 is new: a complete network has a ban on a host.
- **Address of the clients:** look for the warning 5304 (`came from an address that is not public`) in the log of the
  control plane. If you have no server of your own that relays the calls, this warning means that the configuration of a
  proxy is not complete. See "Proxy" in [Rate Limits](README.md#rate-limits). Each replica writes this warning one time
  after its start, at the first such request.
- **Tools that read the audit log:** new entries of campaigns have the actions `campaign.created`, `campaign.updated`, and
  `campaign.deleted`, and the subject type `campaign`. The stored entries keep the old names, for example
  `template.created`. The new action `app.store_url_removed` says that the nightly check removed a malicious store URL
  from an application. The entry has the URL.
- **Domains that nobody verified, with more than one tenant:** an active domain stays active. But a tenant whose DNS TXT
  record proves the host can now take it, also from an active domain. Tell the owners of your tenants to protect their
  domains: `kyberware domains get <domain>` shows the record, and `kyberware domains verify <domain>` checks it.
  `kyberware domains list` shows `active, ownership not verified` for each domain without the proof.
- **Domains with a host that starts with `www.`:** the control plane now removes each `www.` at the start of a host.
  Before, a host with three or more of them kept at least one. The edge node does not serve such a domain anymore. Look
  for these domains, and tell the tenants to register the host without `www.`:

  ```sql
  SELECT tenant_id, host::text FROM domains WHERE host::text LIKE 'www.%';
  ```

- **Your own daily job for the partitions:** if you have one, write both numbers in its two calls:
  `kyberware_click_events_maintain(7, 180)` and `kyberware_sdk_events_maintain(7, 180)`. If you have different numbers,
  keep them. A call without numbers still works, but see "database migration" in the section Security.
- **Database roles (recommended):** an existing installation continues to use one PostgreSQL role for all
  services. Give the edge node and the control plane roles of their own, as "Database Roles" in `README.md`
  describes. A person who takes control of an edge node can then not read keys, installations or clicks, and
  cannot change a short link. If the edge nodes read from a replica, this is only true when they use their own
  role for the replica too. With the bundled PostgreSQL of the Helm chart, the API does not answer for some
  minutes during this change. Without Valkey, no short link answers either. With Valkey, only the short links
  that are not in its cache do not answer.
- **Log of Caddy (Docker Compose):** when a service does not answer, Caddy writes the request into its log: the address
  of the visitor, the URL with its query string, and the headers, also a key in `X-Api-Key` or `X-Kyberware-Sdk-Key`.
  The upgrade does not replace your `deploy/Caddyfile`, so correct it yourself. Do these steps in the `deploy`
  directory:
  1. Count the lines with a key, because step 4 deletes this log:
     `docker compose logs caddy | grep -c -E '"X-(Api-Key|Kyberware-Sdk-Key)"'`. Write the number down.
  2. In `Caddyfile`, add these lines below `admin localhost:2019`. If a site of yours has a `log` with options of its
     own, it needs the same filter.

     ```text
       log {
         format filter {
           request>remote_ip delete
           request>client_ip delete
           request>uri regexp "\?.*" ""
           request>headers delete
           error regexp "->\S+" "->hidden:"
         }
       }
     ```

  3. Check the file: `docker compose run --rm --no-deps caddy caddy validate --config /etc/caddy/Caddyfile`. The output
     must have the line `Valid configuration`.
  4. Run `docker compose up -d --no-deps --force-recreate caddy`. The short links do not answer for some seconds.
  5. If the number of step 1 is not 0, or if you also keep the log in a different system, replace each API key that a
     client of yours sends in `X-Api-Key`: create a new key, and revoke the old one. The CLI client and the SDKs do not
     use these two headers. An SDK key is in each copy of your app, so you do not have to replace it.
- **Long values and full domains of an older release:** the new limits do not change them. The edge nodes still read a
  long value, and they serve the association files of a domain with more than 100 applications. But some domains with
  very many applications can together take the memory of an edge node. If you do not know all tenants of your
  installation well, look for such values and domains. Open the database as in
  [Erase an Old Installation ID](README.md#erase-an-old-installation-id), and run this statement:

  ```sql
  SELECT tenant_id, 'app' AS kind, bundle_id AS name FROM apps
  WHERE length(store_id) > 255 OR length(custom_scheme) > 255
     OR length(team_id) > 10 OR length(appclip_bundle_id) > 255
     OR cardinality(cert_fingerprints) > 100 OR cardinality(play_signing_fingerprints) > 100
  UNION ALL
  SELECT tenant_id, 'domain', host::text FROM domains
  WHERE EXISTS (SELECT FROM jsonb_each_text(default_og) WHERE length(value) > 2048)
  UNION ALL
  SELECT tenant_id, 'domain with more than 100 apps', host::text FROM domains
  WHERE (SELECT count(*) FROM app_domains WHERE domain_id = domains.id) > 100;
  ```

  The tenant can send a shorter value in a `PATCH` of the application or of the domain, and it can remove the domain
  from applications. As the instance operator, you can suspend the tenant.
- **Statistics that stopped:** if the statistics of your old release stopped, you need no step. "Statistics and lifetime
  of the data" in the section Fixed says how to see this in the log. Every 5 minutes, the control plane does up to six
  of the missing days. Every 6 hours, it deletes a part of the click events and SDK events that are too old. With many
  missing days, this can take one day.
- **Scripts for the backup and the restore:** compare them with [Backup and Restore](README.md#backup-and-restore).
  - `pg_restore` needs the option `--no-privileges`. Before it, run `docker compose up -d --wait postgres`, because a
    new database needs some seconds for its first start.
  - The check with `pg_restore --list` also accepts a file without its end. `README.md` has a second command, which
    reads the complete file.
  - A backup from before you moved your changes to `docker-compose.override.yml` does not have them. Write them into
    this file before you start the stack from such a backup.
- **Privacy notice of your installation:** if you use a GeoIP database, compare the notice with this: Kyberware never
  writes an IP address to the database, but it takes the country and the region of a click from the address.
  `KYBERWARE_IP_STORAGE` does not remove them. The behavior did not change, but the old manual did not say it.
- **ClickHouse provider (experimental):** if you stream the changes of PostgreSQL to ClickHouse, use the new
  `row_version` of the attributions in [docs/clickhouse-sync.md](docs/clickhouse-sync.md). Run your daily job for the
  partitions with the role that owns the tables, by default `kyberware`. The role of the control plane cannot do it.

**Your own clients of the API, and webhook endpoints:**

- **Your own clients of the management API (`/api/v1/*`):** prepare these changes now, and use the changed clients
  only with the new control plane. `1.0.0-a3` ignores the new names without an error, and this release refuses
  the old names. These steps are not about the SDK routes (`/v1/*`).
  1. Rename the query parameters: `domainId` to `domain_id`, `campaignId` to `campaign_id`, `isActive` to `is_active`,
     `includeArchived` to `include_quarantined`, `includeDeleted` to `include_deleted`, `includeRevoked` to
     `include_revoked`, `subscriptionId` to `subscription_id`, `includePayload` to `include_payload`, and
     `intervalSeconds` to `interval_seconds`. Do not send `onlyActive` anymore. Without `onlyActive=true`, the answer of
     `GET /api/v1/webhooks` also had the removed webhooks. If your client needs them, send `include_deleted=true`. If
     you generate a client from the OpenAPI document, four path parameters have new names too: `link_id`, `report_id`,
     `key_id`, and `install_id`. Before, they were `linkId`, `reportId`, `keyId`, and `installId`. The paths of these
     four parameters do not change. Other paths change: see "Routes and members of the management API" below.
  2. Read each list to its end. A page has 50 items if you do not send `limit` (at most 200). If the answer has
     `next_cursor`, send this value as `cursor` with the same filters. Do not use `total`: it does not exist
     anymore.
  3. Read `items` in the answers of `GET /api/v1/webhooks` and `GET /api/v1/webhooks/deliveries`. Before, these
     answers were arrays.
  4. Send only parameters and members that the OpenAPI document has. For example, do not send a full answer back
     in a `PATCH`.
  5. If your control plane has a time zone of its own (`TZ`), write `Z` or an offset in each time that a client sends. A
     time without them is UTC now. Before, a time in a body, and `from` and `to` of a report, were in the time zone of
     the control plane.
  6. If a client reads the `type` of an error, compare it with "errors" in the section Changed.
  7. Compare the values that your clients send with "values that are not valid" in the section Changed. Also compare the
     size of their requests with "size of a request" there.
- **Routes and members of the management API:** change each client of yours that uses one of these. The section Changed
  has the details.
  - `/api/v1/links/templates` is now `/api/v1/campaigns`. A `PATCH` does not clear the members that it leaves out
    anymore. To clear a member, send `null`.
  - `GET /api/v1/analytics/clicks` and `GET /api/v1/analytics/installs` are now `GET /api/v1/analytics/timeseries`. The
    parameters and the answer are the same.
  - In the answer of `GET /api/v1/analytics/breakdown`, read `values` in place of `value`. Send the dimension
    `ab_bucket` in place of `ab_variant`, also to `GET /api/v1/analytics/export`. Without `limit`, an export of a
    breakdown has up to 100,000 rows now, and not 500.
  - `GET /api/v1/links/{id}/simulate` is removed. Send `POST`, and send the browser in `user_agent`, not in `ua`. In
    the answer, `trace` has a new form, and `matched_rule_id` is absent when no rule matched.
  - `snapshot` in the answer of `GET /api/v1/links/{id}/versions` has a new form.
  - `target_url` of a short link can be absent in an answer: when only its routing rules have a target. Before, it was an
    empty text.
  - `min_app_version` of an application is removed. A request with this member gets HTTP `400`.
- **Clients that register or change applications:** expect HTTP `422` with the type `unsafe-target` from
  `POST /api/v1/apps` and `PATCH /api/v1/apps/{id}`. The member `errors.store_url` has the reason. Before, a `store_url`
  with a wrong syntax got HTTP `400`.
- **Your own clients of `POST /api/v1/domains`:** read `is_active` in the answer. With more than one tenant, a new domain
  is inactive until its DNS TXT record exists. Publish the record of `ownership_txt_host` and `ownership_txt_value`, and
  then call `POST /api/v1/domains/{id}/verify-ownership`.
- **Code `dns.private_address`:** the check of a domain (`POST /api/v1/domains/{id}/verify`) and `dns_codes` of the
  webhook event `domain.verification_failed` do not have it anymore. Use `dns.unresolved`, which now means both cases.
- **Many reports or exports at the same time:** let your client handle HTTP `429` of `GET /api/v1/analytics/*` and
  `GET /api/v1/exports/tenant`. Wait for the number of seconds in `Retry-After`, and then send the request again. A tenant
  can now have 4 reports, one statistics export, and one export of its data at the same time. See "limits for reports and
  exports" in the section Changed.
- **Your own client that downloads an export:** let it read the answer without long pauses, and delete a file whose
  download broke off. The control plane now closes the connection to a client that takes less than 64 KiB per second on
  average. See "end of an export" in the section Changed.
- **Your own client of `GET /api/v1/analytics/stream`:** when a stream ends, connect again, and stop when the answer is
  `401`. A stream now also ends when its key or token is not valid anymore, or when its tenant is not active.
- **`null` in a `PATCH` of the management API:** `null` clears a member now. Before, it changed nothing. If a client of
  yours sends `null` for a member that must not change, leave the member out. Look at `consent_mode_override` of a
  domain first: `null` removes the stricter consent mode of the domain, and then the consent mode of the tenant
  applies.
- **Claim codes on your own server:** the route is now `POST /api/v1/claim-codes`. The API key needs the role `editor`,
  `admin`, or `owner`. If the key has scopes, give it `links:write` and `links:read`: `1.0.0-a3` needs the second one,
  so this key works with both releases. Make the key before the upgrade, and change the path during the upgrade. If
  your proxy does not send `/api` to the control plane on the host that your server calls, use the host of the control
  plane.
- **Your own clients of the management API:** start the changed clients when all parts of the control plane have the
  new release. A `cursor` that a client stored before is not valid anymore. Read the list from the start.
- **Generated clients of the API:** if you generate a client from the OpenAPI document, generate it again and compile
  your program. The document has more facts now, so the types of the client can be different. These names are new:
  `ListCampaigns`, `GetCampaign`, `CreateCampaign`, `UpdateCampaign`, and `DeleteCampaign` (before: `ListLinkTemplates`,
  `GetLinkTemplate`, `CreateLinkTemplate`, `UpdateLinkTemplate`, and `DeleteLinkTemplate`), `GetAnalyticsTimeSeries`
  (before: `GetClickAnalytics` and `GetInstallAnalytics`), `SimulateLink` (before: `SimulateLinkFromBody`),
  `CampaignResponse` (before: `LinkTemplateResponse`), `CreateCampaignRequest` and `UpdateCampaignRequest` (before:
  `LinkTemplateRequest`), and `LinkVersionResponse` (before: `LinkVersionSummary`). `IssueClaimCode` has the tag
  `Claim codes` (before: `SDK`).
- **HTTP `429` in place of `401`:** when your network has no check of a key left, the management API and the SDK routes
  answer with `429` now. They do the same when the control plane checks too many different keys at the same time. Nobody
  checked the key, so it can be correct. Wait for the number of seconds in `Retry-After` (60 or 10), and then send the
  request again with the same key.
- **Your own client of `POST /v1/resolve`:** if a server or an app of yours calls this route without an SDK of
  Kyberware, let it send the consent of the user in each request (`consent.attribution`). Without this consent, the
  answer has no match anymore, also when one is stored. The SDKs already do this.
- **Apps that open a screen with the answer of `resolve()` after a short link opened the app:** correct this before the
  upgrade of the control plane, also in an app with an old SDK. In the consent mode `aggregate_only`, the default,
  `resolve()` does not give a match with the type `direct_open` anymore. Use the link that the SDK gives to your app, or
  `resolveLink()`.
- **Your own client of the SDK routes:** send an `install_id` without white space, control characters and slashes. The
  values `.` and `..` are not permitted either. The SDKs of Kyberware send a UUID, so they need no change. If your
  client sent such an identifier before, see [Erase an Old Installation ID](README.md#erase-an-old-installation-id).
- **Your own client of `POST /v1/events`:** give each event a `ts` with milliseconds, and do not change it when you send
  the event again. The control plane then counts the event only one time. Two equal events with the same `ts` in two
  different requests also count only one time. Send the request again when you get no answer, or when the answer is
  `408`, `429`, or `5xx`.
- **Login hints without our SDKs (`POST /v1/login-hints`):** if a client of yours calls this route itself, read `accepted`
  first. `expires_at` is absent when `accepted` is `false`. A call with `url` can now get HTTP `429` for one more reason:
  the network named too many unknown slugs. Send the request again after the time in `Retry-After`. See
  "`POST /v1/login-hints`" in the section Changed.
- **Webhook endpoints that check `v2` of `Kyberware-Signature`:** `v2` now signs `<t>.<webhook ID>.<body>`. Before, it
  signed `<t>.<body>`. An endpoint that checks `v1` needs no change.
  - **Webhook ID:** it is the `id` in the answer to `POST /api/v1/webhooks`, in lower case and with hyphens. For a webhook
    that you already have, `kyberware webhooks list --json` shows it. Store it in your endpoint. Never take it from the
    request, also not from `subscription_id` of a test event.
  - **Before the upgrade:** let your endpoint accept both forms, first the new one and then the old one. During the
    upgrade, deliveries of both forms can arrive.
  - **After the upgrade:** remove the old form when you do not go back to `1.0.0-a3` anymore.
  - [Webhook Signing Keys](README.md#webhook-signing-keys) has an example.
- **Webhooks:** if your endpoint checks the payload with our JSON schemas, load the new schemas. The old ones refuse a new
  member, and a later release can add one. Also make sure that your endpoint ignores a part of `Kyberware-Signature` and a key
  of `/.well-known/jwks.json` that it does not know. A later release can add them. See
  [Webhook Signing Keys](README.md#webhook-signing-keys).
- **Webhook `attribution.created`:** if your endpoint refuses old deliveries, let it use the time in
  `Kyberware-Signature` and not `occurred_at`. After a direct open, `occurred_at` is now the time at which the device
  opened the link, and it can be up to 30 days old.
- **Key document (`/.well-known/jwks.json`):** the token key has no `not_before` anymore. If your webhook endpoint reads
  this document with code of its own, make sure that it accepts a key without this member. The keys for the signatures
  of webhooks do not change.

**Scripts with the CLI client:**

- **Scripts with the CLI client:** remove the option `--min-version` of `apps add` and `apps edit`, and write the
  dimension `ab-bucket` in place of `ab-variant`. Check the scripts that read the output of `links test`,
  `links versions`, `stats breakdown`, or `stats summary`. The section Changed has the new forms.
- **Scripts that start `kyberware login --device` without a terminal for the input:** add `--audience <audience>` if the
  audience of your server is not its address. Without it, the command ends with exit code `2`.
- **NDJSON files for `kyberware links import`:** the control plane refuses some rows that `1.0.0-a3` accepted (see
  "CLI client" in the section Changed). If a script of yours makes such files, check one of them with `--dry-run`
  before the next import.
- **Scripts that read an export:** the CSV and Parquet files of a breakdown have the column `values` in place of `value`,
  and the new last column `values_truncated`. They have up to 100,000 rows without `--limit` (before: 5,000). The archive
  of `kyberware export` has the layout `2.0` (see "archive of a tenant" in the section Changed).

**Apps and websites with an SDK, when you update the SDK:**

- **SDKs:** update the SDKs in your apps and on your website. The ones of `1.0.0-a1` to `1.0.0-a3` continue to work with
  this version, but only the new ones apply all [consent rules](docs/sdk-consent.md) on the device. The sections Changed
  and Fixed have the details.
- **Install commands of the SDKs:** you do not have to build a package of an SDK from the source anymore. The guides have
  the new commands: [Web](sdk/web/README.md#install), [Android](sdk/android/README.md#install), and
  [iOS](sdk/ios/README.md#install). In your Android project, replace `mavenLocal()` with the folder that the guide names.
- **Websites that install the Web SDK as a package:** the package is now `@magors/kyberware-web`. Before, it was
  `@kyberware/web`. Do these steps when you update the SDK:
  1. Run `npm uninstall @kyberware/web`.
  2. Install the new package, as the [guide](sdk/web/README.md#install) says.
  3. In your source code and in the settings of your build, replace `@kyberware/web` with `@magors/kyberware-web`.

  The data in the browser and the object `Kyberware` of the script tag keep their names. Thus a visitor keeps the
  installation ID and the consent.
- **Websites with the build for a script tag (`kyberware.global.js`):** the attributes `data-endpoint`, `data-sdk-key`,
  and `data-banner` must be on the script tag that loads this file. Remove `type="module"` from this tag. If a tag manager
  adds the script, make sure that it keeps the attributes. See [Start the SDK](sdk/web/README.md#start-the-sdk).
- **iOS apps that use `KyberwareMatchType.none`:** write `KyberwareMatchType.noMatch` when you update the SDK. Look for
  `.none` in your source code, because the compiler does not stop at each place:
  - `answer.matchType == .none` is always `false` now. The compiler gives only a warning.
  - `deferredLink?.matchType == .none` compares with `nil`, before and after the update. It is `true` only while there is no
    answer. The compiler does not give a warning anymore.
- **Names in the SDKs:** when the build of your website or your app does not find a name of the SDK anymore, see the
  section Removed. When the build stops at a deprecated name, see the section Deprecated.
- **Android apps that do not set `linkHosts`:** do these steps when you update the SDK. `handleIntent()` of the new SDK
  returns only an `https` link on one of the `linkHosts`. Without them, it returns `null`, and the log has a warning.
  1. Call `linkHosts()` in the configuration with the hosts of your short links, for example `go.example.com`. Without this
     call, your app opens no screen from a short link, and the SDK does not report the link.
  2. If your app also opens screens from other links, for example of your website, read `intent.data` for them, and check it
     with a `DeepLinkAllowlist`. Do not add their hosts to `linkHosts`, because the SDK reports each link on these hosts
     without a consent.
- **Android apps that set `linkHosts`:** each entry must be a host name, without `https://`, a port, or a path. With a wrong
  entry, `build()` of the new SDK throws a `KyberwareException.Configuration`, and your app can end at its start.
- **Android apps with more than one process:** start the SDK only in the main process. Each process has its own copy of
  the consent decision. See [Start the SDK](sdk/android/README.md#start-the-sdk).
- **Claim code and login key in an app:** before your app gives one of them to `resolve()`, it must give the attribution
  consent of the user to the SDK. Without this consent, the Android SDK and the iOS SDK do not send them anymore. The
  control plane already ignored them in this case.
- **Login key:** check how you make the key for `recordLoginHint()` and `resolve()`. It is a secret of the account. Only
  your server can make it, as an HMAC with a secret key that is in no app and on no page. Your server gives it only to the
  person who is signed in.
  - A plain hash of an e-mail address or of a user number is not sufficient, because each person can calculate it.
  - Change the key on your website and in your app at the same time. A login hint with the old key finds no match for the
    new one, but it is valid for only 24 hours.
- **Apps with deferred deep links:** call `resolve()` again when the user gives the attribution consent. Without this call, a
  deferred deep link opens only at the next start. Do not open a screen for a match with the type `direct_open`: your app
  opened this screen already, when the user opened the short link. The sample apps now do both.
- **Apps that act on a match:** when the user withdraws the attribution consent and agrees again, `resolve()` gives the
  same match one more time, now also in the Android SDK. If your app must not act two times on one match, keep a note of
  your own. Also keep the check of `cachedLink` (Android) or `deferredLink` (iOS) before `resolve()`. A match from an
  older SDK is stored already and has no note, and without this check the app would act on it again after the update. The
  guides of the [Android SDK](sdk/android/README.md#deferred-deep-links) and of the
  [iOS SDK](sdk/ios/README.md#deferred-deep-links) name this case, and their sample apps show it.
- **Privacy details of an iOS app:** the privacy report of Xcode now says that Device ID, Product Interaction, and Other
  Usage Data of the SDK are linked to the user. Compare the privacy details of your app in App Store Connect with this
  report. Other Usage Data is the device signals, and the SDK sends them only with `.probabilistic` in
  `deferredStrategies`. If your app gives a login key to the SDK, update the control plane before the app. An older control
  plane stores a hash of this key, and the privacy report does not name it. The update does not delete the hashes that are
  stored already. To delete them, see "login key of `POST /v1/resolve`" in the section Changed.
- **iOS apps that iOS can start before the first unlock after a restart of the device**, for example for a VoIP push:
  call `Kyberware.configure(_:)` again after the unlock. If an app extension uses the SDK too, give it a
  `storageNamespace` of its own. See [Start the SDK](sdk/ios/README.md#start-the-sdk).
- **Times in the Web SDK:** if your page gives a `ts` to `track()`, `setConsent()`, or `createKyberware()`, write `Z` or an
  offset before you update the SDK. A time without them is UTC now. Before, it was in the time zone of the browser. East
  of UTC, for example in Europe, the local time of a new event is then in the future. The control plane refuses an event
  that is more than 5 minutes in the future. So this event is lost, and the SDK does not report an error.
- **Android apps that call `kyberwareConfig`:** the function is not `inline` anymore. If the compiler refuses a `return`
  or a call of a `suspend` function in its block, move this code in front of the call.
- **iOS apps that give the consent only in the configuration:** give each refusal of a user to `setConsent(_:)`. The SDK
  does not send a refusal that is only in the configuration.
- **Privacy notice of your website:** if it names the data that the Web SDK stores in the browser, correct it. The section
  Changed has the new data ("Web SDK").
- **Websites with login hints:** if your page also calls `resolve()`, give the address of the short link to
  `recordLoginHint()` in `url`. A click counts for one installation only, and the browser is an installation too.
  Without `url`, your app gets no match for the click in `dl_cid`. Also give `url` when your page records the login hint
  immediately after it opens, and one of your custom domains has a stricter consent mode. The edge node stores the click
  only after the redirect. Until then, the control plane refuses a login hint without `url`.
- **Websites that call `resolve({ force: true })`** to find a later click in the same tab: remove this call. The new SDK
  asks for such a click itself, and by default one installation can ask only 5 times in one hour.
- **Websites with their own texts in the smart banner:** set the attribute `lang` of `<html>`. The new SDK marks these
  texts with the language of the page, and not as English.

**If you go back to `1.0.0-a3`:**

- **Database:** `1.0.0-a3`, `1.0.0-a2`, and `1.0.0-a1` work with the database of this version, also after you
  gave each service a database role of its own. A test upgrades an installation of each of these releases,
  goes back, and upgrades it again. Then it gives the services their roles, and goes back one more time. Use
  the procedure [Go Back to the Previous Release](README.md#go-back-to-the-previous-release).
- **Names of settings:** `1.0.0-a3` knows only the old names of the three settings (see "new names of three settings"
  above), and it ignores the new names without a message. If you removed an old name, write it again. `helm rollback` needs
  no step. If you install the old chart with your own values file, use `control.config.allowTenantSelfService` in place of
  `control.config.singleTenant`, because the old chart does not accept the new name.
- **Bundled Valkey of the Helm chart:** `helm rollback` also brings back the Valkey without a password. If you use
  `secrets.existingSecret`, remove `,password=...` from the connection string in your Secret. Then run
  `kubectl rollout restart deployment kyberware-edge kyberware-control`. Until then, the services work without the shared
  cache.
- **Domains, with more than one tenant:** without a value of `KYBERWARE_REQUIRE_DOMAIN_OWNERSHIP_VERIFICATION`, a new
  domain needs no proof in `1.0.0-a3`. A domain that waits for its record stays inactive, and the database needs no step.
  - **Docker Compose:** set the value `true` before you go back.
  - **Helm:** `helm rollback` brings back your old value of `control.config.requireDomainOwnershipVerification`. If it was
    not `true`, install the old chart again with the value `true`. If you install the old chart with your own values file,
    replace an empty value, because this chart accepts only `true` or `false`.
- **Rate limits:** `1.0.0-a3` permits a multiple of each limit again (see "exact rate limits" in the section Changed). Its
  Compose file does not read the three new variables. If you changed these limits, set
  `Kyberware__RateLimits__ResolvePerNetworkPerMinute` and `Kyberware__RateLimits__EventsPerNetworkPerMinute` for
  `kyberware-control` in `docker-compose.override.yml`. With Helm, `helm rollback` needs no step. If you install the old
  chart with your own values file, first remove `control.config.rateLimits`, because the old chart does not accept it. The
  limits of `1.0.0-a3` for the SDK routes do not apply to clients with a private address.
- **Database roles:** `1.0.0-a3` works with the new database, so you do not need the backup from before the
  upgrade. It uses one PostgreSQL role for all services again. The new variables in `deploy/.env` then have no
  effect, and you can keep them. `helm rollback` needs no step. If you install the old chart with your own values file, first
  remove `externalPostgres.controlConnectionString`, `externalPostgres.edgeConnectionString`,
  `secrets.keys.postgresControlConnectionString`, and `secrets.keys.postgresEdgeConnectionString`, because the old chart does
  not accept them. But if your `docker-compose.override.yml` gives
  the services roles of their own (external PostgreSQL server), first set the role that owns the tables for
  `kyberware-control` and `kyberware-edge` again. With a role of its own, the control plane of `1.0.0-a3` does not
  compute the statistics and does not delete old events, and the edge node shows no claim code.
- **Clients of the management API:** also go back to your old clients, and to the CLI client `1.0.0-a3`. The old control
  plane ignores the new names without an error. For example, it answers `GET /api/v1/links?domain_id=…` with the short
  links of all domains. Most commands of the CLI client `1.0.0-b1` notice this and stop, but some do not, for example
  `keys create`.
- **Claim codes on your own server:** also go back to the path `POST /v1/claim-codes`. A key with scopes needs
  `links:read` there.
- **Webhook endpoints that check `v2`:** `1.0.0-a3` signs `<t>.<body>` again. Let your endpoint accept both forms as long
  as you can go back.
- **CLI client, single sign-on:** the CLI client `1.0.0-a3` works with the profiles of this version, and it asks no
  question about the audience. After it writes the profiles, for example at a sign-in, the new CLI client asks again.
- **Campaigns, applications, and versions:** the database needs no step. `1.0.0-a3` can read each campaign and each
  version of a short link, and the applications still have their old `min_app_version`. For `1.0.0-a3`, `null` in a
  `PATCH` means "no change" again.
- **Consent mode `off` of a domain:** `1.0.0-a3` again stores a `link_open` with a URL on this domain, without link and
  URL, when no short link has the slug, when the domain is switched off, or when the URL has no slug.
- **Match after a withdrawal:** `/v1/resolve` of `1.0.0-a3` gives a stored match again to a request without the
  attribution consent, and also in the consent mode `aggregate_only`. Without this consent, the SDKs of `1.0.0-b1` do
  not give the match to the app, but the older ones can do it.
- **Events and keys of the SDKs:** the database needs no step. `1.0.0-a3` stores repeated events again. It answers with
  HTTP `413` to a request of more than 128 KiB, and also to a request that arrives slowly. When a network has no check
  of a key left, it answers with `401` again.
- **Statistics:** the statistics of `1.0.0-a3` can stop again (see "statistics and lifetime of the data" in the section
  Fixed). The next upgrade corrects this, and you need no step.

### Added

- **Management API, version:** each answer of `/api/v1/*` has the header `Kyberware-Api-Version: 1`. The value is
  the major version of this API.
- **OpenAPI document:** the document has all that a client needs. For each route, it has the query parameters (before,
  most of the ones of the analytics routes were missing), the credential, the scope, the role, and each answer with its
  problem types. It also has the headers `Idempotency-Key`, `Idempotency-Replayed`, `Kyberware-Api-Version`, and
  `Retry-After`, the permitted values and the defaults of the parameters, the limits of a request (the longest text and
  the most items of a list), and the extension members of an error. Kyberware takes these facts from its own code. The
  integration tests compare each answer with the document, and send each permitted value and each limit.
- **Management API, answers:** an application has `play_signing_fingerprints`, a domain has `default_og`, and the answer to
  a new API key has `scopes`. Before, you could set these values, but not read them.
- **Management API, bulk import:** the answer to a repeated import has the header `Idempotency-Replayed: true`. When the
  first import still runs, the `409` has the `reason` `in_progress`.
- **Management API, `values_truncated`:** a row of `GET /api/v1/analytics/breakdown` has `values_truncated` with the value
  `true` when `values` does not have all amounts. Otherwise, the member is absent. A row has at most 200 amounts, and a
  report has at most 100,000. The currencies of ISO 4217 come first, and then the largest amounts. The CSV and Parquet
  files of `GET /api/v1/analytics/export` have the column `values_truncated` at the end.
- **Control plane (`kyberware-control`), deprecated routes:** when a later version replaces a route, the old route works until
  the next major version. Each of its answers has the headers `Deprecation` and `Link`, and the log event 5907 names each
  tenant that uses it. No route is deprecated in this version.
- **Database roles for the services** (#23): the edge node and the control plane can sign in to PostgreSQL with
  roles that have only the necessary rights. The edge node reads short links, domains, apps and tenants, and
  writes clicks and claim codes. The control plane cannot change the schema, and cannot change or delete an
  entry of the audit log. The database migration gives both roles exactly these rights at each run, and takes
  each other right on the tables away from them. When a role has a right through `PUBLIC` or through another
  role, the migration writes a warning. With Docker Compose, it also creates the roles.
  - Docker Compose: `KYBERWARE_CONTROL_DB_USER`, `KYBERWARE_CONTROL_DB_PASSWORD`, `KYBERWARE_EDGE_DB_USER` and
    `KYBERWARE_EDGE_DB_PASSWORD`. They need the `deploy/docker-compose.yml` of this release.
  - Helm: `externalPostgres.controlConnectionString` and `externalPostgres.edgeConnectionString`, or
    `secrets.keys.postgresControlConnectionString` and `secrets.keys.postgresEdgeConnectionString` with an
    existing Secret. The chart stops with an error when you set the first two values and an existing Secret, but
    no names of keys. For the bundled PostgreSQL: `postgresql.auth.controlPassword` and
    `postgresql.auth.edgePassword`.
  - `README.md` has the procedures for Docker Compose, for an external PostgreSQL server, and for the bundled
    PostgreSQL of the Helm chart. It also says how to use a read replica and PgBouncer.
- **Control plane (`kyberware-control`), limits for each caller network:** the limits of the SDK routes for one network
  (`/24` or `/48`) are in the deployment files. With Docker Compose, set `KYBERWARE_RESOLVE_PER_NETWORK_PER_MINUTE` (600),
  `KYBERWARE_LINK_RESOLVE_PER_NETWORK_PER_MINUTE` (600), and `KYBERWARE_EVENTS_PER_NETWORK_PER_MINUTE` (6,000). With Helm,
  set `control.config.rateLimits`. The value 0 switches a limit off. All clients of a tenant without a public address
  share 20 times these values. For a server that relays calls, raise the values and do not use 0: without the limit of
  `/v1/resolve-link`, each person who has an SDK key can test any number of slugs.
- **CLI client (`kyberware`), `login`:** the option `--audience` has the audience that the server must name for single
  sign-on. It answers the new question about the audience (see "single sign-on" in the section Security), and it includes
  `--sso`.
- **CLI client (`kyberware`):** `domains history` has the option `--limit`, for up to 5,000 results.
- **CLI client (`kyberware`), `links edit`:** `--starts-at ""`, `--expires-at ""`, and `--template ""` remove the value
  from a short link.
- **CLI client (`kyberware`):** `apps get` shows the Play signing fingerprints, and `domains get` shows the default Open
  Graph values. `apps edit --play-signing-fingerprints` saves nothing when the application already has these values.
  `keys create` always shows the scopes of the new key. Before, it did not know them with `--json`, or when it could not read
  the list of the keys.
- **Packages of the SDKs:** each release has the Web SDK (`magors-kyberware-web-<version>.tgz`) and the Android SDK
  (`kyberware-sdk-android-<version>-maven.zip`) as signed files. npm installs the Web SDK from this file.
  The Android SDK is a Maven repository in an archive, with the sources and the documentation. The Web SDK is not on npm
  yet. ([#22](https://github.com/MAGORS-organisation/Kyberware.NET/issues/22))
- **Consent rules of the SDKs:** [docs/sdk-consent.md](docs/sdk-consent.md) says what the SDKs store, send, and delete
  when the user gives or withdraws a consent. The rules are the same for the three SDKs.
  ([#61](https://github.com/MAGORS-organisation/Kyberware.NET/issues/61))
- **Android SDK and iOS SDK:** `Kyberware.deleteLocalData()` stops the SDK and deletes everything that it keeps on the
  device, also the installation ID. Call it when the user withdraws a consent that your app needs for this ID. In the
  Android SDK, it has the parameter `context`.
- **Android SDK:** `Kyberware.track()`, the name that the other SDKs have.
- **SDKs, problem codes:** the lists of the three SDKs have `payload-too-large` and `internal-error`.
- **Tests of each release:** before a release is published, the release workflow compares a visit of a short link with
  the previous release. It also upgrades an installation of each of the last three releases with the procedures of
  `README.md`, goes back, and upgrades it again. A slower visit, a failed upgrade, or a failed load test (k6) stops the
  release, also a pre-release. The page of the release has the results in the section "Gates".
  `tests/load/accepted.json` names each change that is worth its cost, with its reason. You do not have to do anything.
  `CONTRIBUTING.md` says how to run the tests.

### Changed

- **Stable interfaces:** from this version, the API, the webhooks, the public routes of the edge node, the configuration
  keys, and the public classes and functions of the SDKs change only by the rules in
  [docs/api-stability.md](docs/api-stability.md). An interface that must go works until the next major version. But a
  later release can add or lower a limit for the number of requests. It can do this only for a route that has the status
  `429` in the OpenAPI document. Thus a client must handle this answer.

#### Management API and webhooks

- **Management API, names:** all query and path parameters are in snake_case. "Your own clients of the API" at the start
  of this version has the list. `include_quarantined` replaces `includeArchived`, because it adds the quarantined short
  links and not the archived ones. The spelling must be exact.
- **Management API, strict requests:** `/api/v1/*` refuses a query parameter or a member that the route does not
  have. It also refuses a name that is there two times, and a parameter that has no effect on the requested
  report. The answer is HTTP `400` with the type `validation-failed`. `errors` has each parameter with a wrong name
  or form. For a body, it can have only the first wrong member. Before, a typing error gave a wrong result without
  a sign. The SDK routes and `POST /abuse-reports` ignore an unknown member as before. `POST /abuse-reports`
  refuses a member that is there two times.
- **Management API, lists:** each list has pages, with `limit` (1 to 200, 50 by default), `cursor`, and `next_cursor`.
  Before, most lists had no pages, and some of them ended at a fixed size and did not say so. `GET /api/v1/webhooks` has
  only the active webhooks. With `include_deleted=true`, it also has the removed ones and the ones that were registered
  with `is_active: false`. Before, it had all of them, except with `onlyActive=true`.
- **Management API, values that are not valid:** each of these values gets HTTP `400` with the name of the
  parameter or of the member:
  - a `limit` or an `interval_seconds` outside its range, and a `cursor` that is not from this list. Before, you
    got the nearest permitted value, or the first page again;
  - a time in a different form than `2026-12-24T18:00:00Z` or `2026-12-24T19:00:00+01:00`, for example with a space in
    place of `T`, with the offset `+01`, or a date alone. The seconds, their fraction, and the offset are optional;
  - an empty `from`, `to`, `campaign_id`, `include_bots`, or `limit` of a report. Before, it was the same as an absent
    one;
  - a value of `include_bots` that is not `true` or `false`, for example `1`;
  - a `country` of a report that is not a code of two letters, and an unknown `platform`. Before, the report was
    empty;
  - a time of a report outside the years 1970 to 9998;
  - an unknown `platform` or `channel` of a simulation. Before, it was the same as `unknown`;
  - a text of a simulation (`POST /api/v1/links/{id}/simulate`) that is too long: a `user_agent` with more than 4,096
    characters, a `click_id` with more than 128, and a `country`, `region`, `language`, `os_version`, or `app_version`
    with more than 64;
  - a `link_id` of a claim code that is not only digits, for example with a sign or with white space. A path with such an
    identifier of a short link gets HTTP `404`;
  - a `click_id` of a claim code that is not from your installation, for example with a typing error. Before, each text got
    a code. The app that redeemed it got a match with the confidence `1.00` and without a short link, and the reports
    counted the installation as attributed;
  - a `bundle_id`, a `team_id`, or an `app_clip_bundle_id` of an application with a wrong form, for example with a space.
    The CLI client already refused the first two. The edge node publishes them, and iOS refuses the association file of the
    whole host because of one malformed entry. A `team_id` is stored in capitals;
  - a domain that your tenant does not have, in `domain_id` of a new short link or in `domain_ids` of an application (see
    below);
  - a value in a routing rule that is not exactly one of its names, for example `"action": 0`, `"action": "Web"`,
    or `"action": "AppOrStore"`. Send `web` or `app_or_store`. The archive of a tenant and a `snapshot` have these names
    now, also for older data. If you saved one of them from `1.0.0-a3` or an earlier release, correct the spelling
    before you send such a rule;
  - an empty `Idempotency-Key`. Before, the control plane ignored it, so a repetition was not safe. A bulk import
    also refuses a key with more than 255 characters now, as each other route does. Send a shorter key;
  - `null` for `scopes` of a new API key, because a key without scopes can do all that its role permits;
  - `null` for `target_url` of a new short link that has routing rules or a campaign. Send an empty text;
  - `null` for a UTM parameter, and `null` in a list of a campaign, for example in `tags`. Before, the control plane
    stored it, and each answer had it too. An answer omits a UTM parameter, a tag, a rule, or a value in the condition of
    a rule that is stored so, also an answer to an SDK. The target URL had an empty parameter before, and now it has none;
  - an empty text and `null` in `cert_fingerprints` or `play_signing_fingerprints` of an application. Before, the
    control plane left it out. So a `PATCH` with only such an item removed all fingerprints, and the App Links of the
    application did not verify anymore. The error for a wrong fingerprint now has the name of its list;
  - a `store_id` or a `custom_scheme` of an application with more than 255 characters, and a list with more than 100
    fingerprints. Before, they had no limit;
  - a `title`, `description`, `site_name`, `type`, or `twitter_card` in `og` or `default_og` with more than 2,048
    characters. The image URL already had this limit;
  - a `title` of a short link with more than 2,048 characters, and a `description` or a `change_note` with more than 4,000;
  - more than 32 UTM parameters of a short link or a campaign, and a UTM parameter with more than 255 characters in its name
    or its value. For a new short link, the parameters of its campaign count too;
  - a `target_url` or a `deeplink_path` of a campaign with more than 2,048 characters, more than 32 tags, a tag with more
    than 64 characters, and more than 50 routing rules. Before, only a new short link with these values was refused;
  - routing rules of a short link or a campaign with more than 64 KiB of JSON together, and a `referrer_template` of a short
    link with more than 2,048 characters;
  - a `url` of a webhook with more than 2,048 characters, now also with
    `Kyberware:Webhooks:AllowPrivateDestinations=true`.

  A longer value that an older release stored stays as it is, and you can still change the other members. But a new short
  link does not get such a value from its campaign: the answer is `400`. Then shorten the value of the campaign.
- **Management API, size of a request:** a body of `/api/v1/*` can have at most 1 MiB. A larger one gets HTTP `413` with the
  type `payload-too-large`. Before, only a request with an `Idempotency-Key` had this limit, and most other ones could have
  30,000,000 bytes.
  - A new webhook can have 32 KiB, as before. A claim code can have 32 KiB too. Before, it could have 128 KiB
    (`Kyberware:Attribution:MaxRequestBytes`).
  - A bulk import can have 64 MiB (before: 30,000,000 bytes). As before, it has at most 10,000 rows
    (`Kyberware:Control:BulkMaxRows`) and 262,144 characters for each line. A larger import without a `Content-Length`
    ends at the limit: the last line of the answer has the error `payload-too-large`, and the short links of the rows
    before it exist. Before, the answer broke off.
  - An abuse report (`POST /abuse-reports`) can have 128 KiB (before: 30,000,000 bytes). Its `url` can have 8,500
    characters, and its `reporter_email` 320. Before, these two texts had no limit.
- **Management API, applications of a domain:** a domain can have at most 100 applications. A `POST` or a `PATCH` that
  gives it a further one gets HTTP `409` with the type `quota-exceeded`, and nothing changes. Before, there was no
  limit. A domain that has more applications keeps them. You can still change and delete them, and remove the domain
  from them.
- **Management API, `store_url` of an application:** `POST /api/v1/apps` and `PATCH /api/v1/apps/{id}` check a new
  `store_url` as the `target_url` of a short link, with the same answer. A URL that is not safe gets HTTP `422` with the
  type `unsafe-target`. Examples are a URL without a public address and a URL on the blocklist of the operator. Before,
  the control plane checked only the syntax, and the answer was HTTP `400`. A `PATCH` with the stored value does not check
  it again.
- **Domains, proof of the ownership:** `KYBERWARE_REQUIRE_DOMAIN_OWNERSHIP_VERIFICATION`
  (`Kyberware:Control:RequireDomainOwnershipVerification`, Helm `control.config.requireDomainOwnershipVerification`) can
  be `true`, `false`, or empty. Empty is the new default (before: `false`). A new domain then needs the DNS TXT record as
  soon as the installation has more than one tenant.
  - A suspended tenant counts, and a deleted one does not. With `KYBERWARE_SINGLE_TENANT=true` and an empty
    `KYBERWARE_INSTANCE_TENANT_ID`, no domain needs the record.
  - The rule also applies when somebody switches a domain on. An active domain stays active. In a
    `PATCH /api/v1/domains/{id}`, `"is_active": true` for an active domain needs no proof anymore. Before, the answer was
    `409` when the proof was necessary.
- **Domains, host of a different tenant:** a tenant whose DNS TXT record proves the host gets it from each domain that
  nobody verified. This also applies to an active domain, and with each value of the setting. The other domain becomes
  inactive, and its host ends with `.invalid`. One thing still prevents this: a short link in quarantine on a domain that
  visitors used. If the control plane does not find the record, the `409` answer `domain-taken` names it in
  `ownership_txt_host` and `ownership_txt_value`, now with each value of the setting.
- **Management API, host of a domain:** the control plane removes each `www.` at the start of the `host`. Before, it
  removed at most two of them. The host can then belong to a domain that exists, and the answer is HTTP `409` with the
  type `domain-taken`.
- **One answer for a host without a public address:** two cases have the same answer now: a host that does not resolve,
  and a host with an address that is not public. This applies to a target URL, to the registration of a webhook, to a
  delivery and its test, and to the check of a domain. The text is
  `The host does not resolve, or not all of its addresses are public.` The reason is only in the log of the control plane:
  look for `is not a permitted destination` (log events 5920, 5921, and 5922).
- **Webhook event `domain.verification_failed`:** `takeover_risk` can now also be `true` when a host that served before
  has only an internal address. It is `false` for a host that still answers over HTTPS.
- **Time without an offset:** a time without `Z` and without an offset is UTC in each request, also in the ones of the
  SDKs. Before, such a time in a body, and in `from` and `to` of a report, was in the time zone of the control plane.
  The containers have the time zone UTC. So nothing changes in the control plane if you do not set `TZ`. The Web SDK now
  also reads the `ts` of an event and of a consent as UTC. Before, it used the time zone of the browser, and sent this
  different time to the control plane.
- **Management API, `PATCH`:** each resource has the same rule. An absent member does not change. `null` clears the
  member. Another value replaces it, also a full list or object. The OpenAPI document says which members permit `null`.
  - You can now clear `starts_at`, `expires_at`, and `campaign_id` of a short link.
  - A member that must have a value refuses `null` with HTTP `400`: `target_url` and `is_active` of a short link,
    `is_default` and `is_active` of a domain, `name`, `consent_mode`, and `status` of a tenant, `name` of a campaign,
    and `team_id` of an iOS application.
  - `null` for `routing_rules` of a short link leaves only the default rule to `target_url`.
  - An empty text still clears a text.
  - The audit entries `link.updated`, `campaign.updated`, `app.updated`, and `domain.updated` name the members of the
    request in `fields`, also the ones that it cleared. Before, only `link.updated` had this list. If the consent mode
    of a domain changes, `domain.updated` also has `consent_mode_override_from` and `consent_mode_override_to`. The
    value is `none` when the domain has no consent mode of its own.
- **Control plane (`kyberware-control`), errors:** each cause has one problem type
  (`https://kyberware.net/problems/…`):
  - HTTP `401` is `unauthorized`, and `403` is `forbidden`. A body or a parameter that the control plane cannot
    read is `validation-failed` with `errors`. Before, these errors had a type of RFC 9110.
  - A body that is too large is `payload-too-large` (`413`), also on the SDK routes. A row above the maximum of a
    bulk import has this type too. The quota of webhooks is `quota-exceeded` (`409`), and not `rate-limited`.
  - A path that does not exist is `not-found` (`404`) with the `reason` `unknown_path`. A wrong method is
    `method-not-allowed` (`405`), and a wrong `Content-Type` is `unsupported-media-type` (`415`). Before, all of
    them were `401` or `403`. This is also true for `/openapi/v1.json` and `/scalar/v1` when they are off.
    `POST /api/v1/webhooks` did not need a `Content-Type` before. It needs `application/json` now, as each other
    route with a JSON body.
  - A failure of the control plane is `internal-error` (`500`). An error has only `trace_id`, and not `traceId`.
  - A client that does not accept JSON, for example a browser, gets the same document.
- **Management API, short links:** a new short link without a target and without rules gets the type
  `validation-failed` for `target_url`. Before, the error was about a rule that the client did not send. The same is true
  for a `PATCH` that removes the rules of a short link without `target_url`.
- **Management API, short links without `target_url`:** a short link can have its target only in its routing rules. Then
  its answers have no `target_url`. Before, the member was an empty text, and a `PATCH` refused this text. A `PATCH` now
  accepts an empty `target_url` together with routing rules that have a target, as a `POST` does.
- **Management API, new short link with an unknown `domain_id`:** the answer is HTTP `400` with the type
  `validation-failed` and the name of the member, as for an unknown `campaign_id`. Before, it was `404`. A row of a bulk
  import has this type too.
- **Management API, unknown domain in `domain_ids` of an application:** the answer is HTTP `400` with the type
  `validation-failed` and the place of the domain, for example `domain_ids[1]`. Nothing changes then. The answer is the
  same for a domain of a different tenant. Before, the control plane ignored such an identifier. So a `PATCH` with only
  one wrong identifier removed all domains of the application, and its short links did not open the app anymore.
- **Management API, campaigns:** the routes are `/api/v1/campaigns`, because a short link has a `campaign_id`. Before,
  they were `/api/v1/links/templates`. `PATCH` changes only the members in the body. Before, it replaced the full
  campaign. In a `POST`, an empty `target_url` or `deeplink_path` is the same as an absent one. In a `PATCH`, an empty
  text clears the member. If a `PATCH` has a new `target_url` and no `routing_rules`, a default rule that goes to the old
  target goes to the new one, as for a short link. Each answer has `og`, which is `{}` for a campaign without Open Graph
  values. Before, it was absent.
- **Management API, claim codes:** `POST /api/v1/claim-codes` replaces `POST /v1/claim-codes`. It needs the role
  `editor` or higher, and `links:write` if the key has scopes. Before, the role `viewer` and `links:read` were enough,
  although the route stores a code. An unknown member in the body gets HTTP `400`. Now all routes below `/v1` are for
  an SDK key.
- **Management API, simulation of a short link:** `trace` has one object for each routing rule, with `rule_number`,
  `rule_id`, `result` (`matched`, `not_matched`, or `not_evaluated`), and `reason`. For a rule that did not match,
  `reason` is the name of the member in `when`, for example `platform`. `detail` is an English sentence for a person.
  It can change in each release, so use `reason` in a program. Before, `trace` was a list of sentences.
  `matched_rule_id` is absent when no rule matched. Before, it was an empty text. `url` is absent when neither the rule nor
  the short link has a web URL. Before, it was only a query string. When the rule that matches has no URL to send the client
  to, `decision` is `not_found`, because the edge node answers `404`. `deeplink_path` is absent when `decision` is `blocked`
  or `not_found`, because this client gets nothing.
- **Management API, versions of a short link:** `snapshot` has the members of `GET /api/v1/links/{id}`, also for a
  version that an earlier release stored. Thus a client can send the values of a version back, for example its routing
  rules. Before, `id` was a number, `routing_rules`, `utm`, and `og_meta` were texts that held JSON, and some values
  had a spelling that the API refuses, for example `AppOrStore`. `snapshot` is absent when the control plane cannot
  read one of the stored values.
- **Management API, time series:** `GET /api/v1/analytics/timeseries` replaces `GET /api/v1/analytics/clicks` and
  `GET /api/v1/analytics/installs`, which gave the same answer. The answer does not change.
- **Management API, A/B buckets:** the dimension `ab_bucket` replaces `ab_variant`, because its keys are the numbers of
  the buckets and not the names of the variants. The keys do not change.
- **Management API, amounts in a breakdown:** `values` replaces `value`. It has one amount for each currency, up to 200,
  for example `[{"currency":"EUR","value":120.5000},{"value":3.0000}]`. Before, `value` added the amounts of different
  currencies. The values that an app sent without a currency code of three letters are in an amount without `currency`.
  The CSV export has the column `values` with one text, for example `EUR=120.5000;unknown=3.0000`. The Parquet export has
  a list of amounts. Both files also have the new column `values_truncated` at the end (see the section Added).
- **Management API, analytics:** a breakdown has at most 5,000 rows, and an export at most 100,000. No setting
  changes these numbers. Without `limit`, an export of a breakdown had 500 rows before. It now has up to 100,000. If
  you want fewer rows, send `limit`.
- **Management API, limits for reports and exports:** all tenants share the database connections and the memory of a
  replica, so these limits apply to each replica. No setting changes them:
  - **Reports:** a tenant can have 4 at the same time, and a replica 12. At most 2 of the 4 are counts of the statistics
    streams. A report counts for its tenant until the client has the complete answer. A request above the limit waits up
    to 10 seconds, and at most 16 requests of a tenant can wait. After that, the answer is HTTP `429` with the type
    `rate-limited` and `Retry-After`.
  - **Statistics exports (`GET /api/v1/analytics/export`):** a tenant can have one at the same time, and a replica 2.
  - **Exports of a tenant (`GET /api/v1/exports/tenant`):** a tenant can have one at the same time, and a replica 8. With
    `Kyberware:Persistence:MaxPoolSize` below 32, a replica has fewer places.
  - A second export of the same tenant gets HTTP `429` at once. When other tenants use all places of the replica, a
    request waits up to 30 seconds before it gets this answer.
- **Management API, end of an export:** the control plane closes the connection of `GET /api/v1/analytics/export` and
  `GET /api/v1/exports/tenant` in these cases, and writes the log event 6210. The client then gets an error and not a
  complete file:
  - The client is too slow. After the first 30 seconds, it must take at least 64 KiB per second on average. The time of
    the database queries does not count.
  - A statistics export takes longer than 15 minutes, or an export of a tenant takes longer than 30 minutes.
  - The key is revoked or expired, the token of a person is expired, or the tenant is not active.
  - An error occurs, for example when the connection to the database breaks. Before, a client of HTTP/1.0 could take a
    part of the file for the complete one.
- **Management API, `GET /api/v1/analytics/stream`:** a stream ends when its key is revoked or expires, when the token of
  a person expires, and when the tenant is not active anymore. Before, it ended only after 30 minutes. `interval_seconds`
  is now the time from the end of one count to the start of the next one.
- **Management API, archive of a tenant (`GET /api/v1/exports/tenant`, `kyberware export`):** the layout is `2.0`, and
  `schema_version` in `manifest.json` has this number. A member that the API has too now has the same name and the same
  value in the archive.
  - New names: `og` in `links.ndjson` (before: `og_meta`), `app_clip_bundle_id` in `apps.ndjson` (before:
    `appclip_bundle_id`), and `referrer` in `installs.ndjson` (before: `raw_referrer`).
  - New members: `domain_ids` in `apps.ndjson`, `ownership_verified_at` in `domains.ndjson`, and `has_reporter_contact` in
    `abuse_reports.ndjson`.
  - `routing_rules`, `og`, `utm`, `default_og`, `branding`, `settings`, `verification_log`, `evidence`, and `metadata` are
    JSON objects or lists, for example `"utm":{"utm_source":"mail"}`. Before, each of them was a text that held JSON.
  - `campaigns.ndjson` has a member for each value of a campaign: `target_url`, `deeplink_path`, `routing_rules`, `og`,
    `utm`, and `tags`. Before, `utm` had all of them.
  - The routing rules have the names of the API, for example `app_or_store`. You can send them back to the API without
    a change.
  - If the control plane cannot read all of `routing_rules`, `og`, `utm`, or `tags` of a short link or of a campaign, this
    member is there as it is stored.
  - The identifier of a short link is a text, as in the API: `id` in `links.ndjson`, and `link_id` in
    `attributions.ndjson` and `abuse_reports.ndjson`. Before, it was a number, and not each JSON reader can hold it.
  - `target_url` in `links.ndjson` is `null` when only the routing rules have a target. Before, it was an empty text.
    `link_id` and `window_seconds` in `attributions.ndjson` are `null` without a value. Before, they were absent.
  - A UTM parameter without a value is not in the archive, and `apps.ndjson` has no `min_app_version`.
  - `actor_id` in `audit_log.ndjson` is `null` for a quarantine, its end, and a decision about an abuse report. The instance
    operator makes these decisions, and a tenant does not know the keys and the persons of the operator.
  - As before, the archive has no login hints, claim codes, SDK events, webhook deliveries, older versions of short links,
    and results of the domain checks. It also has no short links in quarantine and no revoked API keys. `omissions` in
    `manifest.json` now names each of them, with the reason or the route that has the data. The output of
    `kyberware export` names them too.
  - The text of `omissions` about the clicks said that the export route has the raw clicks. It has only reports, and the
    text now says so.
- **Control plane (`kyberware-control`), display names:** the names of API keys and campaigns have the rule of the
  names of tenants: 1 to 200 characters, without control characters. Other names get HTTP `400` with the name of the
  field. A stored name does not change.
- **Webhooks, JSON schemas:** the schemas permit new members, and new values of `match_type`, because a later release can
  have them. The payloads did not change.
- **Webhooks, signature `v2`:** it signs `<t>.<webhook ID>.<body>`. `v1` does not change. `kyberware webhooks add` shows
  the ID and the signed bytes (see "webhook endpoints that check `v2`" at the start of this version).
- **Control plane (`kyberware-control`), `POST /abuse-reports`:** each answer `202` leaves half a second after the start
  of the request. See "abuse reports, the answer" in the section Security.

#### SDK routes

- **Control plane (`kyberware-control`), `POST /v1/resolve`:** the answer has a stored match only when a new match is
  permitted too. Thus a request without the attribution consent gets no match. The same is true when the tenant, or the
  domain of the link, is in the consent mode `aggregate_only` or `off`. Before, an app got the match back after the user
  withdrew the consent.
  - The match stays stored until you erase the installation, and the answer is not final (`expires_in` is not zero).
    When the user gives the consent again, the answer has the match again.
  - The `direct_open` of a short link that opened the app is a stored match too. Thus `/v1/resolve` does not give it
    anymore in `aggregate_only`, the default consent mode. For the screen of this link, use `resolveLink()` of the
    Android SDK or the iOS SDK, or `POST /v1/resolve-link`. They work in each consent mode.
  - The SDKs of `1.0.0-a1` to `1.0.0-a3` continue to work, because they know this answer. After a withdrawal, they get
    no match from the control plane anymore. But the Android SDKs of these versions keep the match on the device. The
    iOS SDKs keep it too when the app gives the decision only in the configuration. So update the SDK in your apps.
- **Control plane (`kyberware-control`), login key of `POST /v1/resolve`:** the control plane does not store a hash of this
  key with the installation anymore. It compares the key with the login hints, as before, and the match does not change.
  Only a login hint still has a hash, for about two days. After a match, the click identifier connects the installation
  with this login hint. Before, the control plane stored the hash in the consent mode `full` when the user gave the
  attribution consent. It did this also when the domain of the short link had a stricter consent mode. Nothing used this
  hash.
  - A hash that an older version stored stays in the database until you erase the installation, or until a later release
    removes the column. The migration does not delete it, because an update of a large table would hold back some requests.
  - If you want to delete these hashes now, wait until all containers or pods have the new version. Then open the database
    as in [Erase an Old Installation ID](README.md#erase-an-old-installation-id). At a time with few requests, run
    `UPDATE installs SET login_key_hash = NULL WHERE login_key_hash IS NOT NULL;`. If you go back to `1.0.0-a3`, it stores
    such hashes again.
  - With many installations, this statement can take some minutes. Until it ends, the erasure of an installation with such
    a hash waits, and it can fail with HTTP `503`. The same is true for a request of an app that adds a value to such an
    installation, for example the version of the app. The other requests continue.
- **Control plane (`kyberware-control`), `POST /v1/resolve-link`:** one caller network can call this route 600 times per
  minute for each tenant. Before, a client that sent a new `install_id` with each call had no limit. In one minute, a
  network can name 20 different unknown slugs. After that, each further call of this route gets HTTP `429` until the
  minute is over. A slug is unknown when no short link has it. It is also unknown when its short link is switched off, has
  not started, has ended, or is in quarantine.
  - The `link_open` events of `POST /v1/events` count for the same 20 slugs, because an app can read the match of an open
    with `/v1/resolve`. The slugs of `POST /v1/login-hints` count too. A slug counts once in a minute, also when many
    people of the network open the same deleted or ended short link.
  - After 20 slugs, the control plane makes no `direct_open` attribution from a `link_open` of this network until the
    minute is over. It stores the event with its short link as usual, and the answer to the app does not change. The
    statistics count a direct open only by its attribution, so these opens are missing there. The metric
    `kyberware.attribution.rejected` (`kyberware_attribution_rejected_total` in Prometheus) counts each such batch with
    the outcome `network_rate_limited`. With this outcome, it also counts each call of `/v1/resolve-link` that one of
    these two limits refused, and each call of `/v1/login-hints` after the 20 slugs. The refused calls of `/v1/resolve`
    and `/v1/events` had it before.
- **Control plane (`kyberware-control`), `POST /v1/login-hints`:** an unknown slug in `url` now counts for the 20 unknown
  slugs of `/v1/resolve-link`. After these, each call that needs `url` gets HTTP `429` until the minute is over, also for
  a short link that works. The statuses `404` and `202` do not change. The control plane does not refuse a call that needs
  only `click_id`.
- **SDK routes, clients without a public address:** `/v1/resolve`, `/v1/resolve-link`, and `/v1/events` now also have
  limits for these clients. Before, a client behind a proxy that the control plane does not trust had no limit for its
  network.
  - A private address does not tell the clients apart. Thus all these clients of a tenant share 20 times the three limits
    of one network, and 20 times its unknown slugs (400 by default). The value `0` still switches a limit off.
  - For requests of more than 128 KiB, they share 8 of the 32 places of a replica.
  - For wrong claim codes, for `/v1/login-hints`, and for `/v1/resolve-link` without `install_id`, they count as one
    network.
  - One of these clients can use a shared limit up. Only the public addresses of the clients prevent this. The control
    plane writes the warning 5304 into its log when the first such request arrives.
- **Control plane (`kyberware-control`), consent mode `off` of a domain:** `POST /v1/events` refuses each
  `link_open` with a URL on this domain. Before, it stored the event without link and URL when the slug did not
  exist, when the domain was switched off, or when the URL had no slug or was longer than 2,048 characters. The
  counters `accepted` and `rejected` do not tell anymore whether a slug exists on such a domain.
- **Control plane (`kyberware-control`), `install_id`:** the SDK routes refuse an `install_id` with white space,
  control characters or a slash, and the values `.` and `..` (HTTP `400`). An installation with such an identifier
  could not be erased, because `DELETE /api/v1/privacy/installs/{install_id}` reads the identifier from the URL. If
  your own client sent such identifiers, see "Erase an Old Installation ID" in `README.md`.
- **SDK routes, login hints:** the answer of `POST /v1/login-hints` has no `expires_at` when `accepted` is `false`.
  Before, it had the current time. The SDKs need no change.
- **OpenAPI document and SDKs, login key:** the texts of `login_key` in `POST /v1/resolve` and `POST /v1/login-hints`, and
  the guides of the three SDKs, now have one rule: only your server makes the key, as an HMAC with a secret key. Before,
  some texts permitted a hash that the page makes. The control plane cannot check this, and its behavior does not change.

#### SDKs

- **All SDKs:** when the user withdraws the attribution consent while `resolve()` runs, it answers without a match, and
  the SDK does not store the answer. This is also true when the user agrees again in the meantime. Before, the app or
  the page still got the match. In the Android SDK and the iOS SDK, the same is true when the user gives the consent
  while `resolve()` runs. Call `resolve()` again after the user agrees.
- **Android SDK and iOS SDK:** without the attribution consent, `resolve()` gives no match and stores none. It also
  sends no claim code and no login key. The log has a warning when your app gives one of them without the consent.
- **Android SDK, `linkHosts`:** the SDK reports only an `https` link on one of these hosts, and `handleIntent()` returns only
  such a link. With an empty set, the default, it reports and returns no link, and the log has a warning. The iOS SDK already
  reported only such links. Its `handle(url:)` returns each URL.
  - Before, the SDK without `linkHosts` sent the installation ID and the address of each `http` and `https` link, without its
    query, to your control plane. It also did this for the links of other hosts, and after a refusal of each consent. The
    control plane did not store the addresses of other hosts.
  - If the old SDK could not send such a report, for example without a network, the new SDK still sends it at its first
    start.
  - An entry that is not a host name is an error now, for example `https://go.example.com` or `go.example.com:443`. Before,
    it matched no link, and the log did not say so. An entry that starts with `*.` now matches one level of subdomain. The
    iOS SDK already had both rules.
- **Android SDK:** before `Kyberware.initialize()` and after `Kyberware.deleteLocalData()`, the SDK does not run.
  `Kyberware.track()` and `Kyberware.flush()` then do nothing, and a callback of `resolve()` or `resolveLink()` gets the
  exception `KyberwareException.Configuration`. `Kyberware.handleIntent()` returns `null` before the first
  `initialize()` of a process. After `deleteLocalData()`, it returns a link of your `linkHosts` but does not report it.
  Before, these calls threw this exception, and could end the app. The other calls still throw it.
- **iOS SDK, answer without a match:** `KyberwareMatchType.none` is `KyberwareMatchType.noMatch` now. In Swift, `.none` after
  an optional value means `nil`, and not this case. The value that the control plane sends is still `none`.
- **Web SDK, name of the package:** `@magors/kyberware-web` replaces `@kyberware/web`. The list for websites at the start of
  this version has the steps.
- **Web SDK, build for a script tag:** the SDK reads its attributes only from the script element that runs. Before, it
  also used the first script tag of the page with `data-sdk-key`. With `type="module"`, it starts nothing now, also no
  smart banner, and the console shows one warning.
- **Web SDK:** the entry `kyberware.consent` now also has two numbers: how often each consent changed. The entry
  `kyberware.resolve` now also has the click identifiers (`dl_cid`) for which `resolve()` asked in this tab. The SDK does
  not write the entry `__kyberware_probe__` into the storage of the browser anymore. If your privacy notice names these
  entries, correct it.

#### CLI client

- **CLI client (`kyberware`):**
  - These commands show all items: `domains list`, `apps list`, `apps sdk-keys list`, `keys list`,
    `links templates list`, `webhooks list`, and `workspaces list`. Before, `links templates list` ended at 200
    templates, and `workspaces list` at 500 workspaces.
  - A command finds an object of these lists by its name, prefix, or short id on each page. The short id of a delivery
    finds only the newest 1,000 deliveries, and the one of an abuse report the oldest 10,000 of each status.
  - The other lists show a default number of items, and `--limit` shows more: `links versions` up to 500, and
    `webhooks deliveries list`, `abuse reports`, and `abuse queue` up to 10,000. `links versions --version <n>` finds
    each version. Without `--limit`, `domains history` reads 200 results, not 50.
  - `stats export` of a breakdown has up to 100,000 rows without `--limit`.
  - `links import` with an NDJSON file: the control plane refuses rows that `1.0.0-a3` accepted. Examples are a row
    with an unknown field inside `og` or a rule, with `Web` or a number in place of `web`, or with `null` for a UTM
    parameter. Such a row is `failed`, the command imports the other rows, and it ends with exit code `5`. `--dry-run`
    finds these rows before the import.
  - `links import` with an NDJSON file or a CSV file: a row with a text above a new limit is `failed` too, for example with a
    `title` of more than 2,048 characters. `--dry-run` does not find such a row. "values that are not valid" has the limits.
  - A CLI client that is too old for the server ends with exit code `5`. A server that is too old for the CLI
    client, or that does not have the operation, gives exit code `1`.
  - The form of the output with `--json` changes only for `links test`, `links versions`, `stats breakdown`, and
    `stats summary` (see below). Three values change: `og` of a template is `{}` when it has no Open Graph values,
    `target_url` is absent for a short link that has its target only in its rules, and the platforms and channels of
    the rules are as the OpenAPI document writes them, for example `ios`, and not `iOS`.
  - With `--json` and `--output yaml`, the commands of `apps` also have `play_signing_fingerprints`, the ones of
    `domains` have `default_og`, and `keys create` has `scopes`.
- **CLI client (`kyberware`), `apps add` and `apps edit`:** with a domain ID that the workspace does not have, the
  command ends with exit code `3` and changes nothing. Before, it showed only a warning.
- **CLI client (`kyberware`), single sign-on:** if the identity provider gives a token without the audience of the server,
  the CLI client does not send this token to the server anymore. The message names both values, and the exit code is `4`,
  as before. When the CLI client renews a session, it compares with the audience of the last sign-in. After a change of
  the audience, each user must sign in again.
- **CLI client (`kyberware`), `export` and `stats export`:** when another export of the workspace runs, the command waits
  up to 30 seconds and tries again two times. Before, a rate limit ended the command.
- **CLI client (`kyberware`), domains without a proof:** `domains get`, `domains verify`, and `setup` say that a different
  workspace can take the host of an active domain while nobody verified its ownership.
- **CLI client (`kyberware`), apps of a domain:** a domain can have at most 100 apps. For a further app, `apps add` and
  `apps edit` change nothing, show the message of the server, and end with exit code `5`. Without `--domain`, `apps add`
  uses the default domain. If this domain is full, name a different one, or use `--no-domain`.
- **CLI client (`kyberware`), `links templates edit`:** the command sends only the values that you name. Before, it
  sent the full template and could undo a change that somebody else made at the same time. The names of the commands do
  not change.
- **CLI client (`kyberware`), `links test` and `links versions`:** with `--json` and `--output yaml`, `trace` and
  `snapshot` have the new forms of the API, and `matched_rule_id` is absent when no rule matched. Before, it was an empty
  text. `links test --output csv` has the new column `detail`. `result` is `matched`, `not_matched`, or `not_evaluated`
  (before: `no_match` and `skipped`), and `reason` has the value of the API. The A/B variant is only in the table and in
  the output with `--json` and `--output yaml`.
- **CLI client (`kyberware`), conversions in `stats` and `watch`:** with `--link`, `--template`, and `--platform`, the
  conversions are the ones of this selection (see "conversions in the reports" in the section Fixed). Thus the note "not
  conversions" and the warning for `--platform` are gone. If a period with `--link` or `--template` starts more than 30
  days ago, a warning says that old conversions can be missing.
- **CLI client (`kyberware`), `stats`:** `stats breakdown` shows the conversion values for each currency. With `--json`
  and `--output yaml`, each row of `stats breakdown` and each channel of `stats summary` has the list `values` in place of
  `value`. The number of all rows of `stats breakdown` is `row_count`. Before, it was `values`. The CSV output of
  `stats breakdown` has the columns `values` and `values_truncated`, as the export of the control plane. When a row does
  not have all its amounts, the command warns, and `--json` and `--output yaml` have `values_truncated` for this row. The
  dimension `ab-bucket` replaces `ab-variant`.
- **CLI client (`kyberware`), `domains edit`:** an `--og-*` option changes only its own value. Before, it also removed the
  other default Open Graph values.

#### Operation

- **Edge node and control plane, exact rate limits:** with Valkey, all replicas together now permit the configured
  number of requests. Before, each replica permitted this number, and Valkey permitted it one time more. Thus the
  two edge nodes of the Compose file answered 1,800 requests per minute from one network, and not 600. Its one
  control plane answered 1,200 read requests per minute for one API key, and not 600. This change applies to
  short links, QR codes, and the management API. It also applies to abuse reports, which each replica counted for
  itself.
  - If many of your visitors share one address, for example behind the proxy of a company, raise
    `Kyberware:RateLimits:Edge:Resolve:PermitsPerWindow` (600).
  - If a script of yours gets HTTP `429` from the management API, raise the limit of its requests:
    `Kyberware:RateLimits:ReadPerMinute` (600) or `Kyberware:RateLimits:WritePerMinute` (120).
  - `POST /api/v1/links` has a lower limit of its own: `Kyberware:RateLimits:LinkCreatePerMinute` (60), and in the
    first 7 days of a tenant `Kyberware:RateLimits:NewTenantLinkCreatePerMinute` (10). If a script of yours creates
    many short links, raise these values, or use `POST /api/v1/links/bulk` or `kyberware links import`. The bulk
    route does not have this limit.
  - The edge node counts each visit in Valkey. It asks for the limit and for the bans at the same time, so a visit does
    not wait for one more answer. In our measurement, a visit takes 0.04 ms more, and Valkey needs about 30 % more
    processor time. Thus `KYBERWARE_VALKEY_CPUS` is now `0.5` by default. If your `deploy/.env` has the old value `0.25`,
    change it.
  - Without Valkey, each replica counts for itself, as before. When Valkey hangs, a request waits 0.5 s at most
    for its counter. Before, a request of an SDK waited up to 5 s.
  - The metric `kyberware_resolve_duration` does not contain the wait for the bans anymore, so its values can be a little
    smaller. The metrics `aspnetcore.rate_limiting` of ASP.NET Core show each limited request as queued for a short time.
- **Edge node (`kyberware-edge`), slugs that do not exist:** the limit now counts for each address and each domain. The
  numbers did not change: 40 slugs at once, and then 20 per minute (`Kyberware:RateLimits:Edge:NotFound`).
  - Above the limit, only this address gets HTTP `404` for 15 minutes, and only for the short links of this domain.
    Before, the network (`/24` or `/48`) got it for the short links of all domains. With IPv6, an address is a `/64`
    range.
  - A network has a limit of its own for each domain, which is five times as large: 200 slugs at once, and then 100 per
    minute. Above it, the complete network gets HTTP `404` for this domain for 15 minutes. One address alone cannot get
    there.
  - Requests that a browser marks as a part of a web page, for example an image, have limits of their own. The same
    applies to a request that the browser sends before a person opens the link.
  - Requests that a script of a web page sends without a click also have limits of their own. Above them, a page that
    redirects to a short link with a script gets HTTP `404`. A person can still click on the short links.
  - While the edge nodes of `1.0.0-a3` and of this version run together, each version counts for itself.
- **Edge node (`kyberware-edge`), `referrer_template` of a routing rule:** a UTM value with braces is a literal text now.
  Before, the edge node replaced a placeholder in the value of another placeholder. The edge node does not send a `dl_cid`
  pair with more than 500 characters to Google Play anymore, because it does not fit.
- **Control plane (`kyberware-control`), `Kyberware:RateLimits:EventsBurstLimit`:** the smallest value is 100 now,
  because an SDK sends up to 100 events in one request. The control plane does not start with a smaller value.
- **Control plane (`kyberware-control`), limit of a network for `/v1/events`:** a request counts as at least one event
  for each 10 KiB. Before, one event of 128 KiB cost as much as a small one.
- **Configuration, new names:** `KYBERWARE_SINGLE_TENANT` (`Kyberware:Control:SingleTenant`, Helm
  `control.config.singleTenant`), `Kyberware:Edge:Interstitial:AutoRedirectMilliseconds`, and
  `Kyberware:Edge:BotDetection:VerificationTimeoutMilliseconds` replace the old names (see the steps for the upgrade). The
  meaning and the defaults did not change.
- **Helm chart, bundled Valkey (`valkey.enabled=true`):** `valkey.auth.enabled` is `true` by default, and
  `valkey.auth.password` is necessary. The chart stops without it, also with `secrets.existingSecret`. The new values
  `valkey.networkPolicy.allowExternal` (`false`) and `valkey.networkPolicy.extraIngress` let only the edge and control
  pods of the release in. `valkey.auth.existingSecret` works only together with `secrets.existingSecret`.
- **New installations with Docker Compose:** the new `.env.example` names the roles of the two services, so two
  more passwords are required. Without them, `migrate` ends with an error that names the role, and the two
  services do not start. An `.env` file of an earlier release works without a change.
- **Analytics tables:** the database migration creates these tables. Before, the control plane created them at
  each start, and its PostgreSQL role had to own them. The log events 6302, 6500 and 6501 of the control plane do
  not exist anymore.
- **Readiness of the edge node:** `GET /readyz` shows `database: Degraded` when the edge node can sign in to
  PostgreSQL but cannot read the short links, for example because its role has no rights yet. Before, it showed
  `Healthy`. The status of the answer stays `200`.
- **Edge node (`kyberware-edge`), size of its own cache (L1):** this cache takes at most a quarter of the memory limit
  of an edge node. Before, it had no limit. An association file of more than 128 KiB is only in this cache, and not in
  Valkey. The caches forget after 15 seconds, and not after 15 minutes, that a host has no association file.
- **Edge node and control plane, log:** the log does not have a line for each SQL statement anymore. With steady
  traffic, these lines filled the log of a container in less than one day. The messages that the manuals name were then
  gone. To get these lines back, set `Logging__LogLevel__Npgsql` to `Information`.
- **Restore of a backup:** `pg_restore` needs the option `--no-privileges`, because the roles of the services do
  not exist on a new server yet. `README.md` has the new command. The option also omits the rights of the roles
  that you made yourself, for example for ClickHouse. After the restore, give them their rights again.
- **Manuals:** `README.md`, `docs/cli.md`, `docs/sdk-consent.md`, and the guides of the three SDKs have a new order and
  shorter sentences. A procedure ends with a verification, and a warning is directly before its step. A new table has
  all rate limits, and `docs/cli.md` says which role and which scopes a command needs.
  ([#25](https://github.com/MAGORS-organisation/Kyberware.NET/issues/25))
  - These procedures are new: change a setting, add a custom domain, update PostgreSQL, Valkey, and Caddy, change the
    password of the database role that owns the tables, switch on the probabilistic match, restore the database with
    Helm, and remove a Helm installation or the database on an external server.
  - **Your own signing key:** when you remove the variables of an old key, run `docker compose up -d` or `helm upgrade`
    one more time. The old procedure did not say this, and the old key then stayed in `/.well-known/jwks.json`.
  - **Cases that the manuals did not name:** a conversion or a match that comes more than about three hours late can be
    missing in the statistics (`README.md`, "Known Limitations"). After an abnormal stop of the control plane, a
    repeated request can get HTTP `409` (`in_progress`) for 24 hours ("Management API Reference"). "Behavior During an
    Outage" says how long a request waits when PostgreSQL hangs, and when a correct key gets HTTP `429`.
  - **Slugs that do not exist:** an address that opens too many of them gets HTTP `404` for each short link of the domain
    for 15 minutes. The old manual did not say that this includes the short links that exist.

### Deprecated

- **Android SDK and iOS SDK:** use `track()` instead of `trackEvent()` (Android), and `setConsent(_:)` instead of
  `updateConsent(_:)` (iOS). The old names still work, but the compiler gives a warning. If your build treats warnings
  as errors, change the name when you update the SDK.

### Removed

- **Replaced names:** these names have a replacement and do not work anymore: the routes `/api/v1/links/templates`,
  `GET /api/v1/analytics/clicks`, `GET /api/v1/analytics/installs`, and `POST /v1/claim-codes`, the query parameters in
  camelCase, `value` and `ab_variant` of a breakdown, and the old names of three settings. The section Changed has the
  new names.
- **Management API:** `total` in the answers of the lists. It was the number of the items in the answer, and not
  of all items.
- **Management API and CLI client (`kyberware`):** `min_app_version` of an application, and the option `--min-version`
  of `apps add` and `apps edit`. No routing rule and no SDK used the value. To route by the version of an app, use
  `app_version` in a routing rule. The database keeps the column until a later release.
- **Management API:** `GET /api/v1/links/{id}/simulate`. Use `POST`.
- **Management API and webhooks, check of a domain:** the code `dns.private_address`. The code `dns.unresolved` replaces
  it.
- **Control plane (`kyberware-control`), configuration:** `Kyberware:Control:DefaultPageSize`,
  `Kyberware:Control:MaxPageSize`, `Kyberware:Control:MaxLinkVersions`, `Kyberware:Webhooks:MaxDeliveryPageSize`,
  `Kyberware:Abuse:MaxTriagePageSize`, and `Kyberware:Analytics:MaxBreakdownRows`. The limits are now fixed, so
  each client can rely on them.
- **Configuration, `appsettings.json`:** the files do not have `QrPathSuffix`, `SlugSequenceName`, `SlugFeistelRounds`,
  `ApiKeyPrefix`, and `SdkKeyName` anymore. An installation must keep their values, or it loses its short links or its keys,
  so they are not a stable interface. The services still read them. The file of the edge node also had
  `ConnectionStrings:ClickHouse`, which the edge node never read.
- **SDKs:** these names were public, but only the SDKs use them. A page or an app does not need them.
  - **Web SDK:** `buildEventBatch`, `buildResolveRequest`, `collectSignals`, `createTraceparent`,
    `detectChannel`, `detectOsVersion`, `detectPlatform`, `generateInstallId`, `isInAppChannel`, `MAX_EVENTS_PER_BATCH`,
    `parseResolveResponse`, `parseRetryAfter`, `problemCodeOf`, `referrerFromSearch`, `toEventWire`, and the types whose
    names end with `Wire`. Use `detect()` instead of `detectChannel`, `detectOsVersion`, `detectPlatform` and
    `isInAppChannel`, and `KyberwareError.problemCode` instead of `problemCodeOf`. In the build for the script tag,
    `Kyberware.boot` is removed.
  - **iOS SDK:** `KyberwareClock`, `KyberwareSystemClock`, `KyberwareRandomSource`, `KyberwareSystemRandomSource`,
    `UniversalLinkHandler`, `KyberwareUniversalLink`, `KyberwareMatchType.reachableOnIOS`, and each function of
    `KyberwareLog` except `setSink(_:)`. `KyberwareLog.level` stays too.

### Fixed

#### Management API, reports, and webhooks

- **Control plane (`kyberware-control`), conversions in the reports:** a breakdown had no conversion values for the
  events of the SDKs, and the time series and the funnel had `0` conversions with `link_id` or `campaign_id`. The control
  plane looked for a click identifier or a short link in these events, but an app does not know them. Now it finds both
  through the installation and its attribution. A conversion before the click does not count.
  ([#68](https://github.com/MAGORS-organisation/Kyberware.NET/issues/68))
  - An installation without an attributed click has no values in a breakdown, for example in the consent mode
    `aggregate_only` or after a direct open. The time series and the funnel count its conversions for the short link of
    the direct open.
  - The attribution of a direct open now has the time at which the device opened the link: `matched_at` in the archive of a
    tenant, and `occurred_at` in the webhook `attribution.created`. Before, it had the time at which the control plane got
    the event. An SDK sends an open together with the next events, so these conversions looked older than the open. After an
    offline period of the device, this time can be up to 30 days old. If your receiver refuses old deliveries, let it use the
    time in `Kyberware-Signature` and not `occurred_at`.
  - With `link_id` or `campaign_id`, the time series and the funnel do not have the conversions that are older than
    `Kyberware:Privacy:Retention:RawDays` (30 days by default).
- **Control plane (`kyberware-control`), statistics and lifetime of the data:** the job of the statistics could stop for
  all tenants, and no later run corrected this. The control plane then also did not delete the click events and the SDK
  events after 30 days (`Kyberware:Privacy:Retention:RawDays`). Now the job continues, and it also does the days that
  are missing.
  - **Campaign of a short link:** one short link was enough. It got a different campaign or lost it, or somebody deleted
    it while it had a campaign. The job then failed from the next day on. The log had
    `ON CONFLICT DO UPDATE command cannot affect row a second time`.
  - **Many clicks:** after a stop, one run does up to one week. It failed when PostgreSQL needed more than 60 seconds
    for a statement. In our measurement with 50 million clicks per month, it needed 89 seconds. Now a statement can take
    10 minutes.
  - **Settings:** with `Kyberware:Analytics:RollupMaxWindowHours` below 48, the daily statistics stopped without an
    error. When this value was not larger than `Kyberware:Analytics:RollupOverlapHours`, all statistics stopped. Now
    each permitted value works.
  - **Conversions before a stop:** after a stop of more than 30 days, the job lost the conversions of the last hours
    before the stop. Now it keeps them.
- **Management API, installs and conversions in the reports:** an installation can get its match some time after its
  first request. In a report for whole hours or days, it could then count two times. A conversion could count two times
  when a later request was the first one with the platform of its installation. Now each of them counts one time. The
  totals of earlier days do not change.
- **Management API, filter `platform` of the time series and the funnel:** it now also applies to the conversions, with
  the platform of the installation. Before, the control plane applied it only when the numbers came from its daily or
  hourly totals. Thus the same report could have two different numbers.
- **Management API, campaign of a report:** each report counts with the campaign that a short link has now. Before, a
  report from the hourly or daily totals had the campaign from the time of the click. After a change of `campaign_id`, a
  breakdown could then have the clicks and the installs of one short link in two different rows.
- **Management API, analytics:** an export of a breakdown with a `limit` above 5,000 ended at 5,000 rows and did not say
  so. A report with a time at the end of the calendar gave HTTP `500` or `503`.
- **ClickHouse provider (experimental):** no report gave an answer, because the statements had a syntax error. If you stream
  the changes of PostgreSQL to ClickHouse, use the new `row_version` of the attributions in
  [docs/clickhouse-sync.md](docs/clickhouse-sync.md).
- **Management API, short links:** a later page of `GET /api/v1/links` read all short links of the pages before it.
  It is now as fast as the first page, and the last page is not empty anymore.
- **Management API, `null` in a new object:** `null` for `tags` of a short link, and for `cert_fingerprints` or
  `domain_ids` of an application, gave HTTP `500`. It is now the same as an absent member.
- **Management API, versions of a short link:** `created_at` and `updated_at` in `snapshot` were wrong. Version 1 had
  the year 1, and each later version had the time of the change before it.
- **Management API, target of a new short link with a campaign:** if the short link had a `target_url` of its own, the default
  rule from the campaign still sent each visitor to the target of the campaign. Now a default rule that goes to the target of
  the campaign goes to the target of the short link.
- **Management API, new short link with a campaign:** if the control plane does not know all values in the rules of the
  campaign, for example a condition or an action of a later release, the request needs `routing_rules`. Without them, the
  answer is HTTP `400`. Before, the short link got the rules without this condition, or no rule of the campaign, and nothing
  said so.
- **Management API, campaigns:** a campaign with `null` for the `id` or for `then` of a routing rule lost all its other
  values without an error. It now gets HTTP `400`.
- **Management API, stored campaigns:** `1.0.0-a3` accepted `null` for `utm`, and for the `id` or for `then` of a
  routing rule. Then the campaign showed none of its values. With `null` for `utm`, `routing_rules`, and `tags` in one
  request, it showed its target URL as a UTM parameter, and each new short link got this parameter. Now a campaign shows
  its values again. An answer does not have a rule that cannot be read. This rule stays stored until a request replaces
  `routing_rules`, and the archive of the tenant has it.
- **Management API, applications:** when two requests changed different members of one application at the same time,
  the later one could undo the earlier one. Now both changes are stored. Two lists of `domain_ids` are stored one after
  the other.
- **Management API, two deletions at the same time:** the second one of a campaign, an application, or a domain got HTTP
  `500`. It gets `404` now. The same error was possible for an application or a new short link when somebody deleted its
  domain at this moment.
- **Management API, bulk import:** the result of a row that the control plane cannot read had no `ref`, and its text
  had the name of a .NET type. It now has the `ref` of the row, and the text names the member.
- **Management API, bulk import with too many rows:** the import ends at the maximum number of rows, and the last line
  of the answer says so. Many clients read the answer only after they have sent the full body. If such a client needed
  more than 5 seconds for the other rows, it got an error of the connection in place of the answer. Now it gets the
  answer.
- **Management API, bulk import through a proxy:** some proxies, for example Caddy, end a large import over HTTP/1.1
  without a `Content-Length` soon after the first line of the answer. This did not change. The OpenAPI document and
  `README.md` now say what to do: send a `Content-Length`, or use HTTP/2.
- **Management API, single-tenant mode:** with `KYBERWARE_SINGLE_TENANT=true` and `KYBERWARE_BOOTSTRAP_ENABLED=false`, the
  only tenant could suspend or delete itself. After that, no key and no sign-in worked. It now gets HTTP `409` with the type
  `write-conflict`, as the OpenAPI document says. The CLI client already refused it.
- **Management API, API keys:** when a request names a scope more than one time, the new key has it one time.
- **Management API, `Idempotency-Key`:** a repeated request that got an error has the media type
  `application/problem+json` now.
- **Management API, abuse reports:** a `status` in capital letters gave an empty list.
- **Management API, abuse reports:** `resolved_at` is the time at which the report was closed, so only a report that is
  `rejected` or `resolved` has it. Before, each decision wrote a time, also `triaged` and `confirmed`. This is also true for
  the archive of a tenant.
- **Control plane (`kyberware-control`), actor in the audit log:** the entries of some changes had no `actor_id` when an API
  key made the change. These changes are a new or removed webhook, the decision about an abuse report, and the start or the
  end of a quarantine. Now each entry has the identifier of the key. A stored entry does not change. The archive of a
  tenant does not have the identifiers of the instance operator (see "archive of a tenant" in the section Changed).
  - The metric `kyberware_abuse_quarantines_total` counted such a quarantine with the label `actor="system"`. Now the label
    is `operator`. The value `system` is only for a quarantine that the control plane starts itself.
  - **Single sign-on:** the control plane takes the first of the claims `sub` and `oid` that is a UUID. Before, it read `oid`
    only in a token without `sub`. In a token of Microsoft Entra ID, `sub` is not a UUID, so no entry had an `actor_id` for
    a person. The same was true for `changed_by` of a version of a short link. Each of these persons now also has a request
    limit of their own. Before, all of them in one tenant shared one limit.
- **Control plane (`kyberware-control`), answers:** `500` and `503` have the security headers. A client that does
  not accept JSON gets a problem document for a `500` too. On an SDK route, it got a `500` in place of a `400` or a
  `429`.
- **Control plane (`kyberware-control`), `Retry-After`:** each `429` and each `503` with a problem document has this header.
  Before, it was missing when an analytics stream was refused, and in some answers with `503`. A page of a different origin
  can now read the header in the answers of the SDK routes. Before, the browser hid it, and the Web SDK did not know when to
  send its events again.
- **Management API, routing rules in an answer:** the values of `platform` and `channel` are as the OpenAPI document writes
  them, for example `ios`. Before, an answer had the spelling of the request, for example `iOS`. A value of `interstitial`
  that has no name is a text now, for example `"9"`. It was a number, and only `1.0.0-a3` and earlier versions could store it.
- **Management API, routing rules that the control plane cannot read:** a `PATCH` of a different member removed all rules
  of such a short link. Now it leaves the rules as they are stored. A later release can store such rules, for example with a
  new action. A `PATCH` with a new `target_url` needs `routing_rules` in this case, because the default rule cannot follow the
  new target. Without them, the answer is HTTP `400`.
- **Routing rules with a condition of a later release:** you can have such a rule after you go back from a later release,
  and while the pods of two releases run during an upgrade. The edge nodes and the control plane ignored a condition that
  they do not know, so a visitor could get a target that is meant for others. Now such a rule does not match. Only a rule
  with the action `block` applies without the condition, as soon as its other conditions match. If such a rule has no other
  condition, it blocks each visitor of the short link until all edge nodes know the condition.
  - Each answer of the management API has the condition in `when`, and so have a `snapshot` and the archive of a tenant.
    The simulation of a short link names it. The CLI client shows it as `unknown condition`.
  - A request with the condition gets HTTP `400`. Before, a client that sent the rules back removed it, and nothing said so.
- **Routing rules with an action of a later release:** this release cannot read the rules of such a short link, so its edge
  nodes answer `404`. These three cases were different:
  - With Valkey, the edge node answered `503` when a node of the later release had put the short link into the shared cache.
  - An edge node of this release put the short link without its rules into the shared cache. Then the nodes that know the
    action answered `404` too, for up to 10 minutes.
  - `POST /v1/resolve-link` gave the app the deep link, also when one of the rules blocks the device. Now the answer is
    `matched: false`.
- **Routing rules, JSON schema:**
  [`routing-rules.schema.json`](tests/Kyberware.ContractTests/Contracts/routing-rules.schema.json) now agrees with the control
  plane. Before, it permitted a rule that the control plane refuses, for example a `web` action without `url`, or an A/B
  variant with 0 percent. It also refused `null` for `when` of the default rule, and an `id` with more than 64 characters.
  Its descriptions name the checks that a schema cannot do.
- **Regular check of the domains:** a domain can lose its host to a different tenant while the check runs. The control
  plane then stores no result for this domain, and its tenant gets no webhook event about the host.
- **Webhooks, `id` of the payload:** the schemas and the OpenAPI document said that it identifies the delivery. It
  identifies the event, so it is the same for each attempt and for each webhook that gets this event.
- **Webhooks, schema of `domain.verification_failed`:** it did not have the members `dns_codes`, `tls_codes`, `aasa_codes`,
  and `assetlinks_codes`, although a payload can have them.
- **OpenAPI document, texts:** many texts were notes for the developers of Kyberware, and some were not true. Now each text is
  for the developer of a client. For example, the state of a webhook delivery is `pending`, `delivered`, or `dead` (`failed`
  never existed), and the state of a domain check can also be `warning`.
- **OpenAPI document, two changes at the same time:** the texts of `PATCH /api/v1/links/{id}` and
  `POST /api/v1/links/{id}/archive` now name the answer `409` with the type `write-conflict`. It says that another request
  changed the short link at the same time. To send the request again, use a new `Idempotency-Key`.
- **OpenAPI document, media types:** the export of a report, the analytics stream, and the archive of the tenant now have
  their media types.

#### SDK routes and SDKs

- **Match of a web page:** a page that called `resolve()` immediately after the redirect of a short link got no match, and
  the Web SDK kept this answer until the visitor closed the tab. The edge node stores a click after the redirect, normally
  in less than one second. `POST /v1/resolve` now waits for this click until it is two seconds old. You do not need a new
  Web SDK.
- **Control plane (`kyberware-control`), correct keys that got HTTP `401`:** the control plane keeps a checked key in
  memory for 60 seconds. When more than 10 requests of one network came during the next check, the others got `401`,
  also with a correct key. Many phones of a mobile operator share one network. After a `401`, an SDK deletes its waiting
  events, and `resolve()` fails at the first start of the app.
  - Requests with the same key now share one check, so they use only one of the 10 checks.
  - When a network has no check left, the answer is `429` with `Retry-After`, for API keys and SDK keys. The SDKs then
    keep their events and send them later. This also helps apps with an older SDK.
  - When PostgreSQL did not answer, a network also got `401` after 10 requests. Now it gets `503` and `429`.
- **Control plane (`kyberware-control`), events that counted more than one time:** an SDK sends its events again when it
  gets no answer. The control plane stored them again, so one purchase of 100 was 200 in the reports. The Web SDK also
  sent waiting events two times when the visitor opened a second page. Now an event with the same time and the same
  content counts only one time for each installation. This also helps apps with an older SDK.
  - The events that are stored already do not change. An event that `1.0.0-a3` stored, and that an SDK sends again after
    the upgrade, still counts two times.
  - With the analytics consent alone, the Web SDK has a different installation ID at each page load. Thus an event that
    a later page or a different tab sends again still counts one more time.
- **Control plane (`kyberware-control`), full batches that were too large:** an SDK sends up to 100 events in one request,
  and the request could have only 128 KiB. With many properties, it got HTTP `413`, and the SDK deleted these events. Now
  a request to `POST /v1/events` can have 1 MiB. A replica takes at most 32 requests of more than 128 KiB at the same
  time, because they need much memory. From one network, it takes at most 4 of them, and from all clients of a tenant
  without a public address together at most 8. The next ones get `429`, and the SDKs send them again some seconds later.
- **SDK routes (`/v1/*`), requests that arrive slowly:** when a phone lost its network in the middle of a request, the
  control plane answered with HTTP `413` after some seconds, also for a small request. The SDK then deleted the events
  of this request. Now the answer is `408`, and the SDKs send the events again. This also helps apps with an older SDK.
- **Control plane (`kyberware-control`), character U+0000:** a text with this character gets HTTP `400`. Before, most
  routes answered HTTP `500`. An SDK repeats a request after `500`, so one such event could hold back all later
  events of the installation. Now `POST /v1/events` rejects only this event and stores the others.
  - It does the same with an event that has half of an emoji in a text. An app can make such a text when it cuts a
    title itself. Before, the whole batch got HTTP `400`, and the SDK dropped it.
  - It also rejects only the event that is `null`. Before, the whole batch got HTTP `500`. A batch with `null` in place
    of its events gets HTTP `400`.
  - In a bulk import, only the row with this character fails. Before, the import ended there.
  - The public form for abuse reports gives the same answer for each URL. Before, it answered HTTP `500` only
    when the reported link existed.
- **Control plane (`kyberware-control`), long texts with an emoji:** the SDK routes cut the name of an event after 128
  characters and the version of an app after 64. When the cut divided an emoji, the request got HTTP `500`, and no
  event of the batch was stored. Now the cut comes before the emoji.
- **Control plane (`kyberware-control`) and CLI client (`kyberware`), erasure of an installation:** for an identifier
  with a slash, `DELETE /api/v1/privacy/installs/{install_id}` answered HTTP `200` with zeros, as if nothing was
  stored. It did the same for an identifier with white space at its start or end. Now it answers HTTP `400`, and
  `kyberware privacy erase` does not remove the white space anymore. The route and the command accept up to 512
  characters, because a deployment can permit an `install_id` with this length. Before, they accepted 256.
- **Control plane (`kyberware-control`), `POST /v1/resolve`:** the OpenAPI document (`expires_in`) and the `detail` of
  HTTP `429` said that an SDK asks only one time. Now they say that it asks again with new evidence, for example a claim
  code.
- **Web SDK:**
  - Some events could stay in the browser after the visitor withdrew the analytics consent, and the SDK sent them when
    the visitor agreed again. These were the events of an earlier page, and the events of a request that failed while
    the page was hidden. The SDK now deletes them.
  - When `resolve()` got no match, the SDK kept this answer until the visitor closed the tab. If the visitor then opened a
    short link in the same tab, the page did not get the match. Now a new click identifier (`dl_cid`) in the address of
    the page causes a new request. After an answer, the SDK does not ask again for this click. After an error, the next
    call asks again, also on a page without this click. An answer with a deterministic match stays. If your page calls
    `resolve({ force: true })` for this reason, remove this call: by default, one installation can ask only 5 times in one
    hour.
  - Two calls of `resolve()` at the same time sent two requests, for example `autoResolve` and a call of your page. Now
    they share one request and its answer, if they have the same claim code, login key, and referrer.
  - When the storage of the browser was full, the SDK could forget a withdrawal at the next page load.
  - An open tab, and a page that the browser showed again from its back/forward cache, continued with the old decision.
    They now use the decision that a different page stored.
  - When the visitor changed only one of the two consents, the SDK could write an old decision about the other one over
    a newer one from a different tab.
  - A refusal now also deletes the data that a different tab stored. A withdrawal now also deletes the data when your
    page called `destroy()` before.
  - The SDK could send an event two times when the visitor went back to a page, and the next page had sent this event
    already.
  - The smart banner also marked your own texts as English, so a screen reader spoke them with English sounds. Now your
    own texts have the language of the page (`lang` of `<html>`). Set this attribute if your page does not have it. The
    built-in texts stay English.
- **Android SDK and iOS SDK:**
  - When the user gave the attribution consent while the first `resolve()` was running, the answer without a match
    stayed for 30 days, and the install was not matched.
  - An app that gives the consent only in the configuration kept the match and the events of an earlier start after a
    withdrawal, and sent these events. After the user agreed, `resolve()` continued to answer without a match: for 30
    days, or forever when the answer was final.
  - When the storage of the device was full, the SDK could forget a withdrawal at the next start.
- **Sample apps of the Android SDK and the iOS SDK:** they now call `resolve()` again when the user gives the attribution
  consent. Before, a deferred deep link opened only at the next start. They also open no screen for a match with the type
  `direct_open`, because the app opened the screen of this link already. The answer to a claim code can have this type
  too. If you copied this code into your app, make the same two changes.
- **Android SDK:** when the user withdraws the attribution consent, the SDK now deletes the stored match and the install
  referrer. Before, it kept both, and `resolve()` continued to give the match.
- **Android SDK:** an app could hang when its logger waited for a different thread, and this thread called the SDK. An
  app could end when its logger threw an exception that is not a `RuntimeException`, for example an `IOException`.
- **Android SDK:** `resolve()` wrote its files on the thread of the caller, in most apps the main thread. It now writes
  them on a background thread.
- **Android SDK:** an app that calls `okHttpClient()` of `KyberwareConfig.Builder` could not be compiled without its own
  dependency on OkHttp.
- **Android SDK:** an app that calls `kyberwareConfig` could not be compiled with Java 11, the default of the Android
  Gradle plugin, or with an older version ("Cannot inline bytecode built with JVM target 17"). The function is not
  `inline` anymore. Thus a `return` in its block cannot leave the surrounding function, and the block cannot call a
  `suspend` function.
- **Android SDK, first start after a restore of a backup:** the app could go on with the installation ID and the consent of
  the old device. This was possible when the process ended in the middle of this start, or when the storage of the device
  was full. Now the SDK deletes the restored data at each start until all of it is gone. An app that already has the old ID
  keeps it, because the SDK cannot see this anymore.
- **iOS SDK:** after a withdrawal, the next `resolve()` got the stored match from the control plane, and stored it on
  the device again.
- **iOS SDK:** when your app gave no decision, neither to `setConsent(_:)` nor in the configuration, `resolve()` sent a
  refusal with the time of the start. Now it sends no decision then, as the Android SDK does. The answer of the control
  plane is the same. The SDK also does not send a refusal that is only in the configuration, because it looks like the
  default. It still sends a consent from there. Give each refusal of a user to `setConsent(_:)`.
- **iOS SDK, privacy manifest (`PrivacyInfo.xcprivacy`):** Device ID, Product Interaction, and Other Usage Data (the device
  signals) are linked to the user now. The installation ID identifies one installation for a long time. Each event has it,
  and a probabilistic match keeps with it which device signals agreed with the click. Thus all three are personal data, and
  Apple counts personal data as linked to the user. The manifest does not name the login key of `resolve(loginKey:)`,
  because the control plane does not store it anymore. See "login key of `POST /v1/resolve`" in the section Changed.
- **iOS SDK:** when an app called `configure(_:)` again, a request of the first instance could store the old consent
  decision and a match after a withdrawal. The second instance now goes on with the state of the first one, and a
  decision that your app gives to the first one is in force in both.
- **iOS SDK:** when iOS started an app before the first unlock after a restart of the device, the SDK could later write
  over the stored consent decision, the match, and the waiting events. It now reads them after the unlock. Until then,
  it permits nothing that needs a consent. The events wait until the next `configure(_:)` or the next start of the app.
  Before, the SDK sent them with a temporary installation ID.
- **iOS SDK:** when an app used two storage namespaces, a withdrawal of the analytics consent in the first one left its
  waiting events on the device.
- **iOS SDK:** `storageNamespace` cannot be `.` or `..` anymore, because these names put the files outside of the folder
  of the SDK.
- **iOS SDK:** an app could hang when the storage of the device was full, and the log sink of the app
  (`KyberwareLog.setSink(_:)`) read the state of the SDK.
- **SDKs, comments in the source code:** they said that your app must switch the probabilistic match on, and that the default
  of the iOS SDK excludes it. In fact, only the administrator of Kyberware switches this method on or off. The options
  `probabilisticSignals` (Android and Web) and `.probabilistic` (iOS) only decide whether the SDK sends device signals. If
  your app acts on each match, check `isDeterministic` first.
- **SDKs:** the name of the copyright holder in the licence files of the SDKs is now the same as in `NOTICE`.

#### CLI client

- **CLI client (`kyberware`), end of a command** (#69): a command could hang after its output. This was possible when
  the server offered HTTP/3, as Caddy does, and a network interface came or went at this moment, for example because
  Docker started a container. The CLI client does not use HTTP/3 anymore. An older CLI client does not work with this
  control plane, so install the new one. While your server still has an older version, set
  `DOTNET_SYSTEM_NET_HTTP_SOCKETSHTTPHANDLER_HTTP3SUPPORT=false` for the old CLI client.
- **CLI client (`kyberware`), rate limit:** `links list` with many short links stopped at the rate limit of the
  server. A command that reads a long list now waits for up to one minute and then continues. When you resume
  `links import --from firebase`, it does the same. Before, it always stopped if more than about 600 rows were
  `unknown`.
- **CLI client (`kyberware`), `links import`:** a row with only half of an emoji in a text ended the command with an
  error of .NET and without a report. Now only this row is `invalid`.
- **CLI client (`kyberware`), full disk:** when a command could not write its result to a file, it ended with an error of
  .NET. An example is `kyberware links list --json > links.json` on a full disk. Now a message gives the reason, and the exit
  code is `1`. The file is then not complete. A change that the command made before stays.
  - `links import` ended after its first batch of rows and wrote no report. Now it sends all rows and writes the report. The
    exit code is `1` here too.
  - A message that the command cannot write to standard error, for example with `--verbose 2> log.txt`, does not stop the
    command anymore. It does not change the exit code.
- **CLI client (`kyberware`), help texts:** some texts were not complete or not true.
  - `webhooks test`, `webhooks remove`, and the option `--webhook` say that you can also write the host of the URL. A host
    without a dot, for example `n8n` or `localhost`, now works too. Before, the CLI client refused it.
  - Only the `edit` commands say that an empty value removes the old one. `links create` and `links templates create` said
    it too.
  - `links qr --size` names its default (`512`), and says that a PNG can be smaller.
  - `watch --stop-after` names its limits, 10 seconds and 30 days. `watch --country` and `watch --platform` say which numbers
    they change.
  - `apps remove` says that the attributions of the app go too.

#### Operation

- **Helm, new installation with the bundled PostgreSQL (`postgresql.enabled=true`)** (#67): the control plane and the
  edge nodes start before the migration job. They now work without a restart after the job has ended.
  - **Control plane (`kyberware-control`):** it creates the first tenant and its bootstrap owner key by itself, within
    about 30 seconds after the job has ended. Before, it wrote one error and gave up. Nobody could sign in until
    somebody restarted it.
  - **Edge node (`kyberware-edge`):** it serves the short links also when it got a request before the job had ended.
    Before, such an edge node answered `503` for each short link until its next start, also after a restart of the
    control plane.
- **Helm chart, large bulk imports:** ingress-nginx refuses a request of more than 1 MiB by default, and a batch of
  `kyberware links import` can have 8 MiB. Such an import failed with an HTML page of the Ingress controller. With
  `ingress.controller: nginx`, the chart now has the Ingress `<release>-bulk-import`, and with `ingress.controlHost`
  also `<release>-control-bulk-import`. They permit 64 MiB, and only for the path `/api/v1/links/bulk`. If you set
  `nginx.ingress.kubernetes.io/proxy-body-size` yourself, your value also applies to them.
- **Control plane (`kyberware-control`), start while PostgreSQL does not answer:**
  - The control plane tries again until PostgreSQL answers. Before, it gave up after about 30 seconds. It then did not
    know the instance operator until the next start, unless `KYBERWARE_INSTANCE_TENANT_ID` names it, and the owners of
    the tenant `default` could not manage the tenants.
  - The first run of each background worker waits until PostgreSQL answers and the tables exist. Before, the worker
    skipped this run, and the next one came only after its interval, for example 6 hours later for the refresh of the
    GeoIP database.
  - On a new database, the control plane computes the statistics and deletes old events without a restart. Before, both
    failed until its next start, and some reports answered `500`.
  - A server that accepts connections and then does not answer, for example PgBouncer without PostgreSQL, no longer stops
    the control plane. Before, this was possible when the connection string had a `Timeout` shorter than
    `Kyberware:Workers:LockTimeoutSeconds` (10 seconds by default).
  - While the control plane waits, its log gives the reason once, and then every 5 minutes. You do not have to
    restart it. Only a change of the configuration needs a new start, for example a new value of
    `secrets.bootstrapOwnerKey` or `KYBERWARE_BOOTSTRAP_INITIAL_API_KEY`.
- **Control plane (`kyberware-control`), connections of the reports:** without `Maximum Pool Size` in
  `ConnectionStrings:Postgres`, the pool of the reports has 16 connections, as `deploy/postgres/postgresql.tuning.conf`
  assumes. Before, it had 100. A smaller value than 3 counts as 3, because the reports share the pool with two background
  jobs.
- **Control plane (`kyberware-control`), generated bootstrap owner key (`Kyberware:Bootstrap:ExportKeyPath`):** when the
  connection to PostgreSQL breaks while the control plane stores the first tenant, it keeps the file with the key.
  Before, it could delete the only copy of the key. This was also possible when two replicas had the same file and
  started at the same time. Now they can share the file.
- **Control plane (`kyberware-control`), check of the settings:** the control plane now checks the ranges of
  `Kyberware:Persistence`, and `TenantClaim` and `RoleClaim` of `Kyberware:Identity:Oidc`, at its start, as it does with the
  other settings. Before, it started with a value such as `Kyberware:Persistence:MaxPoolSize` = `0`, and then each request
  that needed the database got an error.
- **Your own signing key (`Kyberware:Crypto:Keys`):** with a `PublicKey` that does not belong to its `PrivateKey`, the
  control plane signed each webhook with one key and published another one, so no receiver could check the `v2`
  signature. Now the control plane and the edge node do not start with such a key, and the log names it.
- **Helm chart:** `values.schema.json` has the limits of the services for the times of the cache, the sizes of the database
  pools, `forwardLimit`, and the texts of the interstitial page. Thus `helm upgrade` refuses a wrong value. Before, the
  new pods did not start.
- **Daily partitions:** one event with an impossible time in the database, for example `infinity`, stopped the
  creation of new partitions, and the control plane then did not remove old network prefixes and old statistics.
  Such an event now stays in the default partition and has no other effect.
- **Daily partitions after a gap:** when the workers of the control plane did not run for more than a week, the
  events went to the default partition. If there were some million events, their move did not end within the time
  limit of 60 seconds. Each later run started again from the beginning, no new partition came, and the edge nodes
  lost clicks during each run. Now a run first creates the partitions of the next days, and then moves the events
  of one day after another. An error or a restart stops only the day that moves. When another transaction uses the
  event tables, for example a backup, the next run does this work, and the log has the new event 6307.
- **Database:** the list of the abuse reports of one tenant has an index of its own. Before, it read the reports of
  all tenants. The migration makes this index in less than one second.
- **Edge node (`kyberware-edge`), memory and latency:** an edge node kept a counter with a timer for each
  network of the last minute. In our measurement with 2,000 visits per second from different networks, an
  edge node needed about 600 MB of memory, and now it needs about 180 MB. The slowest 5 % of the visits took
  more than 4 ms, and now they take about 1 ms.
- **Edge node (`kyberware-edge`), long `referrer_template` of a routing rule:** a visit from Android needed much memory
  and time, for example 1.2 GB and 2 seconds for a template with 10,000 pairs. The edge node now goes through the pairs
  only one time. The text for Google Play does not change, except for the two cases in "`referrer_template` of a routing
  rule" in the section Changed.
- **Control plane (`kyberware-control`), click events during a backup:** about once per day, the control plane deletes
  an old day of click events. When a backup read the database at this moment, the edge nodes could not write click
  events for up to one minute. They lost the click events that waited for more than 10 seconds. Now the control plane
  waits for the backup for 5 seconds only, and deletes the day later. The log then has the event 6307.
- **Edge node (`kyberware-edge`), slugs that do not exist:** with more than one edge node, HTTP `404` for all short links
  could last for up to 30 minutes on some nodes. Now this ends on all nodes after 15 minutes.
- **Edge node (`kyberware-edge`), symbolic link to the GeoIP database:** when `KYBERWARE_GEOIP_PATH`
  (`Kyberware:Edge:GeoIp:Path`) names a symbolic link, the edge node now also loads a new version of the file behind this
  link. Before, it looked only at the link.
- **Edge node (`kyberware-edge`), many iOS applications of one domain:** in `apple-app-site-association`, each application had
  an entry of its own, always with the same rules for the paths. With about 30 applications, the file was larger than 128 KB,
  and Apple refuses such a file. Then no short link of the domain opened an app on iOS. Now all applications share one entry.
- **Edge node (`kyberware-edge`), metric `kyberware_edge_domain_verification_failures`:** while PostgreSQL did not
  answer, each host in a request counted as a domain with a broken association file, also a host that nobody has. It
  counted until the next start of the edge node. Now only a registered domain counts, until the edge node can make its
  file again.
- **Edge node (`kyberware-edge`), PostgreSQL that hangs:** a visitor of a short link that is not in a cache could wait
  for more than 30 seconds for the HTTP `503`. Now the edge node waits for a connection for at most 5 seconds
  (`Kyberware:Persistence:Fast:CommandTimeoutSeconds`). A `Timeout` in its connection string has no effect anymore. In
  the control plane, the same limit applies to the events of the SDKs and to the lock of the background jobs.
- **Start on a slow server:** a slow or busy server can need more than one minute to start a service.
  `docker compose up -d` then ended with `dependency failed to start`, and Caddy did not start. With Helm, Kubernetes
  ended the container after one minute and started it again and again. Now each service has 2 minutes for its start,
  also in the health checks of the two images. A normal start takes as long as before.
  - **Helm:** `edge.probes.startup` and `control.probes.startup` set this time. Their value `timeoutSeconds` had no
    effect. Now it is the time for the answer to one check. The default is 3 seconds, and before, it was always 1
    second.
- **Control plane (`kyberware-control`), `/.well-known/jwks.json`:** the token key had the start time of the control
  plane in `not_before`. Two replicas thus published different documents. Now this key has no `not_before`.
- **Edge node (`kyberware-edge`), QR codes:** a `size` that is not a number gets a problem document (`400`), as a wrong
  `format`, `ecc`, or `logo` does. Before, the answer had no body. An empty `size` is now the same as an absent one, and a
  number that is too large for 32 bits gives the largest size.
- **Edge node (`kyberware-edge`), QR codes:** when the edge node cannot read the domain from PostgreSQL, `/{slug}/qr`
  answers `503` with the problem type `dependency-unavailable`, like the other public routes. Before, it answered `500`.
- **Development stack (`deploy/setup-dev.sh`, `deploy/docker-compose.dev.yml`):**
  - The images that Docker builds from the source had the name of the last release, for example
    `ghcr.io/magors-organisation/kyberware-edge:1.0.0-a3`. When the same computer got an installation of this release later,
    Docker used these images and did not say so. Now their names are `kyberware-edge:dev` and `kyberware-control:dev`.
    `KYBERWARE_VERSION` does not select the images of this stack anymore. To start it with other images, set
    `KYBERWARE_EDGE_IMAGE` and `KYBERWARE_CONTROL_IMAGE`. If an older version of the stack ran on a computer, run
    `docker compose pull` before you install a release there.
  - After a clone on Linux or macOS, `./setup-dev.sh` ended with `Permission denied`. Now it starts.
- **Documentation (`README.md`), upgrade with Docker Compose:** the procedure now moves your changes from
  `docker-compose.yml` to `docker-compose.override.yml` first, and then makes the backup. Before, the
  backup was the first step, and it did not have these changes. An installation that you restored from it
  used the default values. For example, it deleted the click events that are older than 30 days. If you have
  such a backup, write your changes into `docker-compose.override.yml` before you start the stack from it.
- **Documentation (`README.md`), restore of the database:** the step that starts PostgreSQL now waits for
  PostgreSQL (`docker compose up -d --wait postgres`). Before, the next command could fail when you ran it
  immediately, because a new database needs some seconds for its first start. If you have a script with these
  commands, add `--wait`. On a slow server, this wait can be too short. `README.md` says what to do then.
- **Documentation (`README.md`), releases that you skip:** the procedures for an upgrade now say that you must also
  do the steps of the releases between. The way back to `1.0.0-a1` now has the same warning as the one to
  `1.0.0-a2`: the `migrate` service waits only 30 seconds for a running backup.

### Security

- **Control plane (`kyberware-control`), host of a different tenant:** without the setting for the proof, a person with
  the role `admin` could register a free host of a different tenant or of the operator. The owner of the host could not
  get it back. Now the second tenant switches the proof on, and the DNS TXT record gives the host back.
- **Webhooks, signature `v2`:** all tenants share the key of `v2`, and the signature did not say for which webhook a
  delivery was. Now `v2` also signs the ID of the webhook. Thus a delivery to one tenant does not pass the check at the
  endpoint of a different one. `v1` never had this problem.
- **Helm chart, bundled Valkey (`valkey.enabled=true`):** Valkey had no password, and each pod of the cluster could
  connect to it. Now it needs `valkey.auth.password`, and only the edge and control pods of the release can connect to it.
- **Database migration:** when a role of a service could create objects in the schema `public`, the migration could run
  code of this role with the rights of the owner. The same was true for a daily job with `kyberware_click_events_maintain`
  or `kyberware_sdk_events_maintain`.
  - Now the migration step for the database roles and these functions use a fixed `search_path`. The job must call the two
    functions with both numbers (see "your own daily job for the partitions" in the steps after the upgrade).
  - When a service owns a part of the database, the migration stops, as before. Its message now names each object that
    Kyberware did not make, up to ten of them, and tells you to look at it first. [Objects of a
    Service](README.md#objects-of-a-service) has the steps.
- **CLI client (`kyberware`), single sign-on:** the server names the audience of the token that it gets. A server that is
  not yours could thus get a token that your server accepts. The CLI client now signs in without a question only if the
  audience is the address of the server.
  - For a different audience, it shows the server, the identity provider, the client ID, and the audience, and asks. The
    default answer is no. The profile keeps the answer until one of these values changes.
  - Use only the server address that your server operator gave you, also if the CLI client asks nothing.
- **Control plane (`kyberware-control`), revoked keys:** after an interruption of Valkey, a replica of the control
  plane could accept a revoked key, or a key of a suspended tenant, for up to 60 seconds
  (`Kyberware:Identity:CredentialCacheSeconds`), and no log line said so. Now a replica drops all its cached keys
  when it is connected to Valkey again (log event 5905). When a replica cannot tell the others about a revoked
  key, it writes a warning (log event 5904). For this, some requests wait up to 5 seconds longer while Valkey is
  stopped: the revocation of a key, the deletion of an app, and a change of the status of a tenant or its deletion.
- **Control plane (`kyberware-control`), revoked keys in long answers:** a statistics stream and an export check their
  credential again while they run. Before, a revoked key kept a stream open for up to 30 minutes, and an export until its
  end.
- **Control plane (`kyberware-control`), many keys at the same time:** the check of a key needs about 19 MiB of memory and
  one processor. The limits applied only to each network, so many networks together could use up the memory and the
  processors of the control plane.
  - Now a replica makes one check for each processor at the same time, but at least 2 and at most 8. At most 100 further
    checks wait, each for up to 3 seconds.
  - Then the request gets HTTP `429` with `Retry-After: 10`, and the log has the warning 5908 at most one time per minute.
    A correct key in memory does not wait.
- **Control plane (`kyberware-control`), memory and database connections:** one tenant cannot take all database
  connections of the reports or the memory of a replica with reports, statistics streams, or exports. The rollup and the
  retention always find a free connection. The export of a tenant reads each table row by row, and the Parquet file of a
  report is not complete in memory. The events of an app do not decide how many rows a breakdown has. A client that reads
  slowly does not keep the place of an export from other tenants.
- **Control plane (`kyberware-control`), store URL of an application:** the edge node redirects visitors to the
  `store_url` of an application, but the control plane did not check whether this URL is safe. Now it does (see
  "`store_url` of an application" in the section Changed).
  - The nightly check of the target URLs also checks the store URLs. It removes a malicious one from its application and
    writes the audit entry `app.store_url_removed` and the log event 5651.
  - A visitor then gets the store URL of the routing rule, or the web URL.
  - With `Kyberware:Abuse:AutoQuarantineOnMaliciousRecheck=false`, the check only writes the log event.
- **Management API, target URLs of a short link:** in one case, the control plane checked only one of two URLs of a short
  link. A person with the role `editor` could thus store a URL that is not safe. Now the control plane checks each URL.
- **Management API, simulation of a short link:** the simulation could show the routing rules, the URLs, and the consent
  mode of a short link of a different tenant. The check of the association files had the same weakness with the
  applications of a domain. A person with the role `admin` in one tenant could do this. Now both read only the data of
  their own tenant.
- **Control plane (`kyberware-control`), names in your network:** the answers for a target URL, a webhook, and a domain
  said whether a host does not resolve or has a private address. Now both cases have the same answer, so a tenant does not
  learn the names in the internal DNS of the operator.
- **Control plane (`kyberware-control`), internal IPv6 addresses:** the NAT64 prefix for local use (`64:ff9b:1::/48`) was
  a permitted destination, and in some networks it leads to internal IPv4 addresses. The control plane refuses it now. It
  also refuses the ranges `100::/64`, `100:0:0:1::/64`, `2001:2::/48`, `3fff::/20`, and `5f00::/16`, because nobody can
  reach them from the public internet.
- **Edge node (`kyberware-edge`), short links of an office or a mobile network:** one person, or a web page that somebody
  opened, could make all short links answer HTTP `404` for the complete network. Now the limit for slugs that do not exist
  belongs to one address and one domain. What such a page does without a click does not count for the person who opens a
  short link. This needs HTTPS and a browser that sends the `Sec-Fetch` headers.
- **Edge node (`kyberware-edge`), install referrer:** a person with the role `editor` in one tenant could make a short
  link that takes the memory of an edge node. All tenants share this memory. Now the text for Google Play has a limit, and
  the edge node reads the `referrer_template` only one time. This also protects from the short links that exist already.
- **Edge node (`kyberware-edge`), user agents:** the edge node keeps the result for a user agent in memory. Now two
  different user agents never share a result, and each entry has a limited size. An application version after
  `KyberwareSdk/` with more than 128 characters is not a version anymore. No routing rule could compare such a version.
- **Edge node (`kyberware-edge`), check of search crawlers:** a DNS server that answers slowly could slow down the visits
  of all visitors. Now at most 8 lookups run at the same time in one edge node, and a visit waits for its lookup for 750
  ms at most. If no place is free, a search crawler gets the redirect in place of the preview.
- **Edge node (`kyberware-edge`), GeoIP database that is too large:** an edge node read a file of each size, and stopped
  when its memory was too small. Now it compares the size with its memory first. If the file is too large, the edge node
  keeps the database that it has, or starts without one. Its log names the size and `KYBERWARE_EDGE_MEMORY`. After the
  change of the memory limit, the edge node starts again and loads the file.
- **Edge node (`kyberware-edge`), consent form and QR code:** `POST /_dl/consent/`, with a slash at the end, had no
  request limit. Now it has the limit of `POST /_dl/consent`. A QR code had no request limit when the path had many
  spaces around the slug (more than 64 characters together). Now such a path gets HTTP `404`.
- **Edge node (`kyberware-edge`), consent form:** the limit of 8,192 bytes for `POST /_dl/consent` now also applies to a
  request that does not say its length. The route accepts only `application/x-www-form-urlencoded`, which the page of the
  edge node sends, and waits 10 seconds for the form. Each other request gets HTTP `404`, as an incorrect form did before.
- **Edge node (`kyberware-edge`), long values of a tenant:** the control plane stored a `custom_scheme` of an application and
  a `default_og` of a domain with each length. The edge node reads these values for its visits. With 28,000,000 characters,
  it answered HTTP `503` or with a page of 112 MB, and all tenants share its memory. A person with the role `admin` in one
  tenant could do this. Such a value now gets HTTP `400` (see "values that are not valid" in the section Changed).
- **Edge node (`kyberware-edge`), large association files:** the association files of a domain name all of its
  applications. Each person can ask for them, and all tenants share the memory of the edge nodes. A person with the role
  `admin` in one tenant could take this memory in some minutes, for example with 1,002 applications of 200 fingerprints
  each. With files of 2 MB, one request for each of 20 domains did the same, and so did 400 requests for one file at the
  same time. The edge node then answered HTTP `503`.
  - A domain can now have at most 100 applications.
  - All requests for a file share one copy of it, and the cache of an edge node has a limit.
  - An edge node builds at most 4 files at the same time, and only for a registered domain.
- **Management API, long texts:** a long text in a simulation, or a long `host` of a new domain, could take the memory or
  the processor time of the control plane. All tenants share them. Each text of a simulation now has a limit (see "values
  that are not valid" in the section Changed). The control plane refuses a `host` that is too long before it converts the
  name.
- **Control plane (`kyberware-control`), check of association files:** the check of a file with very many fingerprints or
  app IDs took much processor time, and all tenants share it. Now the time follows the size of the file, which has a
  limit.
- **Control plane (`kyberware-control`), long errors:** an error named each wrong value of a request. For a request of
  0.9 MB, the answer could have 57 MB, and with an `Idempotency-Key` the control plane also stored it. All tenants share its
  memory and its database. A person with the role `editor` in one tenant could do this. Now `errors` has at most 100
  members.
- **Control plane (`kyberware-control`), abuse reports:** each person can send a report without a key, and its body
  could have 30,000,000 bytes. Five such requests at the same time took 471 of the 512 MB of the control plane, and all
  tenants share this memory. Now a report can have 128 KiB (see "size of a request" in the section Changed).
- **Control plane (`kyberware-control`), abuse reports, the answer:** the answer of `POST /abuse-reports` is now the same
  for each URL. `id` and `created_at` come from one time, also for a short link that exists, and each answer leaves after
  the same time. Before, both could tell whether a short link exists.
- **SDK routes, test of slugs:** the holder of an SDK key could find out whether a slug has a short link that nobody can
  open. An example is one that is switched off or not started. Such a slug now counts as unknown on each SDK route, and
  `/v1/login-hints` has the same limit (see "`POST /v1/resolve-link`" in the section Changed).
- **Web SDK, build for a script tag:** an element of the page or another script tag could change the endpoint, the SDK
  key, or the smart banner. This is important for a page that shows HTML of other persons. Now only the script element
  that runs decides.
- **Docker Compose, log of Caddy:** when a service did not answer, or an answer broke off, Caddy wrote the request into
  its log, with the address of the visitor, the query string, and the headers. `X-Api-Key` and `X-Kyberware-Sdk-Key`
  were there in plain text. The new `deploy/Caddyfile` removes all of them. An existing installation needs a step for
  this (see "log of Caddy" in the steps after the upgrade).
- **Control plane (`kyberware-control`), one tenant could stop a job for all tenants:** a background job ended at its
  first error, and all tenants share these jobs. One tenant could cause this, also without intent.
  - **Webhooks (role `owner`):** when the answer of an endpoint had the character U+0000 in its status line, the control
    plane could not store the error. It sent this delivery again and again, and the deliveries behind it waited. Now it
    stores the error without this character.
  - **Nightly check of the domains (role `admin`):** the check ended at a domain whose association file had only half of
    an emoji or a wrong compression. It also ended when a tenant removed a domain at this moment. With such a file, the
    domains behind it got no check anymore. Now only this domain has a failed check. If a different error stops the
    check of one domain, the log has the new event 5621, and the check continues with the next domain.
  - `POST /api/v1/domains/{id}/verify` answered HTTP `500` for such a file. Now the answer has the failed check.
  - The statistics had the same weakness, and there the role `editor` was enough (see "statistics and lifetime of the
    data" in the section Fixed).
- **More changes for security and privacy:** the section Added has the database roles for the services. The section
  Changed has the new rules for `POST /v1/resolve` (a match only with the consent of the user), `POST /v1/resolve-link` (a
  limit for each caller network, also without a public address), and `POST /api/v1/claim-codes` (the role `editor` or
  higher).

## [1.0.0-a3] - 2026-12-26

This version has one database migration. Do these steps when you upgrade from `1.0.0-a2`. If you upgrade
from `1.0.0-a1`, also read the steps of `1.0.0-a2`. `README.md` has the complete procedures:
[Upgrade](README.md#upgrade), [Upgrade a Helm Installation](README.md#upgrade-a-helm-installation), and
[Go Back to the Previous Release](README.md#go-back-to-the-previous-release).

**Before the upgrade:**

- **Backup:** back up the database and the secrets, as `README.md` describes.
- **Consent mode `off`:** after the upgrade, the control plane stores no data of the SDKs for a tenant
  in this mode. If you need the installs or the events, first set `off` on each domain of the tenant,
  and then `aggregate_only` on the tenant. Data that the control plane does not store is lost. See
  "consent mode `off`" in the section Changed.
- **Instance for other organisations:** after the upgrade, each owner of a tenant can change its consent
  mode, also to a wider one. If this decision must stay with you, first change the keys and the roles of
  the owners. Read "Consent mode" in the section Changed before you revoke a key: with wrong scopes, nobody
  can issue new keys anymore.
- **Your own signing key (`Kyberware:Crypto:Keys`):** check its values. A service does not start anymore
  when it cannot read one of them, when a variable has no index of the key, when the purpose is unknown, or
  when a key for webhooks has the algorithm `HS256` or `SLHDSA128s`. In a Compose file, write a time in
  quotation marks. See "Your own signing keys" in the section Changed.
- **Privacy notice:** from the upgrade on, visitors see the consent text in the language of their browser:
  English, Slovak, Czech or German. No setting prevents this. Compare the texts
  (`src/Kyberware.Edge/Rendering/PageStrings.*.cs`) with your privacy notice. If the notice uses the old texts
  about the consent modes, correct it.
- **Your own settings of the GeoIP refresh (`Kyberware:Workers:GeoIpUpdate`):** if you set these keys by
  hand, change them. When the refresh is on and a setting is not valid, the control plane does not
  start.
- **Memory of the edge nodes:** if you use a City edition of the GeoIP database, check the limit
  (`KYBERWARE_EDGE_MEMORY` or `edge.resources.limits.memory`). An edge node holds the file in memory
  now, and two times its size for 5 minutes after a new file.
- **Your API clients:** check the ones that change, archive or delete short links, that create or change
  tenants, that call `POST /v1/claim-codes`, or that export analytics. These calls have new answers (`409`
  and `400`).
- **`Kyberware:Abuse:RecheckIntervalHours`:** if you set this key, check its value, because it has an
  effect now.
- **Downloads:** verify the files of a release with `cosign` 3.1.6 or later, and use Docker Engine
  29.8.2 or later if you can. See the section Security.

**During the upgrade:**

- **Docker Compose:** move your own changes of `deploy/docker-compose.yml`, for example variables in the
  `environment` of a service, to `deploy/docker-compose.override.yml`. Also move the content of each
  other Compose file of your own, for example `docker-compose.clickhouse.yml`. With an external
  PostgreSQL server, set `ConnectionStrings__Postgres` in `docker-compose.override.yml` for
  `kyberware-edge`, `kyberware-control` and `migrate`. Then replace `deploy/docker-compose.yml` with the
  file of this release, and set `KYBERWARE_VERSION=1.0.0-a3` in your `deploy/.env`. A variable that you
  do not move is lost. For example, without your `Kyberware__Privacy__Retention__RawDays`, the control
  plane deletes the raw events that are older than 30 days.
- **Helm:** set the image tags in your values files to `1.0.0-a3`, or to an empty string. Remove
  `Kyberware__Crypto__KeyRotationDays` and `Kyberware__Crypto__KeyOverlapDays` from your `extra` maps.
  Do not use `--reuse-values`, because the chart has new values.
- **Database:** before the migration starts, let a running backup (`pg_dump`) end, and close each other
  transaction that is open on the table `domains`. With Docker Compose, the short links do not answer
  until the migration ends. If it ends with an error, end the backup or the transaction, and run
  `docker compose up -d` again.

**After the upgrade:**

- **Webhooks:** check the endpoints that verify the `v2` signature. They must select the key by the
  `kid`, because the control plane now replaces the key. The first new key signs 90 days after the
  upgrade.
- **Web SDK and CLI client:** update the Web SDK on your website, and install the CLI client `1.0.0-a3`.
- **Alerts:** check the ones that use the log events 1010, 1011, 1012 and 1014 of the edge node, or the
  metrics `kyberware.attribution.rejected` and `kyberware.attribution.claim_code`. The events have new
  texts, and the metrics have new outcomes.
- **Cache in front of the edge nodes:** if this cache keeps redirects and you set
  `Kyberware:Edge:Interstitial:Enabled=false`, clear it.
- **ClickHouse provider:** if you use the daily job in PostgreSQL, give this job the days to keep. See
  "Documentation" in the section Fixed.
- **Removed configuration keys:** delete the keys that the section Removed names, above all
  `Kyberware:Identity:Oidc:ClientSecret`.

The entries below give the details.

### Added

- **Control plane (`kyberware-control`), tenants:** `PATCH /api/v1/tenants/me` changes the display
  name and the consent mode of your own tenant. You do not need the instance operator for this. The
  role must be `owner`, and a key with scopes needs `tenants:write`. The audit log of the tenant has
  the old and the new values. Only the operator can change the status, and nobody can change the
  slug. The route refuses a request with a field that it does not know.
- **Control plane (`kyberware-control`), domains:** when another tenant has a host and a DNS TXT record
  can prove that the host is yours, the `409` answer of `POST /api/v1/domains` names this record in
  `ownership_txt_host` and `ownership_txt_value`. Before, the record was only in the text of `detail`. The
  control plane asks for the record only with `KYBERWARE_REQUIRE_DOMAIN_OWNERSHIP_VERIFICATION=true`, which
  is not the default.
- **Control plane (`kyberware-control`), webhook signing keys:** the control plane replaces the key of the
  `v2` webhook signature every 90 days. Before, `Kyberware:Crypto:KeyRotationDays` had no effect, and the
  key never changed.
  - The new key is in `/.well-known/jwks.json` one day before it signs. The old key stays there for 7 days
    after its last signature.
  - The upgrade does not change the key. The first new key signs 90 days after the upgrade.
  - Check the endpoints that verify `v2`. They must select the key by the `kid`, and read the document
    again when they do not know the `kid`. An endpoint with one fixed public key refuses the `v2`
    signature after the first replacement. The `v1` signature does not change.
  - With Docker Compose, set the two periods with `KYBERWARE_KEY_ROTATION_DAYS` and
    `KYBERWARE_KEY_OVERLAP_DAYS`. First move your own changes of `deploy/docker-compose.yml` to
    `deploy/docker-compose.override.yml`. Then replace `deploy/docker-compose.yml` with the file of this
    release. The file of `1.0.0-a2` does not give these variables to the control plane.
  - With Helm, set `control.config.keyRotationDays` and `control.config.keyOverlapDays`. If your values set
    `Kyberware__Crypto__KeyRotationDays` or `Kyberware__Crypto__KeyOverlapDays` in an `extra` map, remove
    them there.
  - To keep the key, set `Kyberware__Workers__KeyRotation__Enabled` to `false`. Do this before a new key is in
    `/.well-known/jwks.json`. A key that is already there still replaces the old one.
  - `README.md` says how to use a key of your own, how to go back to the rotation, and what to do when a key
    leaks.
- **GeoIP database, automatic refresh:** the control plane can download the GeoIP database and refresh it
  every 7 days. The edge nodes load the new file without a restart. This is off by default, and you need a
  MaxMind account with a licence key. `README.md` has the procedure.
  - Docker Compose: the refresh needs the `deploy/docker-compose.yml` of this release (see the steps for
    the upgrade). The new volume `geoip_data` is writable for `kyberware-control` and read-only for
    `kyberware-edge`. Set `KYBERWARE_GEOIP_PATH`, `KYBERWARE_GEOIP_UPDATE_ENABLED`,
    `KYBERWARE_GEOIP_ACCOUNT_ID` and `KYBERWARE_GEOIP_LICENSE_KEY`. A file of your own in the host
    directory `KYBERWARE_GEOIP_DIR` works as before.
  - Helm: set `geoIpUpdate.enabled`, `geoIpUpdate.accountId` and `secrets.geoIpLicenseKey`. The chart creates
    a volume claim, or it uses `edge.config.geoIp.existingClaim`. The storage class must have the access mode
    `ReadWriteMany`.
  - The control plane compares the download with the SHA-256 file of the provider, limits its size and its
    time, and replaces the file in one step. It refuses a download that is not a City or a Country edition.
    After an error, the old database stays, and the control plane tries again within 6 hours.
- **Edge node (`kyberware-edge`), metrics:** `kyberware_geoip_build_timestamp_seconds` is the time at which
  the provider built the loaded GeoIP database. Use it for an alert on old data.
- **Edge node (`kyberware-edge`), languages of the pages:** a visitor now sees the interstitial, with
  its consent form and its claim code, and the `404`, `410`, and `429` pages in English, Slovak, Czech,
  or German. The `Accept-Language` header of the browser selects the language, and the default is
  English. The English texts did not change, and there is no new setting.
  - These pages now send the headers `Content-Language` and `Vary: Accept-Language`.
  - The words that Kyberware adds to an Open Graph preview or a QR code stay in English, and so do the
    JSON error answers. An Open Graph preview still shows your title and your description without a
    change.
  - If a check of yours looks for an English text on a page, let it send `Accept-Language: en`.
  - The translations of the consent text do not use the word "attribution". They say that the click is
    connected with the installation. Compare them with your privacy notice. If you keep a record of the
    consent text that your visitors see, add the three translations. They are in
    `src/Kyberware.Edge/Rendering/`, in the files `PageStrings.Slovak.cs`, `PageStrings.Czech.cs`, and
    `PageStrings.German.cs`.
- **CLI client (`kyberware`), move from Firebase Dynamic Links:**
  `kyberware links import <file> --from firebase` creates your links from the export of Google Takeout.
  - Upgrade the control plane to this version before you import. An older control plane refuses some
    slugs, and it gives an installed app no deep link when the link has a forced redirect.
  - It takes over the slug, the deep link, the fallback links, the social texts, and the UTM and iTunes
    Connect parameters. It makes the routing rules for iOS and Android. `--dry-run` checks the file and
    creates no link.
  - The report has the old and the new address of each link, and it names the values that Kyberware
    cannot take over.
  - After an interrupted import, `--resume` looks for the links whose result is unknown. It sends only
    the links that do not exist.
  - An archived link is switched off. `--activate-archived` switches it on.
  - Google ends Firebase Dynamic Links on January 11, 2027. Export your links before that date. In Google
    Takeout, the links that an app or the REST API made are in the export only when you select them under
    "Advanced".
  - `docs/cli.md` has the procedure and the limits. Read the limits before you start.
- **Documentation:** [docs/api-stability.md](docs/api-stability.md) says which interfaces become
  stable with `1.0.0-b1`, how they can change after it, and which breaking changes are planned before
  it. If you use the API, the webhooks, or the configuration keys, read the list now.

### Changed

- **Consent mode:** an owner of a tenant can now change the consent mode of the tenant, also to a wider
  one, for example `full`. Before, only the instance operator could do this.
  - Each owner who signs in, and each owner key without scopes or with the scope `tenants:write`, gets
    this right with the upgrade. A match still needs the consent of the visitor, and
    `KYBERWARE_IP_STORAGE` still limits what the edge node can store about an IP address.
  - If you operate an instance for other organisations and this decision must stay with you, do this
    before the upgrade. First, an owner of each tenant creates new keys and revokes the old owner keys,
    because the role and the scopes of a key cannot change. A new key has the role `admin`, or the role
    `owner` with the scopes that it needs, but without `tenants:write`. Then give the people of these
    tenants the role `admin` at your identity provider.
  - An `admin` cannot manage API keys and webhooks, export the tenant, or erase the data of an
    installation. For this work, keep two owner keys of each tenant with each scope except `tenants:write`.
    A key can issue only keys with its own scopes. Thus an owner key with only `keys:read` and `keys:write`
    cannot issue a key for short links, and nobody can do this after the other owner keys are revoked.
- **Control plane (`kyberware-control`), consent mode `off`:** `POST /v1/resolve` and `POST /v1/events`
  store no data of the SDKs in this mode anymore: no installation, no event, no `direct_open`
  attribution, and no `attribution.created` webhook. Before, they stored these data in each consent mode.
  - If you use `off` and need the installs or the events, do this before the upgrade. First, an `admin` or
    an `owner` of the tenant runs `kyberware domains edit <domain> --consent-mode off` for each domain. Then
    the instance operator runs `kyberware workspaces edit <workspace> --consent-mode aggregate_only`. A
    click event then still has no data about the visitor, and the control plane refuses only the
    `link_open` events. Give each new domain the consent mode `off` too, because a domain without a consent
    mode of its own has the one of the tenant.
  - An SDK of an earlier version continues to work. `/v1/resolve` answers without a match, `/v1/events`
    answers `202` and counts each event as rejected, and `/v1/resolve-link` still gives the correct screen.
  - When only a domain has the consent mode `off`, the control plane refuses the `link_open` events of its
    short links. It stores the other events.
  - The data from before stay. The retention worker deletes the events after 30 days by default, and
    `kyberware privacy erase` deletes an installation.
  - If you change from `off` to a different mode after the upgrade, the statistics count each installation
    that is not stored yet as a new install at its first request.
  - The metric `kyberware.attribution.rejected` counts each call of these two routes in the mode `off` with
    the new outcome `consent_off`. If you have an alert on this metric, check it.
- **Control plane (`kyberware-control`), claim codes:** `POST /v1/claim-codes` answers `400` when the
  consent mode of the tenant, or of the domain of the link, is not `full`. A tenant in the default mode
  `aggregate_only` gets this answer for each call. Before, the answer was a code that nobody could redeem.
  The section Security has the details.
- **Control plane (`kyberware-control`), SDK events:** a batch without an event that the control plane
  accepts does not create an installation anymore.
- **Web SDK (`@kyberware/web`):** without attribution consent, `resolve()` sends no request and creates no
  installation ID. It answers at once without a match, so call it again after the visitor agrees. Before,
  each page load that called it sent a new temporary installation ID, and the control plane stored each
  of them as an install. A claim code and a login key of the call were sent too, but the control plane
  did not use them. Update the SDK on your site. The install numbers of a website can then be smaller,
  because they were too high. The rows from before stay.
- **Control plane (`kyberware-control`), tenants:**
  - A `tenant.updated` audit entry also has the old and the new display name, and it has only the values
    that the request really changed. A request that changes nothing does not write an entry anymore.
  - A display name with control characters gets `400`, for a new tenant and for a change. Before, the
    control plane stored it, or answered `500` when the name had the character U+0000.
  - The answer to an unusable change names each unusable field, not only the first one. It is `400`, and
    not `404` anymore, also when the tenant does not exist.
- **Control plane (`kyberware-control`), links:**
  - `PATCH /api/v1/links/{id}`, `POST /api/v1/links/{id}/archive` and `DELETE /api/v1/links/{id}` answer
    `409` with the type `link-quarantined` when a link of your tenant is in quarantine. Before, they
    answered `404`, although `GET` shows this link. If your client expects `404` here, change it. A link
    of another tenant still gets `404`.
  - A custom slug can have exactly 8 letters and digits, for example `download`. Before, the control
    plane refused it. The dry run of `kyberware links import` has the same rule.
- **Control plane (`kyberware-control`), analytics:** `GET /api/v1/analytics/export` answers `400`
  when it does not know the value of `format`. Before, it sent a CSV file. The values are `csv` and
  `parquet`. Without `format`, you still get CSV. If your script sends a different value, correct it.
- **Control plane (`kyberware-control`), `/.well-known/jwks.json`:** the answer is `503` when PostgreSQL does
  not answer and the control plane did not read the keys in the last 24 hours, for example after a
  restart. Before, this document did not need PostgreSQL.
- **Your own signing keys (`Kyberware:Crypto:Keys`):**
  - The control plane and the edge node do not start when they cannot read a value of a key, for example
    a `NotAfter` that is not a time. The log names the key, the setting and its value. Before, the
    service ignored the whole key and wrote nothing to the log, and the key that it replaced could sign
    again. Check these values before the upgrade:
    - In a Compose file, write `NotBefore` and `NotAfter` in quotation marks
      (`NAME: "2027-01-15T12:00:00Z"`). Without them, Docker Compose changes the time, and the service cannot
      read it. In a list (`- NAME=2027-01-15T12:00:00Z`), do not write them, because they become a part of
      the value.
    - `IsCurrent` is `true` or `false`. An empty value is not permitted.
    - `Purpose` is `webhook` or `token`, in lower case. Before, a service ignored a key with another purpose.
    - Each variable needs the index of the key, for example `Kyberware__Crypto__Keys__0__Kid`. All keys as
      JSON in one variable, also an empty list (`[]`), are not permitted.
  - With a key for webhooks (purpose `webhook`), a service does not start when the algorithm is `HS256`
    or `SLHDSA128s`. A receiver cannot check this signature. Use `Ed25519`. The algorithms `MLDSA65` and
    `Ed25519+MLDSA65` also need the setting `Kyberware:Crypto:HybridPqEnabled=true`.
  - A key for webhooks with a `NotAfter` signs until this time, and it stays in `/.well-known/jwks.json`
    for 7 days more. Before, it left the document at this time, and a receiver could not check the last
    deliveries. Two days before this time, the control plane publishes a new key, which signs after
    yours. If your own key leaked, remove it from the configuration. `NotAfter` does not remove it from
    the document immediately.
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
- **Control plane (`kyberware-control`), configuration:** `Kyberware:Abuse:RecheckIntervalHours` sets
  how often the control plane checks the targets of active links again. Before, it had no effect,
  because the default of `Kyberware:Workers:UrlReputation:IntervalMinutes` had priority. The default
  is still 24 hours. If you set `RecheckIntervalHours` before, your value applies now. A value of
  `IntervalMinutes` above 0 still has priority.
- **CLI client (`kyberware`):**
  - `workspace edit` works with an owner key of the workspace. Before, only the instance operator could
    use it. The server must also have this version: an older server refuses the command with exit 4.
  - `domains add` and `setup` show the DNS TXT record that proves your ownership when another workspace
    has the host and the server asks for this record. With `--json`, the hint of the error names the
    record.
  - When a link is quarantined while a command changes, archives, or deletes it, the command ends with
    exit code `5` and says who can release the link. Before, it ended with exit code `3` and said that
    the link was not found.
  - `links import --resume`: for a link that an earlier import created, the new report repeats the
    `detail` of the earlier report. Before, it had no `detail`.
- **iOS SDK:** the package is now built and tested with Xcode 26.3, because the App Store accepts only
  apps that are built with the iOS 26 SDK or later. The library is still built with Xcode 16.4 too.
  You do not have to change your app, but use Xcode 26 or later for your releases.
- **Database:** a migration adds the column `first_click_at` to the table `domains`. It does not
  rewrite the table. The `migrate` service of Docker Compose and the migration job of the Helm chart
  apply it. `1.0.0-a2` can also run with the new database.
  - Let a running backup (`pg_dump`) end before you upgrade. The migration waits for it for up to 10
    minutes. With Docker Compose, the edge node and the control plane are stopped during this time.
  - Also end each other transaction that is open on the table `domains`, for example in `psql`. The
    migration waits only 4 seconds for it, because short links that are not in a cache wait behind the
    migration. Then it ends with an error. With Docker Compose, the edge node and the control plane
    stay stopped until you run `docker compose up -d` again. The migration job of the Helm chart tries
    again.
  - With the bundled PostgreSQL of the Helm chart (`postgresql.enabled=true`), the migration job runs
    after the new pods start. Until it ends, the control plane answers `500` to calls that read domains
    or links. Short links are not affected.
  - `README.md` says how to go back to `1.0.0-a2`. Let a running backup end first: the `migrate` service
    of `1.0.0-a2` waits only 30 seconds for it, and then the short links do not answer. After you go
    back, the control plane stores the data of the SDKs again for a tenant in the consent mode `off`.
    Without a key of your own, the first webhook signing key signs again, also when it was replaced. If
    this key leaked, set a key of your own first. The edge node does not see a GeoIP database that the
    control plane downloaded.
- **Documentation (`README.md`), upgrade with Docker Compose:**
  - The upgrade has new steps. Replace `deploy/docker-compose.yml` with the file of the new release. Put
    your own variables into `deploy/docker-compose.override.yml`, because an upgrade does not replace
    this file. The backup and the restore also name it.
  - If you use the ClickHouse provider, move the content of your `docker-compose.clickhouse.yml` to this
    file too. `docker compose up -d` does not read `docker-compose.clickhouse.yml`, and the control
    plane does not start without the connection string.
  - The verification at the end of the upgrade also finds a version that you did not change, and a
    management API that does not work.
- **CBOM:** it names the two periods of the webhook signing key. It says that Kyberware encrypts the webhook
  secrets and the webhook signing keys itself, and that only the first webhook signing key comes from the
  master secret.

### Removed

- **Configuration:**
  - These keys had no effect and do not exist anymore: `Kyberware:Telemetry:ConsoleLogging`,
    `Kyberware:Identity:Oidc:ClientSecret`, `Kyberware:Webhooks:SignatureToleranceMinutes`,
    `Kyberware:Workers:DomainVerification:MaxRedirects`, `Kyberware:Persistence:MigrationsHistoryTable`
    and `Kyberware:Analytics:ClickHouse:RawRetentionDays`. If your configuration has one of them, delete
    it, above all the client secret. To switch the console log off, set
    `Logging__Console__LogLevel__Default` to `None`.
  - The `appsettings.json` file of the edge node does not have `Kyberware:Crypto:KeyRotationDays`
    anymore, because the key had no effect there.

### Fixed

- **Control plane (`kyberware-control`), changes that are stored:** this is about each change of a
  tenant, a domain, a short link or an application, and about the quarantine of a short link.
  - A change takes effect also when the caller closes the connection after the change is stored. Before,
    the edge nodes could use the old value for up to 10 minutes, for example the old consent mode, or a
    short link that is in quarantine now. They could use old association files for up to 15 minutes, and
    the keys of a suspended or deleted tenant could work for up to one minute more.
  - In this case, a retry with the same `Idempotency-Key` gets the complete answer. Before, this answer
    could be empty, or the control plane made the change again. A creation could then get `409` or make a
    second short link, and a deletion could get `404`.
  - When Valkey does not answer, a change that is stored does not get `500` anymore. The control plane
    logs a warning that names the host, the short link or the tenant. The edge nodes can use the old
    value until their cached entries expire.
  - If you put a short link in quarantine again, or release it again, the control plane tells the edge
    nodes again. Do this when the log has this warning.
  - A bulk import (`POST /api/v1/links/bulk`) is completed also when Valkey does not answer. Before, the
    answer broke off at the end, and a retry with the same `Idempotency-Key` got `409` for 24 hours.
- **Control plane (`kyberware-control`), tenants:**
  - When two changes of one tenant arrive at the same time, each entry of the audit log has the value
    that it replaced. Before, both entries could have the same old value.
  - When two requests create a tenant with the same slug at the same time, the second one gets `409`.
    Before, it got `500`.
- **Control plane (`kyberware-control`), shutdown:** the control plane also stops without an error when Valkey
  does not answer. Before, its process could end with an exception.
- **Control plane (`kyberware-control`), domains**, only with
  `KYBERWARE_REQUIRE_DOMAIN_OWNERSHIP_VERIFICATION=true`. The database now keeps the hour of the first
  counted click of each domain:
  - A domain that visitors used keeps its host while one of its links is in quarantine, also after the
    clicks are deleted (30 days by default). Before, the owner of the host could take it then and make
    the same short link again.
  - Without the DNS TXT record, a tenant cannot register the host of another tenant's domain that has a
    counted click, also when this domain has no links and no applications anymore.
  - The control plane counts a click up to about 75 minutes later, and only if its link still exists. A
    domain without links and applications can thus still lose its host when its links were deleted
    before that, or before the upgrade. With the experimental ClickHouse provider, no click is counted:
    a link in quarantine holds the host only while its clicks are stored, and the second rule does not
    apply. To keep the host in all cases, prove its ownership with `kyberware domains verify`.
- **Control plane (`kyberware-control`), webhooks:** two requests at the same time cannot exceed the
  limit of webhooks for a tenant. Before, both could succeed when one place was left.
- **Control plane (`kyberware-control`), your own webhook signing key (`Kyberware:Crypto:Keys` with the
  purpose `webhook`):**
  - `/.well-known/jwks.json` has your key from the start. Before, a replica published it only after its
    first signature, so a receiver did not find the key when it asked a replica that sends no webhooks.
  - The `Kyberware-Alg` header names the algorithm of your key, for example `HS256+Ed25519+MLDSA65`.
    Before, it was always `HS256+Ed25519`.
  - The signature check in the source code (`WebhookSignature`) reads a header with up to 8,192
    characters. Before, it refused the header of an `MLDSA65` or `Ed25519+MLDSA65` key, which has about
    4,600 characters.
  - `/.well-known/jwks.json` has `not_before` and `not_after` in UTC, also when you write them with an
    offset. Before, they had your offset. This is also true for a key with the purpose `token`.
- **Control plane (`kyberware-control`), direct opens:** an installed app gets its deep link also when
  the routing rule has `interstitial: never`. Before, `POST /v1/resolve-link` answered
  `matched: false`, and the app opened without the deep link.
- **Control plane (`kyberware-control`), times with an offset:** `starts_at` and `expires_at` of a short
  link, and `expires_at` of an API key, can have an offset, for example `2026-12-24T18:00:00+01:00`. The
  control plane stores the time in UTC. Before, the answer was `500`, and an import of many short links
  stopped at the first such row. This also repairs the options `--starts-at` and `--expires-at` of the CLI
  client on a computer whose time zone is not UTC. You do not need a new CLI client.
- **Control plane (`kyberware-control`), analytics:** when the rollups run for the first time later than
  7 days after the first click or SDK event, they now count all stored events, one week every 5 minutes.
  This is so after a change from the ClickHouse provider to PostgreSQL. Before, they counted only the
  last 7 days, and the reports lost the older clicks and conversions when the control plane deleted the
  events.
- **Control plane (`kyberware-control`), GeoIP refresh:**
  - The first download starts with the control plane. Before, it started after 7 days, and each restart began
    these 7 days again.
  - A source that stops in the middle of the download does not hold the refresh for ever. Before, the time
    limit ended when the answer began.
- **Control plane (`kyberware-control`), log events:** the event for a direct open (level `Debug`) has
  the number 5303. Before, it had the number 5401, as the warning that the rate limits cannot use
  Valkey.
- **Edge node (`kyberware-edge`), Valkey that is stopped or does not answer:**
  - A visitor does not wait for a stopped Valkey anymore. Before, a short link that was not in the memory of
    the edge node took about 12 seconds, and a page up to 24 seconds. Now the edge node reads it from
    PostgreSQL at once.
  - When Valkey hangs, a visitor waits for about one second at most, and only until the edge node gives up the
    connection. Before, each visitor waited for 5 to 24 seconds, also for a short link in the memory of the
    edge node, and some visitors got `500`.
  - The edge node waits for one answer of the shared cache for 0.2 seconds at most, and for 0.5 seconds for the
    rate limits, the consent form and the messages about changes. A larger `asyncTimeout` or `syncTimeout` in
    `ConnectionStrings__Valkey` does not change this. If an answer of your Valkey takes longer than 0.2 seconds,
    the edge node does not use the shared cache. Above 0.5 seconds, the consent form answers `503`, and a change
    applies only when the cached entry expires.
  - An edge node that starts while Valkey hangs is ready after 5 to 8 seconds. Before, it took 17 seconds.
- **Edge node (`kyberware-edge`), changes that did not reach an edge node:**
  - When one tenant changed thousands of domains, or repeated such a change, an edge node could lose the changes
    of other tenants, and the log did not say so. The old values, for example the old consent mode, stayed in
    use for up to 10 minutes. Now a repeated change does not take a second place in the queue. When more than
    4,096 different changes wait, the edge node drops all its cached entries, at most once in 5 seconds, and
    writes a warning.
  - With a PostgreSQL read replica (`ConnectionStrings__PostgresRead`), a visitor who came before the replica had
    a change brought the old values back into the cache, for all edge nodes and for up to 10 minutes, also after
    a quarantine or a stricter consent mode. Now the edge node drops the entries a second time, 3 to 6 seconds
    later. When the replica is more than 3 seconds behind, the old values can still stay for up to 10 minutes,
    so monitor its delay.
  - A change in the first seconds after a restart of Valkey, or during another interruption of its connection, did not
    reach the edge nodes, and no log line said so. For example, a short link in quarantine still opened its target
    for up to 30 seconds. Now an edge node drops all its cached entries when it receives messages again, and writes a
    warning. The control plane does not drop a message anymore while its connection is not back: it waits, and it
    logs a warning (event 5902) when the message cannot go out.
  - An edge node that started without Valkey handled each change several times when Valkey was back. Now it
    handles each change once.
- **Control plane (`kyberware-control`), Valkey that hangs:** a request does not get `500` anymore when the control
  plane gives up a connection to Valkey that does not answer. The rate limits then use the counters of the
  replica, and login hints come from PostgreSQL.
- **Edge node (`kyberware-edge`), crash during a change of the GeoIP database:** the edge node does not stop
  anymore when you overwrite the database file in place, for example with `cp`. In `1.0.0-a2`, a visitor who
  came while you copied the file ended the process of the edge node. After the copy, the country of a visitor
  could be wrong for up to 60 minutes. You do not need to change anything.
- **Edge node (`kyberware-edge`), redirect in place of the interstitial**, only with
  `Kyberware:Edge:Interstitial:Enabled=false`: this redirect now has the header
  `Cache-Control: no-store`, like every other redirect of a short link. Before, a cache in front of the
  edge node could keep the answer to one visitor and give it to others, with the click identifier and
  the app store of the first visitor. If your cache keeps redirects, clear it after the upgrade.
- **CLI client (`kyberware`), texts:**
  - The text of the consent mode `off` says that Kyberware counts clicks without data about the visitor
    and stores nothing from your apps. The text of `aggregate_only` names the hash of the IP address. If
    your privacy notice uses the old texts, correct it.
  - The help of `--consent-mode` in the commands `workspace` and `workspaces` says that the consent mode
    also decides what the server stores about app installs.
  - The note about a domain that is not verified, and the question of `domains edit --deactivate`, say when
    another workspace can take the host.
  - `privacy erase` says that the stored webhook deliveries do not have the install id anymore. Before,
    it said the opposite.
- **Web SDK (`@kyberware/web`):**
  - When a page starts without attribution consent, the SDK deletes the installation ID and the answer of
    `resolve()` that an earlier page stored. Before, a page that did not call `resolve()` could leave them
    in the browser, for example when the visitor withdrew the consent in a different tab.
  - When a visitor withdraws the attribution consent and gives it again while `resolve()` runs, the SDK
    does not keep the answer. Before, it stored the answer in `sessionStorage`, together with the
    installation ID that the withdrawal had deleted.
- **Database migration:** it waits for a running backup (`pg_dump`) for up to 10 minutes. Before, it
  ended with an error after 30 seconds, also without a new migration, and Docker Compose then did not
  start the new edge node and the new control plane.
- **Control plane (`kyberware-control`), OpenAPI document:**
  - The copy in the repository names OpenAPI version 3.1, as the document that the control plane serves.
    Before, the copy named version 3.2.
  - The document and `README.md` say that some errors, for example `401` and `403`, have a type of
    RFC 9110. Before, they said that each type is under `https://kyberware.net/problems/`. If your client
    selects errors by their type, check it.
  - It lists the `404` and the `413` answer of `POST /v1/claim-codes`, and it says that a server of
    yours calls this route. Before, it said that the edge node calls it.
  - It says that a tenant that is created without a consent mode gets the default of the deployment
    (`KYBERWARE_CONSENT_MODE`). Before, it always named `aggregate_only`.
  - It says that a webhook delivery that you send again (`POST /api/v1/webhooks/deliveries/{id}/replay`)
    gets a new signature. Before, it said that the delivery keeps its first signature.
- **Documentation:**
  - `sdk/web/README.md` says what the Web SDK keeps in the browser and what it sends. Before, it said that
    the installation ID is always in `localStorage`, and it did not name the answer of `resolve()` in
    `sessionStorage`.
  - The guides of the iOS and Android SDKs say that the SDK creates an installation ID at its start,
    without consent, and that it reports a `link_open` also after a refusal. They tell you how to start
    the SDK only after the user agrees.
  - `README.md` says that in `aggregate_only` the control plane stores which installation opened which
    short link, when a short link opens an installed app. If your privacy notice uses the old text, correct
    it. `README.md` also says that the Web SDK drops a `link_open` too when the analytics consent is
    missing.
  - `README.md`, `docs/cli.md` and `docs/arch.md` say that the erasure of an installation leaves claim
    codes, login hints and click events, because they have no `install_id`, and when they are deleted.
  - The guides of the SDKs say that a match needs a domain of the link without a stricter consent mode.
  - `README.md` has the correct limits of the SDK endpoints.
  - The API reference and the message for a missing rule ID do not say anymore that a click stores the
    rule ID, because it does not.
  - `docs/clickhouse-sync.md` says how long raw events stay in PostgreSQL with the ClickHouse provider.
    The daily job in the old version kept them for 180 days: its number `30` is the number of days for
    which the job makes partitions in advance. If you use this job, give the days to keep as the second
    number, for example `kyberware_click_events_maintain(7, 30)` and
    `kyberware_sdk_events_maintain(7, 30)`. The job then deletes the older raw events.
  - `deploy/.env.example`, the `values.yaml` of the Helm chart and the `appsettings.json` of the edge node
    say where to find all configuration keys. Before, they said that the two `appsettings.json` files
    have all of them.
  - `README.md` names a limit that the earlier versions have too: the rate limits for short links, QR
    codes and the management API permit more requests than the configuration says.
  - `docs/arch.md` names more known gaps of the SDK routes. The limit of `POST /v1/resolve-link` does
    not stop a caller that sends a new `install_id` in each call. The consent mode `off` of a domain
    does not stop the `link_open` events of this domain while the domain is switched off.

### Security

- **Control plane (`kyberware-control`), consent (`POST /v1/claim-codes`):** the control plane checks the
  consent mode of the tenant and of the domain of the clicked link before it issues a claim code.
  - When this mode is not `full`, the answer is `400` with the reason `consent_mode`. Before, the control
    plane stored the click identifier and issued a code in each mode, but nobody could redeem a code
    outside the mode `full`. If your server calls this route, do not show a code after this answer.
  - If the link is not known or not found, the strictest consent mode among the domains of the tenant
    applies. The edge node stores a click shortly after the redirect, normally in less than a second. If
    your domains have different consent modes, send `link_id`, or call the route again after a second.
  - The code has the link of the stored click, also when your server sends a different link. For a click of
    another tenant, the answer is `404`.
  - The metric `kyberware.attribution.claim_code` counts each refused call with the new outcome
    `consent_mode`.
- **Control plane (`kyberware-control`), GeoIP refresh:** the download goes through the same guard against
  internal addresses as a webhook, also for each redirect. The licence key goes only to the server that the
  configured URL names. The size limit also counts the content of a compressed file.
- **Verification of downloads:** use `cosign` 3.1.6 or later. Versions 3.0 to 3.1.2, and version 2 up to
  2.6.4, can report "Verified OK" for a file that somebody replaced together with its signature bundle
  (GHSA-fx35-mq7g-6g98). If you verified a download of an earlier release with such a version, verify it again.
- **Docker Engine:** use 29.8.2 or later if you can. It fixes CVE-2026-92543: a forged DNS answer can switch off
  the TLS check when Docker downloads an image.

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

[Unreleased]: https://github.com/MAGORS-organisation/Kyberware.NET/compare/v1.0.0-a3...HEAD
[1.0.0-a3]: https://github.com/MAGORS-organisation/Kyberware.NET/releases/tag/v1.0.0-a3
[1.0.0-a2]: https://github.com/MAGORS-organisation/Kyberware.NET/releases/tag/v1.0.0-a2
[1.0.0-a1]: https://github.com/MAGORS-organisation/Kyberware.NET/releases/tag/v1.0.0-a1
