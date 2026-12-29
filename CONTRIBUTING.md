# Contributing to Kyberware

Thank you for helping. This page says how changes reach the project and what they must pass.

## Before you start

- **Bugs and features:** open an issue first for anything larger than a small fix, so that the
  approach can be agreed before you spend time on it.
- **Security problems:** report them privately as [SECURITY.md](SECURITY.md) describes, never in an
  issue or pull request.

## Branches and pull requests

The project uses git-flow:

- `develop` is the default branch, and every change reaches it.
- `master` holds released code only; every commit on it is a tagged release (`v1.0.0-a1`, `v1.0.0`).
- Work happens on a `feature/<topic>` branch made from `develop`. Use this prefix for every change,
  fixes included.
- A pull request targets `develop` and is squash-merged once its required checks pass.
- `release/<version>` and `hotfix/<version>` branches are created and finished by the maintainers.

Write the pull request title as the commit message you want on `develop`, in the conventional style
the history uses: `fix: …`, `feat: …`, `refactor: …`, `docs: …`, `chore: …`.

## What a change must pass

CI runs the same checks on every pull request; the workflows in [.github/workflows](.github/workflows)
are the reference. Run the relevant ones locally before you push:

```sh
dotnet build Kyberware.sln -c Release
dotnet format Kyberware.sln --verify-no-changes
dotnet run --project tests/Kyberware.UnitTests -c Release
dotnet run --project tests/Kyberware.ContractTests -c Release
dotnet run --project tests/Kyberware.SecurityTests -c Release
dotnet run --project tests/Kyberware.Cli.Tests -c Release
dotnet run --project tests/Kyberware.IntegrationTests -c Release
```

The build treats warnings as errors, and the integration tests need Docker.

- **NuGet lock files:** every .NET project has a `packages.lock.json`, and CI restores with
  `--locked-mode`. A change to `Directory.Packages.props`, to a `PackageReference` or to a
  `ProjectReference` commits the lock files that change with it: a plain
  `dotnet restore Kyberware.sln` rewrites the ones that no longer match (run it with `CI`,
  `GITHUB_ACTIONS` and `TF_BUILD` unset, because those turn locked mode on). Check them the way CI
  does with `dotnet restore Kyberware.sln --locked-mode`.
