# Kyberware API Stability

**Audience:** developers that integrate with Kyberware, system administrators, and contributors.
**Purpose:** this file says which interfaces are stable from `1.0.0-b1`, and how they can change.

[CHANGELOG.md](../CHANGELOG.md) names each change. If you write a client, follow the conventions in section 3.

---

## 1. Stable Interfaces

| Interface | Reference |
| :--- | :--- |
| Management API (`/api/v1/*`), SDK routes (`/v1/*`), `POST /abuse-reports`, and `GET /.well-known/jwks.json` | [OpenAPI document](../src/Kyberware.Control/openapi/kyberware-control.json) |
| Problem types (`https://kyberware.net/problems/*`) and their extension members | [OpenAPI document](../src/Kyberware.Control/openapi/kyberware-control.json) |
| Webhooks: the event types, the payloads, and the headers `Kyberware-Signature`, `Kyberware-Alg`, and `Kyberware-Event` | [JSON schemas](../tests/Kyberware.ContractTests/Contracts) |
| Public routes of the edge node: `/{slug}`, `/{slug}/qr`, and the association files, with the query parameters below | [docs/arch.md](arch.md) |
| Configuration: the variables of `deploy/.env.example`, the values of the Helm chart, the keys below `Kyberware` and `ConnectionStrings` in the `appsettings.json` file of each service, and the keys that `README.md` or `docs/cli.md` tells you to set | These files |
| Public classes and functions of the SDKs | The guides of the [Web SDK](../sdk/web/README.md), the [Android SDK](../sdk/android/README.md), and the [iOS SDK](../sdk/ios/README.md) |

The folder [Contracts/released](../tests/Kyberware.ContractTests/Contracts/released) has these interfaces for programs, but not
the SDKs. For example, `edge.json` has the statuses of the edge node, and `settings.json` has each setting with its default and
its permitted values. In the Git tag of a release, the folder has the interfaces of this release. A test compares each later
version with it. For the SDKs, three programs use each public name: [consumer](../sdk/web/consumer) of the Web SDK,
[consumer](../sdk/android/consumer) of the Android SDK, and [Consumer](../sdk/ios/Consumer) of the iOS SDK. When a name is gone
or has a different form, their build stops.

Each answer of `/api/v1/*` has the header `Kyberware-Api-Version`. Its value is the major version of the management API.

The edge node has these query parameters:

- `/{slug}` reads the consent of the visitor from `dl_consent`: `all`, `analytics`, or `none`. Each other value is a
  refusal. Without `dl_consent`, it reads `gdpr`, a parameter of the IAB Transparency and Consent Framework: `0` is the
  same as `all`, and each other value is a refusal. The header `Sec-GPC: 1` is always a refusal.
- `/{slug}` copies these parameters to the target URL: `utm_source`, `utm_medium`, `utm_campaign`, `utm_term`,
  `utm_content`, `gclid`, `fbclid`, `ttclid`, `msclkid`, `twclid`, `li_fat_id`, `igshid`, and `ref`. It does not copy
  other parameters or a value of more than 512 characters, and it does not change a parameter that the target URL
  already has.
- With `_dl=preview`, `/{slug}` stores no click event.
- `/{slug}/qr` reads `format` (`svg` or `png`; default: `svg`), `size` (64 to 2048 pixels; default: `512`), `ecc` (`L`,
  `M`, `Q`, or `H`; default: `M`), and `logo` (`1`, `0`, `true`, or `false`; default: `1`). A `size` outside its range gives
  the nearest permitted size. Each other value is an error (`400`).
- The edge node adds `dl_cid`, the click identifier, to the target URL, the deep link, and the install referrer, if the
  consent permits it.

These parts can change in each release:

