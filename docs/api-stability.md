# Kyberware API Stability

**Audience:** developers that integrate with Kyberware, system administrators, and contributors.
**Purpose:** this file says which interfaces become stable with `1.0.0-b1`, how they can change after it, and which
breaking changes are planned before it.

Until `1.0.0-b1`, each release can change an interface. [CHANGELOG.md](../CHANGELOG.md) names each change. If you write a
client now, follow the conventions in section 3, and read section 4 for the interfaces that you use.

---

## 1. Interfaces That Become Stable

| Interface | Reference |
| :--- | :--- |
| Management API (`/api/v1/*`), SDK routes (`/v1/*`), `POST /abuse-reports`, and `GET /.well-known/jwks.json` | [OpenAPI document](../src/Kyberware.Control/openapi/kyberware-control.json) |
| Problem types (`https://kyberware.net/problems/*`) and their extension members | [OpenAPI document](../src/Kyberware.Control/openapi/kyberware-control.json) |
| Webhooks: the event types, the payloads, and the headers `Kyberware-Signature`, `Kyberware-Alg`, and `Kyberware-Event` | [JSON schemas](../tests/Kyberware.ContractTests/Contracts) |
| Public routes of the edge node: `/{slug}`, `/{slug}/qr`, and the association files, with the query parameters below | [docs/arch.md](arch.md) |
| Configuration: the variables of `deploy/.env.example`, the values of the Helm chart, the keys in the `appsettings.json` file of each service, and the keys that `README.md` or `docs/cli.md` tells you to set | These files |

The edge node has these query parameters:

- `/{slug}` reads the consent of the visitor from `dl_consent`: `all`, `analytics`, or `none`. Each other value is a
  refusal. Without `dl_consent`, it reads `gdpr`, a parameter of the IAB Transparency and Consent Framework: `0` is the
  same as `all`, and each other value is a refusal. The header `Sec-GPC: 1` is always a refusal.
- `/{slug}` copies these parameters to the target URL: `utm_source`, `utm_medium`, `utm_campaign`, `utm_term`,
  `utm_content`, `gclid`, `fbclid`, `ttclid`, `msclkid`, `twclid`, `li_fat_id`, `igshid`, and `ref`. It does not copy
  other parameters, and it does not change a parameter that the target URL already has.
- With `_dl=preview`, `/{slug}` stores no click event.
- `/{slug}/qr` reads `format` (`svg` or `png`), `size` (64 to 2048 pixels), `ecc` (`L`, `M`, `Q`, or `H`), and `logo`
  (`1` or `0`). A `size` outside this range gives the nearest permitted size.
- The edge node adds `dl_cid`, the click identifier, to the target URL, the deep link, and the install referrer, if the
  consent permits it.

These parts can change in each release, also after `1.0.0-b1`:

