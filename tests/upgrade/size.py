"""How long each migration takes on a database of production size, and how long it holds the visitors back.

The database has the schema of 1.0.0-a1, 1 million short links, 5 million clicks, and the limits of deploy/docker-compose.yml
(1 CPU, 1.5 GB). While a migration runs, two sessions do what the edge nodes of the release before do: one reads short links,
the other one stores clicks. In Kubernetes these edge nodes still serve at this time.
"""

from __future__ import annotations

import re
import subprocess
import time
from pathlib import Path

from data import Checks
from installation import ROOT, CommandFailed, Compose, cpus, errors_in, git_show, wait_for

# The oldest release that this version can be installed over, and its last migration. Its control plane made the tables of the
# statistics with the statements in this folder.
OLDEST_RELEASE = "1.0.0-a1"
OLDEST = "20261115134631_AddDomainOwnershipAndLoginHints"
ROLLUPS = "src/Kyberware.Analytics.Postgres/Sql"
MIGRATIONS = ROOT / "src/Kyberware.Persistence/Migrations"

# In seconds. An edge node ends a lookup after 5 s (Kyberware:Persistence:Fast:CommandTimeoutSeconds), and the visitor gets a 503.
# It gives a batch of clicks up after 30 s (WriteCommandTimeoutSeconds). The migration job of the chart ends after 900 s.
LONGEST_LOOKUP, LONGEST_CLICK, LONGEST_MIGRATION, LONGEST_PASS = 2.0, 10.0, 120.0, 60.0

# A migration that writes a whole table again on purpose, and why nobody waits for it.
REWRITES: dict[str, str] = {}

LOOKUP = """
SELECT l.id, l.routing_rules, d.consent_mode_override, a.store_url FROM links l JOIN domains d ON d.id = l.domain_id JOIN tenants t ON t.id = l.tenant_id
  LEFT JOIN LATERAL (SELECT apps.store_url FROM apps JOIN app_domains ad ON ad.app_id = apps.id WHERE ad.domain_id = l.domain_id LIMIT 1) a ON true
 WHERE d.host = 'go2.example.test' AND l.slug = 'k0000001' AND d.is_active AND t.status = 'active'"""
CLICK = """
INSERT INTO click_events (occurred_at, tenant_id, link_id, click_id, decision, consent_mode)
VALUES (now(), '00000000-0000-0000-0000-000000000000', 0, 'size-observer', 'not_found', 'off')
RETURNING 1"""


class Observer:
    """One session that repeats a statement ten times in a second. psql writes the time of each one that has a result."""

    def __init__(self, database: Compose, container: str, name: str, statement: str) -> None:
        self._database, self._name = database, f"observer-{name}"
        session = ["-e", f"PGAPPNAME={self._name}", container, "psql", "-U", "kyberware", "-d", "kyberware", "-qAt"]
        self._process = subprocess.Popen(
            ["docker", "exec", "-i", *session],
            stdin=subprocess.PIPE,
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
        )
        self._process.stdin.write(f"\\timing on\n{statement.strip()} \\watch i=0.1 c=3000\n")
        self._process.stdin.flush()

    def stop(self) -> tuple[float, str]:
        """The longest time of one statement in seconds, and the first error: psql stops there."""
        self._process.terminate()
        output = self._process.communicate(timeout=30)[0]
        # The signal ends only the client of Docker. psql in the container would go on during the next migration.
        self._database.sql(
            f"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE application_name = '{self._name}'"
        )
        times = [float(value) for value in re.findall(r"^Time: ([0-9.]+) ms", output, re.M)]
        errors = [line for line in output.splitlines() if re.match(r"(ERROR|FATAL|psql: error|server closed)\b", line)]
        if len(times) < 3 and not errors:
            raise CommandFailed(f"the observer did not run: {output[-600:]!r}")
        return max(times, default=0.0) / 1000, errors[0] if errors else ""


def files_of_tables(database: Compose) -> dict[str, str]:
    """The file of each table. A new file means that PostgreSQL wrote the table again."""
    lines = database.sql(
        "SELECT relname, relfilenode FROM pg_class WHERE relkind = 'r' AND relnamespace = 'public'::regnamespace"
    ).splitlines()
    return dict(line.split("|") for line in lines)


