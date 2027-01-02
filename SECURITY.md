# Security Policy

**Audience:** developers, operators, and security reviewers.
Keep this file in sync with `docs/arch.md`.

## 1. Supported versions & reporting a vulnerability

Kyberware is in its pre-release phase (`1.0.0-a3`). Security fixes go into the newest release: the latest alpha, beta or RC until `1.0.0` ships, and the latest `1.x` after that. Older pre-releases are not patched; upgrade instead.

**Do not open a public issue, pull request or discussion for a security problem.**

Report it privately using either channel:

- Email: `security@kyberware.net`
- GitHub private vulnerability reporting (public repository):
  <https://github.com/MAGORS-organisation/Kyberware.NET/security/advisories/new>

Please include:

- the affected component (`kyberware-edge`, `kyberware-control`, `kyberware` CLI, Helm chart or Compose file, or one of the SDKs) and the version or commit;
- the configuration needed to reproduce it, if it differs from the shipped defaults;
- steps to reproduce, or a proof of concept, and the impact you expect;
- whether you want to be credited, and under which name.

We confirm receipt, keep you informed while we investigate, and agree a disclosure date with you before anything is published. Fixes are released as a new version and described in a GitHub security advisory and in [CHANGELOG.md](CHANGELOG.md).

### Scope

In scope: the code in this repository, the container images and the Helm chart built from it, the CLI programs attached to each release, and the SDKs in `sdk/`.

Out of scope:

- findings that require a deployment to ignore the documented setup, for example running with `KYBERWARE_TLS=internal` on the internet, or publishing PostgreSQL, Valkey or `/metrics` without authentication;
- denial of service by volume alone;
- vulnerabilities in third-party dependencies that do not affect Kyberware's use of them (report those upstream);
- the warnings macOS and Windows show for the unsigned CLI programs (see [docs/cli.md](docs/cli.md#if-your-system-blocks-the-program)).

### Verifying releases

The release workflow signs the container images, the Helm chart and the attached files named below with Sigstore (keyless, through GitHub Actions). The attached files `kyberware-edge.txt` and `kyberware-control.txt` have no signature: they only name the digests of the signed images. Verify with `cosign` 3.1.6 or later (3.0 to 3.1.2, and version 2 up to 2.6.4, can accept a replaced file, GHSA-fx35-mq7g-6g98):

- **Container images and the Helm chart** in GHCR:
  `cosign verify ghcr.io/magors-organisation/kyberware-edge:<version>` or
  `cosign verify ghcr.io/magors-organisation/charts/kyberware:<version>`.
- **Files attached to a release** (CLI archives, checksum list, Web SDK, Android SDK, SBOMs, CBOM and chart):
  `cosign verify-blob --bundle <file>.sigstore.json <file>`.

Both require `--certificate-oidc-issuer https://token.actions.githubusercontent.com` and the release workflow identity:

- exact tag:
  `--certificate-identity https://github.com/MAGORS-organisation/Kyberware.NET/.github/workflows/release.yml@refs/tags/v<version>`
- any release:
  `--certificate-identity-regexp '^https://github\.com/MAGORS-organisation/Kyberware\.NET/\.github/workflows/release\.yml@refs/tags/v'`

### Good faith

We will not pursue anyone who acts in good faith under this policy: test only against your own installation, do not access, change or delete other people's data, and give us reasonable time to fix the problem before disclosing it.

## 2. Trust boundaries

Treat these inputs as untrusted:

- Every request to an edge node (`kyberware-edge`). Visitors are anonymous.
- Every request with an SDK key (`kybsdk_*`). Client apps contain the SDK key, so any person can extract it. The login key of `/v1/login-hints` and `/v1/resolve` is the only proof of an account on these routes. So only the server of the tenant can make it, as an HMAC with a secret key, and only the signed-in person gets it. The control plane cannot check this.
- Every value that a tenant controls: its display name, short link targets, custom domains, app metadata, webhook URLs, Open Graph metadata. This also applies when Kyberware shows the value to another party or gives it to an AI agent through a future MCP server.
- Every response from an external URL (webhook receivers, domain verification endpoints, the source of the GeoIP database and its redirects).

An API key (`kyberware_*`) gives access only to its own tenant and its own scopes.
The operator controls the hosts, the environment variables, `KYBERWARE_MASTER_SECRET`, `KYBERWARE_EDGE_SECRET`, and the OIDC/GeoIP/URLhaus endpoints.

## 3. Security invariants

A violation of an invariant is a vulnerability. *(Known current implementation gaps are documented transparently in `docs/arch.md` §3.)*

1. **Tenant isolation:** every control plane query filters by `tenant_id`, except the queries across tenants that `docs/arch.md` §4 names. The tenant comes from the verified API key or OIDC scope, never from a client value.
2. **SDK key scope:** an SDK key gives write access to the SDK ingestion routes (`/v1/resolve`, `/v1/resolve-link`, `/v1/events`, `/v1/login-hints`) only — never `/api/v1/*`.
3. **Consent mode:** `aggregate_only` and `off` block click-to-install matching. In `off`, a click event has no data about the visitor, and the control plane stores no data of the SDKs: no installation, no event, and no attribution. In `aggregate_only`, a click event has the hash of the IP address and general data, for example the browser and the country. In both modes, it never has the IP address or its network prefix. A domain can make the mode of its tenant stricter. The stricter mode then applies to the clicks on its links, to each new `link_open` event with a URL on this domain, and to each login hint, claim code, and match that names one of its links. `/v1/resolve` gives a match, also a stored one, only to a request with the attribution consent, and only when the mode of the tenant and of the domain of the link is `full`. `docs/arch.md` §3 lists the data of each consent mode.
4. **SSRF:** an HTTP client that fetches an external URL uses `PublicEndpointGuard` to block loopback, link-local (`169.254.0.0/16`), and private RFC 1918 / special IPv4 and IPv6 addresses on the resolved address of every request and redirect. The operator can switch this check off for webhooks and for the source of the GeoIP database (`docs/arch.md` §3).
5. **Outbox and audit log:** domain events and webhooks go into the outbox, and audit entries go into the audit log, in the same database transaction as the state change.
6. **ClickHouse:** ClickHouse is read-only. It never replaces a PostgreSQL write path.
7. **Edge availability:** an analytics write never blocks a redirect.
8. **Attribution integrity:** attribution refuses an install referrer with a changed click identifier, with a click of another tenant, or with a click that is older than `MaxReferrerAgeDays`. One click counts for one installation at most.
9. **Credentials:** the database stores API keys and SDK keys as Argon2id hashes only. It stores webhook secrets and the private halves of webhook signing keys only encrypted, with a key derived from `KYBERWARE_MASTER_SECRET`. The number of Argon2id calculations that callers without a valid key can start at the same time has a limit for each replica. A statistics stream and an export end when their credential is not valid anymore. The CLI client sends a stored credential only to the server of its profile. In single sign-on, it sends a token to a server only if the audience of the token is the address of this server, or if the user accepted the audience. A sign-in from the CLI client `1.0.0-a3` or older stays valid without this check until the next `kyberware login`.
10. **Database rights:** in an installation with [database roles](README.md#database-roles) of their own, the edge node and the control plane have only the rights that they need. When an edge node reads from a replica, this includes the role in the connection string of the replica. The edge node cannot read keys, installations, or click events. In the tables of Kyberware, it writes only click events and claim codes. The control plane cannot change the schema, and it cannot change or delete an entry of the audit log. The database migration does not run code of these two roles with its own rights. `docs/arch.md` §5 names the limits.
11. **Redirect targets:** the edge node redirects only to a URL that the tenant stored. Before the control plane stores a URL of a short link, or a new store URL of an application, it checks this URL. It refuses a URL without a public address, and a URL that a reputation source of the operator names as not safe. A worker checks the stored URLs again.
12. **Host of a domain:** with the default settings and more than one tenant, a new domain does not serve before a DNS TXT record proves its ownership. A tenant whose record proves a host gets this host from a domain that nobody verified. `docs/arch.md` §3 names the exceptions. An operator who switches the proof off (`Kyberware:Control:RequireDomainOwnershipVerification=false`) trusts all tenants.
13. **Webhook signatures:** `v1` and `v2` prove for which webhook a delivery is. A signature for one webhook does not pass the check of another one.
14. **Names in the network of the operator:** an answer to a tenant does not say whether a host does not resolve or has only addresses that are not public. The time of the answer can differ.

## 4. Secrets

- Never put a real secret in the repository or its git history. `deploy/.env.example` contains placeholders only.
- Never put a real token in test fixtures, eval data, or prompt fixtures. Synthetic test-only fixtures live in `tests/` and must never resemble live credentials.
- Keep each real secret outside the repository folder. Any tool that reads the repository can also read a secret in it.

## 5. Continuous integration

This repository is **public**, where GitHub Free includes the following automated security gates:

- **CodeQL** (`.github/workflows/codeql.yml`), **Trivy** filesystem & container image scans with SARIF upload (`.github/workflows/security.yml`), and **OWASP ZAP** baseline scan (`.github/workflows/release.yml`, `security.yml`).
- **Dependency and licence checks:** Dependabot alerts & PR updates (`.github/dependabot.yml`), `.github/scripts/nuget-vulnerabilities.py` (hard gate), `npm audit` (`sdk/web`), `nuget-license`, CycloneDX SBOMs & CBOM (`.github/workflows/sbom.yml`).
- **Packages of the SDKs:** `.github/workflows/publish-sdks.yml` gives npm only a Web SDK that the release workflow signed for the same tag, and only after a maintainer approves it. npm accepts a short-lived identity of this workflow, so there is no npm token. Until npm is set up, the workflow publishes nothing. The Android SDK is a signed file of the release.
- **Build of the SDKs:** the release workflow signs only the two packages that passed the check of their content. The npm packages that build the Web SDK have a checksum in `sdk/web/package-lock.json`. The Gradle plugins and libraries that build the Android SDK do not have one yet, so this build trusts the Maven repositories that deliver them.
- **Secrets:** GitHub secret scanning + push protection, plus local `gitleaks` checks (`gitleaks git .` before a push).
- **Branch protection and CLA:** rulesets enforcing required CI checks and the fork-safe `CLA` check (`.github/workflows/cla.yml`).

*Note:* If this repository is ever made private on GitHub Free, code scanning (SARIF/CodeQL), secret scanning, push protection, and rulesets become unavailable; keep deterministic local checks (`dotnet list package --vulnerable`, `npm audit`, `gitleaks`, Semgrep) active.