- the database schema;
- a configuration key that is not in these files;
- the log messages and the HTML of the interstitial;
- a header of an answer that neither the OpenAPI document nor this document names;
- the text in `detail` of a step in the `trace` of a simulation. Use `reason`;
- the commands, the options, the environment variables, and the output of the CLI client. `CHANGELOG.md` names each change.
  In a script, use `--output json` and the [exit codes](cli.md#exit-codes);
- in the SDKs, the log messages, `BuildConfig` of the Android SDK, and the HTML of the smart banner of the Web SDK.

This document makes no promise yet for other parts. Examples are the metrics, and the names of the operations and the
schemas in the OpenAPI document. A generated client gets the names of its methods and types from them. `CHANGELOG.md` names
each change of these parts.

## 2. Rules

These changes do not break a client or an installation, and each release can have them. A client must accept them:

- a new route, a new optional member of a request, or a new member of an answer;
- a new value in an answer, for example a new event type, status, or problem type. The OpenAPI document and the JSON
  schemas have the known values of an answer as `examples`, and not as `enum`;
- a new configuration key, if its default keeps the behavior;
- a different default of a configuration key. `CHANGELOG.md` names it;
- a check that permits more than before, for example a longer text in a request;
- a new or a lower limit for requests in a period or at the same time, if the route has the status `429` in the OpenAPI
  document. `CHANGELOG.md` names it;
- a further part of the signature of a webhook, and a further kind of key (see below).

**Signature of a webhook:** a later release can add a further part to the header `Kyberware-Signature`, for example a version
next to `v1` and `v2`, or an identifier of its key. It can add a further name to the header `Kyberware-Alg`, and a key with
another `kty`, `alg`, or `crv` to `/.well-known/jwks.json`. A receiver ignores each part and each key that it does not know, and
it checks the signature with the ones that it knows. `t`, `v1`, `v2`, and `kid` keep their meaning: `kid` names the key of `v2`.
To find the algorithm of `v2`, use the `alg` of this key, and not `Kyberware-Alg`. `v1` signs `<t>.<body>`, and `v2` signs
`<t>.<webhook ID>.<body>`, with the `id` of the webhook as the API writes it. A further part with a key of the server also signs
the webhook ID. The header `Kyberware-Signature` can have up to 8,192 characters.

These changes break a client. Only a new major version can have them:

- a route, a parameter, a member, a value, a problem type, or a configuration key that is removed or gets a new name;
- a new type, unit, or meaning, or a different default of a parameter or of a member of a request;
- a new required member or configuration key, or a stricter check;
- a member that was always in an answer and can be absent now;
- a different status code or problem type for the same cause.

An interface that must go becomes deprecated first, and it works until the next major version. `CHANGELOG.md` and section 4
name it:

- **Route:** it has `deprecated: true` in the OpenAPI document. Each of its answers has the header `Deprecation` (RFC 9745)
  with the date, and the header `Link` with the address of this document. The log of the control plane names each tenant
  that uses the route.
- **Parameter or member:** it has `deprecated: true` in the OpenAPI document or in the JSON schema.
- **Configuration key:** the service uses its value, and writes a warning to its log at each start.
- **Name in an SDK:** the compiler or the editor shows a warning with the new name.

The only exception is the correction of a vulnerability, if no compatible correction is possible. `CHANGELOG.md` then has the
number of the advisory.

**SDKs:** the source code of your app or your page continues to compile and to work with each later SDK of the same major
version. These changes do not break it, and each release can have them:

- a new class, function, or member, and a new parameter with a default;
- a new value of an enumeration, or of a type with a list of texts in TypeScript. Write an `else` branch in Kotlin, and a
  `default` branch in Swift and in TypeScript;
- a different constructor of a type that the SDK gives you, for example of `DeferredLink`. In Kotlin, the same is true for
  its functions `copy` and `componentN`;
- a newer minimum version of Android, iOS, Xcode, or Kotlin. `CHANGELOG.md` names it.

## 3. Conventions

Each route follows these conventions.

- **Names:** query and path parameters, members, and the values that Kyberware defines are in snake_case. Some values have
  more than one part, for example the event type `link.created` and the scope `links:read`. Problem types are in
  kebab-case. The spelling of a name must be exact: `Limit` is not `limit`. Send a value that has a name as the OpenAPI
  document writes it, for example `web`, and not as a number. The spelling must be exact for `action` and `interstitial`
  of a routing rule and for an event type of a webhook: `Web` is refused. For each other value, for example `platform`,
  `grain`, or `consent_mode`, upper and lower case make no difference. An answer has the names as the OpenAPI document
  writes them. The values in the `snapshot` of a version and in
  the archive of a tenant have these names too, also when an older release stored them. Thus you can send their routing
  rules back without a change.
- **Unknown names:** `/api/v1/*` refuses a query parameter or a member that the route does not have, and one that is in
  the request more than once. The answer is `400` with the type `validation-failed`, and `errors` has the name. `/v1/*`
  ignores an unknown member, because an app can be newer than the server. `POST /abuse-reports` ignores it too, because
  such a report is still a report. But it refuses a member that is there more than once.
- **Identifiers:** an identifier is a string. A short link has a decimal number, and each other resource has a UUID. Other
  identifiers, for example `click_id` and `kid`, have no fixed form.
- **Times:** a time is an ISO 8601 text. In an answer, it is in UTC. In a request, write `Z` or an offset of hours and
  minutes, for example `2026-12-24T18:00:00Z` or `2026-12-24T19:00:00+01:00`: the control plane converts the time to UTC.
  A time without `Z` and without an offset is UTC. The seconds and their fraction are optional. `/api/v1/*` refuses each
  other form (`400`). In a query string, write `+` as `%2B`. The name of a time ends with `_at`. The only other names are
  `ts`, `at`, `bucket`, `from` and `to` for a period, and `not_before` and `not_after` for a signing key.
- **Durations:** a duration has its unit in its name, for example `elapsed_ms`. Only `expires_in` has no unit: it is in
  seconds.
- **Absent values:** an answer omits a member that has no value. An empty list or object stays in the answer as `[]` or
  `{}`. Only the files in the archive of `GET /api/v1/exports/tenant` have `null` (see section 5). In a `POST` of the
  management API, `null` is the same as an absent member, if the OpenAPI document permits `null` for this member. Each
  other member refuses `null` (`400`). The same is true for a parameter in `utm` and for an item of a list. For example,
  `scopes` of a new API key cannot be `null`, because a key without scopes can do all that its role permits. In a query
  string of the management API, an empty text is the same as an absent parameter, for example `search=`. A parameter of
  another type (a number, a time, a UUID, or `true` and `false`) and `cursor` cannot be empty (`400`).
- **Changes:** in the body of a `PATCH`, an absent member does not change. `null` clears the member, and another value
  replaces it. A list or an object is replaced as a whole. A member that must have a value, for example `target_url`,
  refuses `null` (`400`). The OpenAPI document says which members permit `null`. For a text that you can clear, an empty
  text is the same as `null`.
- **Routing rules of a later release:** a later release can add an action or a condition. During a rolling upgrade, and
  after you go back to the previous release, an older release then finds it in a stored rule.
  - A rule with a condition that the release does not know does not match, so no visitor gets a target that is meant for
    others. Only a rule with the action `block` applies without this condition, as soon as its other conditions match. If
    such a rule has no other condition, it blocks each visitor of the short link until all edge nodes know the condition.
  - An action that the release does not know makes all rules of the short link unreadable. The edge node answers `404`, and
    `POST /v1/resolve-link` answers `matched: false`. The nodes that know the action continue to serve the short link.
  - An answer of the management API has the unknown condition in `when`. A request with this condition gets `400`, as for
    each other unknown name. Thus you cannot remove a condition without a sign when you send the rules back.
  - A later release adds a condition only as a new member of `when`. It never adds one beside `when`, or a new member to a
    condition that exists, for example to `time_window`: an older release would ignore it there, and the rule would match
    too many visitors.
  - An older release also ignores a new member of `then`, and its answers do not have it. So a later release adds only a
    member without which the rule still sends each visitor to the correct target.
- **Lists:** a list has the query parameters `limit` (1 to 200, 50 by default) and `cursor`. It answers with an object
  that has `items`. If this object has `next_cursor`, there can be more items: send this value as `cursor`, with the same
  filters. The last page can be empty. An item that somebody adds or removes in the meantime does not move the other
  items. The form of a cursor is not a part of the API, and a new release can refuse an old cursor. Then read the list
  from the start. A report of `/api/v1/analytics/*` is not a list: it has no pages, and its `limit` has a range of its own.
- **Limits of a request:** the OpenAPI document says how long a text can be, and how many items a list can have. An emoji can
  count as two or more characters. A body of `/api/v1/*` can have at most 1 MiB if the text of the route has no other size.
  A larger one gets `413` with the type `payload-too-large`. The body of `POST /api/v1/links/bulk` can have 64 MiB. A larger
  import without a `Content-Length` ends at this limit: the last line of the answer has the error `payload-too-large`, and
  the short links of the rows before it exist. The body of `POST /abuse-reports` can have 128 KiB. An answer can have a longer
  value than a request, because an older release stored it.
- **Limits for the number of requests:** each route that has the status `429` in the OpenAPI document can refuse a request.
  The reason is too many requests in a period or at the same time. The control plane did not act on the refused request.
  Wait for the number of seconds in `Retry-After`, and then send it again. A client must handle this answer, because a
  later release can have a lower limit. [README.md](../README.md#rate-limits) has the limits of this release.
- **Errors:** an error of the control plane is a problem document (RFC 9457). Use its `type`, not its `title` or its
  `detail`. One cause has one type, and `about:blank` is the type of an error that has no type of its own.
  `validation-failed` of `/api/v1/*` has `errors`: the name of a parameter or a member, and what is wrong with it. It can
  have only some of the wrong parameters or members. Correct them, and send the request again.
  `not-found` with the `reason` `unknown_path` is about the path. Without it, the resource does not exist. `trace_id`
  finds the request in the log of the control plane.

## 4. Deprecated Interfaces

| Interface | Use | Deprecated since |
| :--- | :--- | :--- |
| Android SDK: `trackEvent(event)` | `track(event)` | `1.0.0-b1` |
| iOS SDK: `updateConsent(_:)` | `setConsent(_:)` | `1.0.0-b1` |

## 5. Decisions to Keep an Interface

- The identifier of a short link is a string, because not each JSON reader can hold a number of 64 bits.
- A `PATCH` replaces an object as a whole. It is not a JSON Merge Patch (RFC 7396), which changes single members of an
  object.
- Each value in `data` of a webhook event is a string.
- `tz_offset` is in minutes, and `ts` is the time of an event or of a consent. The SDKs send these names.
- `POST /abuse-reports` has no version in its path, because it is a public address for each person.
- `POST /api/v1/claim-codes` does not accept `Idempotency-Key`. The control plane stores only a hash of the code, so it
  cannot give the same answer again.
- An amount in `values` of a breakdown has no `currency` when the app sent no currency code of three letters.
- When the control plane refuses a value that is not valid, the status is `400`. Only a URL that is not safe and a short
  link that is too large give `422`. The URL is a target of a short link, or the `store_url` of an application. In a bulk
  import, the row has the error.
- An identifier in a body that names no object of the tenant is a value that is not valid, for example `domain_id` or
  `campaign_id` of a short link, or an item of `domain_ids` of an application. The answer is the same for an object of a
  different tenant.
- `POST /api/v1/claim-codes` is different, because the click is the resource that this route exchanges:
  - A `click_id` that is not from this installation is a value that is not valid (`400`).
  - A click of a different tenant gives `404`, and so does a `link_id` that the tenant does not have.
  - A click that is not stored yet gets a code, because the edge node stores a click shortly after the redirect. When an app
    redeems the code, the stored click gives the short link.
- A campaign can have values that a short link cannot have, for example an unsafe target URL or routing rules without a
  default rule. Thus you can store a campaign that is not complete. The control plane checks these values when a new short
  link gets them. The answer to this request then has the error, with the name of the member of the short link. When you
  store a campaign, the control plane checks the form of the request, `name`, and `og`. It also checks each limit for the
  length of a text and for the number of items. These limits are the same as for a short link. Only a text in a routing rule
  has no limit of its own in a campaign.
- The archive of `GET /api/v1/exports/tenant` has a layout with a version of its own, which is in `manifest.json`. A member
  that the API has too has the same name and the same value in the archive. These differences stay:
  - A member without a value is `null`, so each line of a file has the same members.
  - The lines have no `tenant_id`, because `manifest.json` has it for all files.
  - The archive does not have what the control plane calculates for an answer: `host`, `short_url`, and `qr_url` of a short
    link, `warnings` of an application, and `ownership_txt_host` and `ownership_txt_value` of a domain. The hosts are in
    `domains.ndjson`, and a different installation calculates the other values again.
  - When the control plane cannot read all of `routing_rules`, `og`, `utm`, or `tags` of a short link or of a campaign, this
    member is in the archive as it is stored, for example with an unknown action. An answer leaves such a value out. A member
    of a campaign that only a later release knows is not in the archive.
  - The archive has the short links and the API keys that a list has without a parameter: no quarantined short link, and no
    revoked key. It has the removed webhooks too, with `is_active` set to `false`.
  - `omissions` in `manifest.json` says what the archive leaves out, and the reason or the route that has it. Each text
    starts with the name of the table or the column.
  - The archive has stored values that no answer of the management API has: `settings` of the tenant, `branding` and
    `verification_log` of a domain, and the files with the installations, the attributions, and the audit log.
  - `install_row_id` in `attributions.ndjson` is the `id` of a line in `installs.ndjson`. In the API, `install_id` is the
    identifier that the SDK made, and `installs.ndjson` has it with this name.
  - In `audit_log.ndjson`, `actor_id` is `null` for `link.quarantined`, `link.released`, and `abuse_report.decided`. The
    instance operator makes these decisions, and the identifier of its key or its person is not data of the tenant.
- No setting changes the limits of a list or of a report, because each client must know them.
- The edge node reads `KYBERWARE_EDGE_SECRET` from the key `Kyberware:Crypto:MasterSecret`. Docker Compose and Helm set
  this key.