def measure(database: Compose, checks: Checks, links: int, clicks: int) -> list[str]:
    """Fills the database, applies each later migration, and starts the control plane. Returns the lines of the report."""
    names = sorted(path.stem for path in MIGRATIONS.glob("2*_*.cs") if not path.name.endswith(".Designer.cs"))
    later = names[names.index(OLDEST) + 1 :]
    report = ["| Migration | Time | Longest lookup | Longest click |", "| :--- | ---: | ---: | ---: |"]

    database.command("docker compose up -d --wait postgres")
    database.command(f"docker compose run --rm migrate {OLDEST}")
    container = database.command("docker compose ps -q postgres").strip()
    database.command(f"docker update --cpus {cpus()} --memory 4g --memory-swap 4g {container}")
    started = time.monotonic()
    fill = (
        "docker compose exec -T postgres psql -U kyberware -d kyberware -q -v ON_ERROR_STOP=1 "
        f"-v links={links} -v clicks={clicks} -v days=30 -f -"
    )
    database.command(fill, stdin=(Path(__file__).parent / "size.sql").read_text(encoding="utf-8"), timeout=3600)
    database.command(fill, stdin=_rollups(), timeout=3600)
    print(
        f"   filled in {time.monotonic() - started:.0f} s: {database.sql('SELECT pg_size_pretty(pg_database_size(current_database()))')}",
        flush=True,
    )
    database.command(f"docker update --cpus 1 --memory 1536m --memory-swap 3g {container}")
    database.command("docker compose restart postgres && docker compose up -d --wait postgres")

    started = time.monotonic()
    database.command(
        "docker compose exec -T postgres pg_dump -U kyberware -Fc kyberware > kyberware.dump", timeout=1800
    )
    print(
        f"   pg_dump: {time.monotonic() - started:.0f} s, {(database.deploy / 'kyberware.dump').stat().st_size / 2**20:.0f} MB",
        flush=True,
    )

    for name in later:
        before = files_of_tables(database)
        observers = [Observer(database, container, *what) for what in (("lookup", LOOKUP), ("click", CLICK))]
        time.sleep(2)
        started = time.monotonic()
        database.command(f"docker compose run --rm migrate {name} --verbose", timeout=1200)
        took = time.monotonic() - started
        (lookup, no_lookup), (click, no_click) = (observer.stop() for observer in observers)
        rewritten = sorted(
            table for table, file in files_of_tables(database).items() if before.get(table, file) != file
        )
        report.append(f"| `{name}` | {took:.1f} s | {lookup:.2f} s | {click:.2f} s |")
        checks(took < LONGEST_MIGRATION, f"{name} ends in time", f"{took:.0f} s")
        checks(
            lookup < LONGEST_LOOKUP and not no_lookup,
            f"{name} does not hold a short link back",
            no_lookup or f"{lookup:.1f} s",
        )
        checks(
            click < LONGEST_CLICK and not no_click,
            f"{name} does not hold the clicks back",
            no_click or f"{click:.1f} s",
        )
        checks(not rewritten or name in REWRITES, f"{name} writes no table again", ", ".join(rewritten))

    # The control plane has work after the first start of a new release, for example the marks of the domains.
    database.command("docker compose up -d --wait valkey kyberware-control")
    for worker in ("rollup", "retention"):
        wanted = re.compile(rf"kyberware\.worker\.{worker} completed a pass in ([0-9.]+) s")
        log = wait_for(
            lambda: database.command("docker compose logs --no-color --no-log-prefix kyberware-control"),
            lambda text: wanted.search(text),
            300,
            f"the worker {worker} did not end",
        )
        took = float(wanted.search(log)[1])
        report.append(f"| First pass of the worker `{worker}` | {took:.1f} s | | |")
        checks(took < LONGEST_PASS, f"the first pass of the worker {worker} ends in time", f"{took:.0f} s")
    errors = errors_in(log)
    checks(not errors, "the control plane reports no error", errors[:3])
    return report


def _rollups() -> str:
    """The rollups that the workers of the oldest release made, with its own statements. A later release that changes them must
    find the tables as they were."""
    values = {
        "@from": "(date_trunc('day', now(), 'UTC') - interval '29 days')",
        "@to": "(date_trunc('hour', now(), 'UTC') - interval '1 hour')",
        "@now": "now()",
    }
    script = [git_show(OLDEST_RELEASE, f"{ROLLUPS}/001_analytics_rollups.sql"), "SET work_mem = '256MB';"]
    for name in (
        "002_refresh_click_rollup_hourly",
        "004_refresh_install_rollup_hourly",
        "003_refresh_click_rollup_daily",
        "005_refresh_install_rollup_daily",
        "006_refresh_attribution_quality_daily",
    ):
        if "daily" in name:
            values["@to"] = "date_trunc('day', now(), 'UTC')"
        script.append(
            re.sub(
                r"@(from|to|now)\b", lambda found: values[found[0]], git_show(OLDEST_RELEASE, f"{ROLLUPS}/{name}.sql")
            )
        )
    states = ", ".join(
        f"('{state}', {values['@from']}, date_trunc('{part}', now(), 'UTC'){lag}, now())"
        for state, part, lag in (
            ("click_rollup_hourly", "hour", " - interval '1 hour'"),
            ("install_rollup_hourly", "hour", " - interval '1 hour'"),
            ("click_rollup_daily", "day", ""),
            ("install_rollup_daily", "day", ""),
            ("attribution_quality_daily", "day", ""),
        )
    )
    script.append(
        f"INSERT INTO analytics_rollup_state (name, covered_from, covered_through, updated_at) VALUES {states};\nVACUUM ANALYZE;"
    )
    return "\n".join(script)