- **Database rights:** the edge node and the control plane sign in to PostgreSQL with roles of their own.
  A new table, or a statement that needs a new right, needs an entry in the list of
  `src/Kyberware.Persistence/Sql/KyberwareRoleScripts.cs`. The integration tests run with these roles, so
  they fail without the entry, and the message names the table or the statement. The rules are in
  [docs/arch.md](docs/arch.md#5-deployment), "Database roles".
- **CLI** (`src/Kyberware.Cli`): part of `Kyberware.sln`, built with the commands above and tested by
  `tests/Kyberware.Cli.Tests`.
  - A test parses every `kyberware` command written in `docs/cli.md`, the README and the SDK guides,
    so a changed option shows up as a failing test until the docs follow.
  - Pull requests also build the release archives on the same hosts as a release, and start them where
    a runner can: `CLI package (windows)`, `CLI package (linux)` and `CLI package (macos)`. Locally:
    `python .github/scripts/cli-package.py package --rid <your rid> --smoke always`, for example with
    `win-x64`, `linux-x64` or `osx-arm64` (Python 3.12 and the .NET SDK 11).
  - The two macOS checks, `CLI tests (macos-latest)` and `CLI package (macos)`, run only when the pull
    request can affect the CLI. If it cannot, GitHub shows them as skipped, and they count as passed.
    `.github/scripts/cli-affected.py` decides this.
    GitHub cancels a check that finds no free Mac within 15 minutes, and
    `.github/workflows/rerun-unassigned.yml` then restarts it, for up to six hours. It does the same for
    the macOS jobs of a release and for the iOS SDK check.
  - The release build restores against a lock file derived from `src/Kyberware.Cli/packages.lock.json`
    at build time, so a package update needs no second lock file.
  - Two builds give byte-identical archives with the same .NET SDK, the same runtime pack and the same
    `SOURCE_DATE_EPOCH` (by default the time of the last commit).
- **Web SDK** (`sdk/web`): `npm ci`, `npm run lint`, `npm run typecheck`, `npm test`, `npm run build`,
  `npm run size`, and `npm pack` with `npm run consumer -- <package.tgz>`.
- **Android and iOS SDKs:** see their READMEs. Their workflows build and test them on GitHub's
  runners.
- **Public API of the SDKs:** `sdk/web/consumer`, `sdk/android/consumer` and `sdk/ios/Consumer` use each
  public name, and also the shortest form of each call. The workflows compile them against the finished
  package. If you add a public name, add it there too. If a public name must change, keep the old one as
  deprecated, and name the change in `CHANGELOG.md`.
- **Consent rules of the SDKs:** `docs/sdk-consent.md` numbers them. Each SDK tests each number in
  `consent-rules.test.ts`, `ConsentRulesTest.kt` or `ConsentRulesTests.swift`. Change a rule in all three.

Two thresholds apply to coverage:
- `Kyberware.Domain` and `Kyberware.Crypto` keep at least 90 % line coverage.
- The product as a whole keeps at least 70 %, measured over all five test suites.

A change in behavior comes with a test that fails without it.

A redirect must not become slower. When your pull request changes what a visit of a short link goes
through, the workflow `Load test` compares it with the previous release (`tests/load/compare.sh`): it
starts both versions on one machine and visits them in turn. It reports a regression when a visit

- sends more commands to Valkey, or scans more tables in PostgreSQL;
- allocates more than 10 % more memory;
- takes clearly more time. The time is not exact, because other work on the machine disturbs it. The
  workflow finds a median that is 20 % slower, and a p95 (the slow visits) that is 30 % slower. A smaller
  difference can pass, and the workflow does not report one below 10 %.

This check is not a required one, because it runs only for these changes. But the release workflow makes
the same comparison, and a regression stops the release. If a visit costs more for a good reason, write
the change and the reason to `tests/load/accepted.json`, with the version of the previous release in
`base`. If the file has an entry for this version already, add to its numbers and to its reason. When the
median becomes more than about 5 % slower, write `time` too. Without it, your change uses most of the 10 %,
and the comparison then fails at random, for your change and for later ones. The header of
`tests/load/compare.mjs` has an example.

The previous release is the newest version in `CHANGELOG.md` that has a release page on GitHub. To make the
comparison on your computer, you need Linux (WSL 2 is enough) with Docker Engine, Node 22, git with the tags
of the releases, curl, jq and openssl. It takes about five minutes:

```sh
docker build -f deploy/docker/Dockerfile.edge -t kyberware-edge:dev .
docker build -f deploy/docker/Dockerfile.control -t kyberware-control:dev .
KYBERWARE_EDGE_IMAGE=kyberware-edge:dev KYBERWARE_CONTROL_IMAGE=kyberware-control:dev \
  bash tests/load/compare.sh
```

To compare with a different release, set `KYBERWARE_COMPARE_BASE` to its version, for example to `1.0.0-a2`.

## Versions

A release branch bumps every version file to the same version at once, and the check
`Version files agree` (`.github/scripts/version-files.sh`) compares them on every pull request; the
release workflow runs it again on the tag:

- `Directory.Build.props` (`VersionPrefix`, `VersionSuffix`);
- `deploy/docker-compose.yml` (the image tag defaults, the release in its header), and
  `KYBERWARE_VERSION` in `deploy/.env.example`;
- `ARG VERSION` in `deploy/docker/Dockerfile.edge` and `deploy/docker/Dockerfile.control`;
- `deploy/helm/kyberware/Chart.yaml` (`version`, `appVersion`) and the image tags of
  `deploy/helm/kyberware/values-production.yaml`;
- the web SDK: `package.json`, the root version in `package-lock.json`, `src/index.ts` and its README;
- the Android SDK: `gradle.properties` and its README; the iOS SDK: `Kyberware.swift` and its README;
- the README: the notice at its top, the chart version, and the sentence in "Go Back to the Previous Release"
  that says whether the release before works with the database of this one;
- `SECURITY.md` (the current pre-release), `docs/clickhouse-sync.md` (the prerequisites) and the
  install snippets of `docs/cli.md`;
- `tests/Kyberware.ContractTests/Contracts/released/`: change the version, and then run the command of the
  section [Contracts](#contracts). It compares the source tree with the release before. If it finds a break,
  or a change that `CHANGELOG.md` does not name, it does not write the folder;
- `CHANGELOG.md`: a dated section with its link, and the `[Unreleased]` link, which starts from the
  release.

After a release, `develop` moves to the next pre-release plus `-dev`, for example `1.0.0-a2-dev`. Change
only the files that say what the source tree builds: `Directory.Build.props`, `ARG VERSION` in the two
Dockerfiles, and the sources of the three SDKs, but not their READMEs. The other files keep the last
release, because a user can download only a release. The check compares both groups. It refuses a `-dev`
tag, and a version that does not follow the scheme below. It also compares the stage that the READMEs of
the SDKs and the notice of the README write next to the version, for example `an alpha`.

The check does not read other sentences. When the stage changes, also correct these texts:

- the section Known Limitations of the README, which begins with the stage;
- for `1.0.0-RC1`, the sentences there and in the notice of the README that say what can change before `1.0.0-RC1`.

A release has the packages of the SDKs:

- The release workflow attaches the Web SDK and the Android SDK to the GitHub release. For the iOS SDK,
  the tag is the release.
- `.github/workflows/publish-sdks.yml` gives the same file of the Web SDK to npm, after a maintainer
  approves it. Its header has the set-up of npm. Until then, it publishes nothing.
- npm gets the dist-tag of the stage: `alpha`, `beta`, `next` for an RC, and `latest` for a stable version.
- `.github/scripts/sdk-package.py` has the list of the files in each package. If a package gets a new file
  on purpose, add it there.

When the release workflow stops a version because of an error in the code, this version is not a release.
Nobody can delete or move its tag, so correct the error and release the next version, for example
`1.0.0-b2` after `1.0.0-b1`. Only a release has a section in `CHANGELOG.md`, so the section of the stopped
version gets the number and the date of the next one.

Versions follow the phpBB-style scheme defined in [CHANGELOG.md](CHANGELOG.md#versioning):
`X.Y.Z-aN` → `X.Y.Z-bN` → `X.Y.Z-RCN` → `X.Y.Z`, with `N` from `1` to `9` per stage (`a` and `b`
lowercase, `RC` in capitals without a dot; in-progress builds use `-dev` and are never released).
For an SDK, always name the exact version and never a range, because npm and Swift Package Manager sort
`1.0.0-RC1` before `1.0.0-a1` in ASCII order.

## Database migrations and upgrades

An operator upgrades a running installation, and can go back. Thus each migration must obey these rules:

- **The release before works with the new database.** In Kubernetes, its pods still serve while the migration
  runs, and `helm rollback` runs no migration. Do not remove, rename or narrow a table or a column that the
  release before reads or writes. Remove it one release later. A new column permits `NULL` or has a default in
  the database, because the release before does not write it.
- **A migration changes the schema, not the rows.** Do not write a table again, and do not fill a new column
  of `links`, `link_versions`, `click_events` or `sdk_events`: with 1 million short links this takes 20 to 90
  seconds. Let a worker fill it in small steps, or give an old row its value when it is read.
- **A visitor does not wait.** If the migration changes `links`, `domains`, `tenants`, `apps` or `app_domains`,
  start it with `SET LOCAL lock_timeout = '4s'`: the edge nodes end a lookup after 5 seconds. While PostgreSQL
  makes an index on `click_events` or `sdk_events`, no service can store a click event or an SDK event. When
  you change the service `postgres` or `valkey` in `deploy/docker-compose.yml`, for example its health check,
  the upgrade makes the container again. The short links then do not answer for some seconds more.
- **Each service can have a database role of its own.** A new table, or a statement that needs a new right,
  needs an entry in the list of the rights ("Database roles" in [docs/arch.md](docs/arch.md#5-deployment)).
  Take a right away one release later than the last statement that needs it.
- **An upgraded installation does not get your changes of `deploy/Caddyfile` and `deploy/postgres`.** The
  procedure in `README.md` replaces only `deploy/docker-compose.yml`. PostgreSQL runs the files in
  `deploy/postgres/init` only once, for a new database.

`tests/upgrade/upgrade.py` checks this on an installation of a published release that has test data. It plays
the procedures of `README.md` for the installation, the backup, the upgrade, the way back, the database roles,
and the restore, and takes the commands from that file. If you change one of these procedures,
`python3 tests/upgrade/test_upgrade.py` fails until the test plays the new one.
[tests/upgrade/README.md](tests/upgrade/README.md) says what the tests need when you change a procedure, a
setting, a route, the CLI client, or the database, and what to do when a run fails.

The workflow `Upgrade` runs on pull requests that change `src/`, `deploy/` or `README.md`, every night on
`develop`, and before a release is published. To run the tests on your computer, you need Linux (WSL 2 is
enough) with Docker Engine, Python 3.12, bash, git with the tags of the releases, and openssl:

| Command | What it tests |
| :--- | :--- |
| `python3 tests/upgrade/upgrade.py compose --build --restore` | The last release with Docker Compose, and the restore of its backup. It takes about 9 minutes. |
| `python3 tests/upgrade/upgrade.py helm --build` | The last release with Helm. It takes about 12 minutes, and you also need kind, kubectl and helm. |
| `python3 tests/upgrade/upgrade.py size --build` | Each migration on 1 million short links. It takes about 10 minutes and 12 GB of disk. |

`--build` makes the images of your source. `--from` selects a different release. `--cli <folder>` also compares the
CLI clients of both versions. The tests use the ports `18088` and `18443` of `127.0.0.1`. At the end, they remove
the installation and its data, but not the images. `--keep` leaves the installation running.

## Contracts

The interfaces in [docs/api-stability.md](docs/api-stability.md) are stable. `tests/Kyberware.ContractTests`
compares the source tree with two things:
- `src/Kyberware.Control/openapi/kyberware-control.json` must be the document that the control plane serves.
- `tests/Kyberware.ContractTests/Contracts/released/` has the interfaces of the last release: the API, the
  edge node, the webhooks, the routing rules and the settings. `version.txt` names the release. A change must
  not break them.

If you change an interface:
1. Run the command below. The run that writes the files fails on purpose. Run the tests again without the
   variable, and read the difference.

   ```sh
   KYBERWARE_UPDATE_CONTRACT_BASELINE=1 dotnet run --project tests/Kyberware.ContractTests -c Release
   ```

2. Name each new or changed part in backticks in `CHANGELOG.md`. The test lists the names that are missing.

If a change breaks the contract, the test fails and names the break:
- Keep the old interface and mark it as deprecated. For a route, use `.Deprecated(…)`. For a setting, add the
  old name to `RenamedControlSettings` or `RenamedEdgeSettings` with `StillWorks: true`. Name the interface in
  section 4 of `docs/api-stability.md`.
  - A variable of `deploy/.env.example` also keeps its line there, as a comment, and `docker-compose.yml`
    continues to give its value to the old key. Then the test takes the variable for deprecated.
  - A value of the chart stays in `values.schema.json` with `"deprecated": true`, and the template continues to
    use it.
- Only the correction of a vulnerability can break the contract. Add the break to
  `tests/Kyberware.ContractTests/Contracts/accepted-breaks.json`, and remove it again after the next release.
  `change` is the line of the test:

  ```json
  [
    {
      "change": "GET /api/v1/links ?tag: the parameter is removed, or it has a new name.",
      "advisory": "GHSA-xxxx-xxxx-xxxx",
      "reason": "Each value of the parameter exposed links of other tenants."
    }
  ]
  ```

More rules:
- Between two releases, nobody changes `Contracts/released/`. CI compares the source tree with the tag of the
  last release, and not with this folder.
- After a merge conflict in a file that the command writes, take one side and run the command again.
- Declare only the answers of your handler with `.ProducesProblem()`, for example `404`. The document takes
  the others, for example `401` and `429`, from the pipeline.
- Write the texts of a route with `.WithSummary()` and `.WithDescription()`. The document takes only the `<param>`
  texts from the XML comment of a handler: they describe the parameters for a client developer. The rest of the
  comment is for the developers of Kyberware.
- If a member has a fixed list of values, add it to `KnownValues`. If a request has a limit, for example the longest
  text, add it to `KnownLimits`. Use one list or one constant for the check and for the document. When an answer has the
  same schema, for example `og`, the limit is only in the description. The test does not find a stricter one there.
- If a setting has a range, give its property the attribute `[Range]`. If it has a list of values, add the list to
  `SettingsInterface`. A test starts each service with each limit and each value.
- A new parameter, member, list or problem type must follow the conventions in section 3 of
  `docs/api-stability.md`. If it does not, `ApiConventionTests` fails, and its message says what to do.
- Problem `type` identifiers (`src/Kyberware.Domain/Contracts/ProblemCodes.cs`) may be added, never changed
  or removed.

For a route of the management API (`/api/v1/*`):
- **Query parameter:** give it `[FromQuery(Name = "…")]`. Without this attribute, the control plane refuses
  the parameter. A range comes from `[Range]`.
- **List:** take `PageQuery`, and add `WithPaging` with the `PageOrder` of the list to the route. The last key
  of the order must be unique. If you change the order, also change the name of the list in it.
- **CLI client:** `Kyberware.Cli.Tests` compares each request of a command with the OpenAPI document. If a test
  says that the document has no such request, change the command, or run the command above. A command that
  sends a request with a new meaning must read something first: only then does it notice an older server
  before it changes something.

## Contributor License Agreement (CLA)

Every external contributor must sign the [Kyberware Contributor License Agreement](CLA.md) before a
pull request can be merged. The `CLA` status check is required on `develop` and `master`:

- Outbound open-source licensing stays unchanged: the GNU AGPL v3.0 only (`AGPL-3.0-only`) for the
  engine, and the MIT license (`MIT`) for the SDKs in `sdk/` and the root `Package.swift`.
- You keep ownership of your copyright while granting **MAGØRS, organisation.** a license to
  distribute your contribution under both those open-source licenses and commercial or open-core
  terms (see [CLA.md](CLA.md) for the full text).
- To sign on your first pull request, read [CLA.md](CLA.md) and post a comment on the pull request
  with the exact line:

  ```text
  I have read the CLA Document and I hereby sign the CLA
  ```

- Every commit in the pull request (including `Co-authored-by:` trailers) must come from a GitHub
  account that has signed the CLA, with the commit email linked to that GitHub account.
- Automation bots in the `exempt_bots` list of `.github/cla-signers.json` (for example Dependabot)
  do not sign the CLA. This rule also applies to `Co-authored-by:` trailers.