- the database schema;
- a configuration key that is not in these files;
- the log messages and the HTML of the interstitial;
- the commands, the options, and the output of the CLI client. `CHANGELOG.md` names each change. In a script, use
  `--output json` and the [exit codes](cli.md#exit-codes).

This document makes no promise yet for other parts, for example the metrics, and the classes and the functions of the
SDKs. `CHANGELOG.md` names each change of them.

## 2. Rules from 1.0.0-b1

These changes do not break a client, and each release can have them. A client must accept them:

- a new route, a new optional member of a request, or a new member of an answer;
- a new value in an answer, for example a new event type, status, or problem type;
- a new configuration key, if its default keeps the behavior.

These changes break a client. Only a new major version can have them:

- a route, a parameter, a member, a value, a problem type, or a configuration key that is removed or gets a new name;
- a new type, unit, or meaning;
- a new required member, or a stricter check;
- a different status code or problem type for the same cause.

An interface that must go becomes deprecated first. `CHANGELOG.md` and the OpenAPI document name it, and its answers have
the header `Deprecation` (RFC 9745). It works until the next major version. The only exception is the correction of a
vulnerability, if no compatible correction is possible.

## 3. Conventions

Each new route follows these conventions. Section 4 lists the interfaces that do not follow them yet.

- **Names:** query and path parameters, members, and the values that Kyberware defines are in snake_case. Some values have
  more than one part, for example the event type `link.created` and the scope `links:read`. Problem types are in
  kebab-case.
- **Identifiers:** an identifier is a string. A short link has a decimal number, and each other resource has a UUID. Other
  identifiers, for example `click_id` and `kid`, have no fixed form.
- **Times:** a time is an ISO 8601 text. In an answer, it is in UTC. In a request, write `Z` or an offset, for example
  `2026-12-24T18:00:00+01:00`: the control plane converts the time to UTC. The name of a time ends with `_at`. The only
  other names are `ts`, `at`, `bucket`, `from` and `to` for a period, and `not_before` and `not_after` for a signing key.
- **Durations:** a duration has its unit in its name, for example `elapsed_ms`. Only `expires_in` has no unit: it is in
  seconds.
- **Absent values:** an answer omits a member that has no value. An empty list or object stays in the answer as `[]` or
  `{}`. Only the files in the archive of `GET /api/v1/exports/tenant` have `null`. They have a layout of their own, and
  `manifest.json` has its version.
- **Lists:** a list has the query parameters `limit` and `cursor`. It answers with an object that has `items`. If this
  object has `next_cursor`, there can be more items: send this value as `cursor`. The last page can be empty.
- **Errors:** an error of the control plane is a problem document (RFC 9457). Use its `type`, not its `title` or its
  `detail`.

## 4. Planned Breaking Changes

Each change in this section is planned for `1.0.0-b1`. The change that corrects an item also removes it from this list.
The other items keep their numbers, so the numbers can have gaps. `1.0.0-b1` is possible only when the list is empty.

### 4.1 Management API

| No. | Now | From `1.0.0-b1` |
| :--- | :--- | :--- |
| 1 | Some parameters are in camelCase: `domainId`, `campaignId`, `isActive`, `includeArchived`, `includeDeleted`, `includeRevoked`, `onlyActive`, `subscriptionId`, `includePayload`, and `intervalSeconds`. `includeArchived` adds the quarantined short links, not the archived ones. The path parameters `linkId`, `reportId`, `keyId`, and `installId` have such names in the OpenAPI document. | `domain_id`, `campaign_id`, `is_active`, `include_quarantined`, `include_deleted`, `include_revoked`, `subscription_id`, `include_payload`, and `interval_seconds`. `include_deleted` replaces `onlyActive` (change 3). The path parameters are `link_id`, `report_id`, `key_id`, and `install_id`. |
| 2 | Each route ignores a query parameter that it does not know, and most routes ignore such a member. For example, `GET /api/v1/links?domain_id=…` answers with the short links of all domains. | `/api/v1/*` answers `400` (`validation-failed`) and names the unknown parameter or member. The SDK routes continue to ignore an unknown member, because an app can be newer than the server. |
| 3 | `GET /api/v1/webhooks` and `GET /api/v1/webhooks/deliveries` answer with an array. The list of webhooks also has the removed ones. | They answer with `items`, as each list. The removed webhooks are in the list only with `include_deleted=true`. |
| 4 | These lists have no `cursor`, and most of them have no `limit`: `GET /api/v1/abuse-reports`, `GET /api/v1/admin/abuse-reports`, `GET /api/v1/api-keys`, `GET /api/v1/apps`, `GET /api/v1/apps/{id}/sdk-keys`, `GET /api/v1/domains`, `GET /api/v1/domains/{id}/verifications`, `GET /api/v1/links/templates`, `GET /api/v1/links/{id}/versions`, `GET /api/v1/tenants`, `GET /api/v1/webhooks`, and `GET /api/v1/webhooks/deliveries`. Some of them stop at a fixed size and do not say so, for example templates at 200 and tenants at 500. If the answer has `total`, it is the number of items in the answer, not of all items. | Each list has `limit` (50 by default), `cursor`, and `next_cursor`. `total` is removed. |
| 5 | In the body of a `PATCH`, `null` does not change a member, and an empty text clears it. Thus you cannot clear `starts_at`, `expires_at`, and `campaign_id` of a short link. `PATCH` replaces a full template. | An absent member does not change. `null` clears the member. Another value replaces it. This is the same for each resource. |
| 6 | One cause can have different problem types. `401`, `403`, and a body or a parameter that the control plane cannot read have a type of RFC 9110. A body that is too large has one of three types. A quota has the type `rate-limited` with `409`. The types `not-found`, `tenant-slug-taken`, `single-tenant-limit`, `payload-too-large`, and `too-many-streams` are not in the OpenAPI document. A problem has two members for the trace: `traceId` and `trace_id`. | Each cause has one type: `unauthorized`, `forbidden`, `validation-failed` with the name of the member or the parameter, `payload-too-large`, and the new type `quota-exceeded`. The OpenAPI document has all types. A problem has only `trace_id`. |
| 7 | A route that does not exist answers `401` without a key, and `403` with a key. A wrong method and a wrong `Content-Type` get the same answers, also on a route that needs no key. | `404` (`not-found`), `405`, and `415`. Thus a client knows that the server does not have the route, and a wrong request does not look like a wrong key. |
| 8 | `POST /v1/claim-codes` is for your server. It needs an API key with the scope `links:read`, but it stores data. | `POST /api/v1/claim-codes` with the scope `links:write`. Then `/v1/*` has only routes for SDK keys. |
| 9 | Two routes do the same as a different one. `GET /api/v1/analytics/installs` answers as `GET /api/v1/analytics/clicks`. `GET /api/v1/links/{id}/simulate` does the same as `POST`, but its parameter for the browser is `ua` and not `user_agent`. | `GET /api/v1/analytics/timeseries` and `POST /api/v1/links/{id}/simulate`. |
| 10 | `value` in `GET /api/v1/analytics/breakdown` adds amounts of different currencies. | `values` has one amount for each currency. |
| 11 | The keys of the analytics dimension `ab_variant` are the numbers of the buckets, not the names of the variants. | The dimension is `ab_bucket`. |
| 12 | `trace` in the answer of a simulation is a list of English sentences. | `trace` is a list of objects with the rule, the result, and the reason. |
| 13 | `min_app_version` of an application has no function. Only the export of the tenant shows it. | The member is removed. |
| 14 | One resource has two names. Its routes are `/api/v1/links/templates`, but a short link has a `campaign_id`. | The routes are `/api/v1/campaigns`. |
| 20 | `snapshot` in `GET /api/v1/links/{id}/versions` is the row of the database. Its `id` is a number. `routing_rules`, `utm`, and `og_meta` are texts that hold JSON, and the values in the rules have a different spelling, for example `AppOrStore`. `created_at` and `updated_at` can be wrong. | `snapshot` has the members of `GET /api/v1/links/{id}`, also for a version that was stored before. |
| 21 | Some values that are not valid give no error. A `cursor` that is not valid gives the first page again. An unknown value of `include_bots` is the same as `false`. Most routes replace a `limit` that is too small or too large with the nearest permitted value, and `GET /api/v1/analytics/stream` does this with `intervalSeconds`. The simulation accepts each text as `platform` and `channel`. | `400` (`validation-failed`) with the name of the parameter. |

### 4.2 SDK Routes

| No. | Now | From `1.0.0-b1` |
| :--- | :--- | :--- |
| 15 | `POST /v1/login-hints` answers with the current time in `expires_at` when `accepted` is `false`. | `expires_at` is absent when `accepted` is `false`. |

### 4.3 Configuration

| No. | Now | From `1.0.0-b1` |
| :--- | :--- | :--- |
| 17 | The names of `Kyberware:Edge:Interstitial:AutoRedirectMs` and `Kyberware:Edge:BotDetection:VerificationTimeoutMs` end with `Ms`, but a different key ends with `Milliseconds`. | `AutoRedirectMilliseconds` and `VerificationTimeoutMilliseconds`. |
| 18 | `KYBERWARE_ALLOW_TENANT_SELF_SERVICE` (`Kyberware:Control:AllowTenantSelfService`, Helm: `control.config.allowTenantSelfService`) lets the owner of the only tenant administer the installation. Its name does not say this. | `KYBERWARE_SINGLE_TENANT` (`Kyberware:Control:SingleTenant`, Helm: `control.config.singleTenant`). |
| 19 | The `appsettings.json` files have keys that must keep their values: `SlugSequenceName`, `SlugFeistelRounds`, `ApiKeyPrefix`, `SdkKeyName`, and `QrPathSuffix`. | These keys are not in the files, so they are not a stable interface. |

### 4.4 Additions That Do Not Break a Client

The OpenAPI document must also be complete before `1.0.0-b1`:

- the query parameters of the analytics routes: `from`, `to`, `grain`, `link_id`, `campaign_id`, `country`, `platform`,
  `include_bots`, and `limit`;
- the credential that each route needs;
- the answers `400`, `401`, `403`, `409`, `413`, `429`, and `503` of each route that can give them;
- the header `Idempotency-Key`, and the headers `Retry-After` and `Idempotency-Replayed` of the answers;
- the permitted values, for example of `role`, `status`, and `consent_mode`;
- the extension members of a problem document, for example `errors`, `reason`, and `trace_id`.

An answer must have each member that a request can set. Now, `play_signing_fingerprints` of an application and
`default_og` of a domain are not in the answers.

## 5. Decisions to Keep an Interface

- The identifier of a short link is a string, because not each JSON reader can hold a number of 64 bits.
- Each value in `data` of a webhook event is a string.
- `tz_offset` is in minutes, and `ts` is the time of an event or of a consent. The SDKs send these names.
- `POST /abuse-reports` has no version in its path, because it is a public address for each person.
- When the control plane refuses a value that is not valid, the status is `400`. Only a target URL that is not safe and a
  short link that is too large give `422`. In a bulk import, the row has the error. Section 4 names the values that the
  control plane does not refuse yet.
- `domain_ids` of an application ignores a domain that is not in the tenant. The answer has only the stored domains.
- The edge node reads `KYBERWARE_EDGE_SECRET` from the key `Kyberware:Crypto:MasterSecret`. Docker Compose and Helm set
  this key.
