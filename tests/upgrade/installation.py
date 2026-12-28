"""The two ways to run Kyberware that README.md describes, with the steps of an operator: Docker Compose and Helm."""

from __future__ import annotations

import http.client
import json
import os
import re
import secrets
import shutil
import ssl
import string
import subprocess
import tarfile
import time
from collections.abc import Callable
from dataclasses import dataclass, field
from io import BytesIO
from pathlib import Path

from readme import Readme, Step, play

ROOT = Path(__file__).resolve().parents[2]
OWNER = "magors-organisation"
BROWSER = (
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) " "Chrome/143.0.0.0 Safari/537.36"
)

# What the operator of this test has changed: the variables that README.md calls "your own additions". Each one is
# there for a check, and a lost one fails the check that needs it.
OWN_SETTINGS = {
    "control": {
        # Without it, the retention worker deletes the partitions that are older than 30 days.
        "Kyberware__Privacy__Retention__RawDays": "365",
        "Kyberware__Telemetry__ExposePrometheusMetrics": "true",
        # The receiver of the webhooks is this process. A delivery that it does not accept yet is tried again every 15 seconds,
        # for eight minutes: longer than a move takes on a busy computer.
        "Kyberware__Webhooks__AllowPrivateDestinations": "true",
        "Kyberware__Webhooks__MaxAttempts": "32",
        "Kyberware__Webhooks__MaxDelaySeconds": "15",
        # The workers do not wait, and one pass counts the clicks of all months.
        "Kyberware__Workers__StartupJitterSeconds": "0",
        "Kyberware__Workers__Rollup__IntervalMinutes": "1",
        "Kyberware__Workers__KeyRotation__IntervalMinutes": "1",
        "Kyberware__Analytics__RollupMaxWindowHours": "8760",
        # All requests come from one address, and the tenant is new.
        "Kyberware__RateLimits__NewTenantLinkCreatePerMinute": "600",
        "Kyberware__RateLimits__LinkCreatePerMinute": "600",
        "Kyberware__RateLimits__ReadPerMinute": "6000",
        "Kyberware__RateLimits__WritePerMinute": "6000",
        "Kyberware__Abuse__ReportsPerHourPerIp": "100",
    },
    "edge": {
        # The visitor of this test opens a short link ten times in a second, and some short links of the data answer 404.
        "Kyberware__RateLimits__Edge__Resolve__PermitsPerWindow": "60000",
        "Kyberware__RateLimits__Edge__NotFound__TokensPerPeriod": "10000",
        "Kyberware__RateLimits__Edge__NotFound__Burst": "10000",
    },
}


# A setting of `deploy/docker-compose.yml` that a release does not take from its variable of `deploy/.env` anymore, on purpose:
# "<setting> <variable>", and where the changelog says what the operator must do.
REMOVED_VARIABLES: dict[str, str] = {}

# The settings with a new name whose old name does not work anymore: the old variable of `deploy/.env`, the old value of the chart,
# a value that would lose its effect, and the new name that the refusal must have. With the default value, an operator has to do
# nothing: the .env of each old release has the old variable, and each run shows it.
OLD_NAMES = [
    (
        "KYBERWARE_ALLOW_TENANT_SELF_SERVICE",
        "control.config.allowTenantSelfService",
        "true",
        ("KYBERWARE_SINGLE_TENANT", "control.config.singleTenant"),
    ),
]

# As the superuser of the server. One line for each row, with | between the values.
PSQL = ("psql", "-d", "kyberware", "-v", "ON_ERROR_STOP=1", "-qAtF", "|", "-f", "-", "-U")

# The services of these releases use the database role that owns the tables, also when the configuration of the operator
# names a role for each service.
ONE_ROLE = ("1.0.0-a1", "1.0.0-a2", "1.0.0-a3")
# The section of README.md for the releases after them.
ROLES_WITH_COMPOSE = ("Database Roles", "Docker Compose with the PostgreSQL of the Compose file")
ROLES_ON_AN_EXTERNAL_SERVER = ("Database Roles", "External PostgreSQL server (Docker Compose or Helm)")


class CommandFailed(Exception):
    pass


def run(
    command: list[str] | str,
    *,
    cwd: Path | None = None,
    env: dict[str, str] | None = None,
    stdin: str | None = None,
    timeout: float = 600,
    check: bool = True,
) -> str:
    """Runs a program, or a command line of README.md with bash, and returns its output."""
    arguments = ["bash", "-o", "pipefail", "-c", command] if isinstance(command, str) else command
    shown = (command if isinstance(command, str) else " ".join(command[:6])).splitlines()[0]
    try:
        result = subprocess.run(
            arguments,
            cwd=cwd,
            env={**os.environ, **(env or {})},
            input=stdin,
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            timeout=timeout,
        )
    except subprocess.TimeoutExpired as error:
        said = ((error.stdout or b"") + (error.stderr or b"")).decode("utf-8", "replace").strip()
        raise CommandFailed(f"`{shown}` did not end after {timeout:.0f} s\n{said[-3000:]}") from None
    if check and result.returncode != 0:
        raise CommandFailed(
            f"`{shown}` ended with exit code {result.returncode}\n{(result.stdout + result.stderr).strip()[-3000:]}"
        )
    return result.stdout


# In WSL, the files can belong to a different user.
GIT = ("git", "-c", f"safe.directory={ROOT}", "-C", str(ROOT))


def git_show(release: str, path: str) -> str:
    """A file of a published release, from its tag."""
    try:
        return run([*GIT, "show", f"v{release}:{path}"])
    except CommandFailed as error:
        raise CommandFailed(
            f"git cannot read {path} of the tag v{release} (`git fetch --tags` gets the tags): {error}"
        ) from None


def file_of(release: str, path: str) -> str:
    """A file of a release, from the working tree when this is its version."""
    return (ROOT / path).read_text(encoding="utf-8") if release == tree_version() else git_show(release, path)


def cpus() -> int:
    """The CPUs of a service: 4, or all when the computer has fewer. Docker refuses more than the computer has."""
    return min(4, os.cpu_count() or 1)


def tree_version() -> str:
    props = (ROOT / "Directory.Build.props").read_text(encoding="utf-8")
    prefix = re.search(r"<VersionPrefix>([^<]+)", props)[1]
    suffix = re.search(r"<VersionSuffix>([^<]*)", props)
    return f"{prefix}-{suffix[1]}" if suffix and suffix[1] else prefix


def variables(compose_file: str) -> set[str]:
    """Each setting of a Compose file with a variable of `deploy/.env` that gives its value: "<setting> <variable>"."""
    found, setting = set(), ""
    for line in compose_file.splitlines():
        if not line.lstrip().startswith("#"):
            name = re.match(r" *([\w-]+):", line)  # an item of a list belongs to the name above it
            setting = name[1] if name else setting
            found |= {f"{setting} {variable}" for variable in re.findall(r"(?<!\$)\$\{(\w+)", line)}
    return found


def random_text(length: int) -> str:
    alphabet = string.ascii_letters + string.digits
    return "".join(secrets.choice(alphabet) for _ in range(length))


_hidden: set[str] = set()


def hide(*values: str) -> None:
    """The secrets of the installation. They end with it, but the log of the workflow and its artefacts are public."""
    _hidden.update(values)
    if os.environ.get("GITHUB_ACTIONS") == "true":
        for value in values:
            print(f"::add-mask::{value}", flush=True)


def without_secrets(text: str) -> str:
    for value in _hidden:
        text = text.replace(value, "***")
    return text


@dataclass
class Answer:
    status: int
    headers: dict[str, str]
    body: bytes = field(repr=False)

    @property
    def text(self) -> str:
        return self.body.decode("utf-8", "replace")

    @property
    def json(self):
        return json.loads(self.body) if self.body.strip() else None


class Installation:
    """What the checks need, the same for Compose and Helm."""

    context: ssl.SSLContext
    migrated = True  # The last move ran the migration bundle. With Compose, `docker compose up -d` always does.
    own_roles = False  # The configuration of the operator names a database role for each service.
    built = ""  # The version whose images are only on this computer. The images of the others come from the registry.

    def __init__(self, work: Path, port: int) -> None:
        self.work, self.port, self.release = work, port, ""
        self._followers: list[subprocess.Popen[str]] = []

    def save(self, name: str, text: str) -> None:
        """A file for the person who reads a failure. The workflow keeps the folder `report`, so no secret goes there."""
        folder = self.work / "report"
        folder.mkdir(exist_ok=True)
        (folder / name).write_text(without_secrets(text), encoding="utf-8", newline="\n")

    def request(
        self,
        method: str,
        path: str,
        *,
        body: bytes | None = None,
        headers: dict[str, str] | None = None,
        timeout: float = 30,
    ) -> Answer:
        connection = http.client.HTTPSConnection("localhost", self.port, context=self.context, timeout=timeout)
        try:
            connection.request(
                method, path, body, {"Host": "localhost", "User-Agent": BROWSER, "Accept": "*/*", **(headers or {})}
            )
            answer = connection.getresponse()
            return Answer(answer.status, {name.lower(): value for name, value in answer.getheaders()}, answer.read())
        finally:
            connection.close()

    def roles(self) -> dict[str, str]:
        """The database role that each service must have now, by the names that the services give to their connections."""
        own = self.own_roles and self.release not in ONE_ROLE
        edge, control = ("kyberware_edge", "kyberware_control") if own else ("kyberware", "kyberware")
        return {"kyberware-edge": edge, "kyberware-control": control, "kyberware-analytics": control}

    def wrong_roles(self, answer: str) -> list[str]:
        """What is wrong in the answer of the SELECT statement of "Database Roles". Only kyberware-analytics can be absent."""
        rows, wanted = re.findall(r"^ *(\w+) *\| *(kyberware-[\w-]+) *$", answer, re.M), self.roles()
        wrong = [f"{name} has the role {role}" for role, name in rows if role != wanted.get(name)]
        names = {name for _, name in rows}
        return wrong + [f"{name} is absent" for name in ("kyberware-edge", "kyberware-control") if name not in names]

    def _verify_roles(self, select: Callable[[], str]) -> None:
        """The last step of "Database Roles". An edge node that nobody asks can have no connection to PostgreSQL."""
        ready = self.request("GET", "/readyz").text
        if "database: Healthy" not in ready.splitlines():
            raise CommandFailed(f"/readyz does not show `database: Healthy`: {ready}")
        answer = select()
        if wrong := self.wrong_roles(answer):
            raise CommandFailed(f"a service does not have its role: {', '.join(wrong)}\n{answer}")

    def keep_sessions(self) -> None:
        """What PostgreSQL does now, and who waits for whom: the reason when something hangs."""
        try:
            text = self.sql(
                "SELECT pid, usename, application_name, state, wait_event_type, wait_event, pg_blocking_pids(pid), "
                "now() - xact_start, now() - query_start, left(regexp_replace(query, '\\s+', ' ', 'g'), 300) "
                "FROM pg_stat_activity WHERE datname = current_database() ORDER BY query_start"
            )
        except CommandFailed as error:
            text = str(error)
        self.save("sessions.txt", text)

    def status(self, path: str) -> int:
        """The status that a visitor gets, or 0 without a connection: after its first start, Caddy still makes the certificate."""
        try:
            return self.request("GET", path, timeout=5).status
        except (OSError, http.client.HTTPException):
            return 0

    def _wait_for_control(self, seconds: float) -> None:
        """The proxy reaches the control plane later than the health check says. With Docker Compose, Caddy asks every 10 seconds
        whether it is healthy, and answers 503 until then. In a cluster, the network gets the address of a pod only after the pod is
        ready, and the proxy answers 502 until then. /healthz says nothing about this, because the edge node answers it."""
        wait_for(
            lambda: self.status("/api/v1/auth/config"),
            lambda status: status == 200,
            seconds,
            "the control plane does not answer",
        )

    def on_edge(self, host: str, path: str, headers: dict[str, str] | None = None, node: int = 1) -> Answer:
        """A request to one edge node, without the proxy: for a host without a site, or to ask each node by itself."""
        options = [
            part
            for name, value in {"User-Agent": BROWSER, **(headers or {}), "Host": host}.items()
            for part in ("-H", f"{name}: {value}")
        ]
        raw = self.inside("edge", ["curl", "-s", "-D", "-", *options, f"http://127.0.0.1:8080{path}"], node)
        head, _, body = raw.replace("\r\n", "\n").partition("\n\n")
        lines = head.splitlines()
        return Answer(
            int(lines[0].split()[1]),
            {name.lower(): value.strip() for name, _, value in (line.partition(":") for line in lines[1:])},
            body.encode(),
        )

    def empty_the_caches(self) -> None:
        """New edge nodes and an empty Valkey, so the next answer comes from PostgreSQL. Without this, a short link stays in
        Valkey for 10 minutes, and an association file for 15 minutes in Valkey and in the memory of an edge node."""
        self._restart_edge()
        answer = self._valkey("FLUSHALL")
        if answer != "OK":  # valkey-cli ends with 0 also when Valkey refuses the command
            raise CommandFailed(f"Valkey does not delete its entries: {answer}")
        self._wait_until_ready()

    def start_of_valkey(self) -> str:
        """The name of the current run of Valkey. When it changes, Valkey started again and has no entries from before."""
        return next(line.strip() for line in self._valkey("INFO server").splitlines() if line.startswith("run_id:"))

    def follow(self, name: str, command: list[str], env: dict[str, str] | None = None) -> None:
        """Writes the output of a program that does not end into a file of the work folder, until stop_following()."""
        with (self.work / name).open("w", encoding="utf-8") as file:
            self._followers.append(
                subprocess.Popen(command, stdout=file, stderr=subprocess.STDOUT, env={**os.environ, **(env or {})})
            )

    def stop_following(self) -> None:
        for process in self._followers:
            process.kill()
            process.wait()
        self._followers.clear()

    def refuse_old_names(self, readme: Readme, check: Callable[..., bool]) -> None:
        """An operator who does not read the changelog. The old name would lose its effect, so this version says what to do."""
        for variable, name, value, (new_variable, new_name) in OLD_NAMES:
            old, new = (name, new_name) if isinstance(self, Helm) else (variable, new_variable)
            said = self.with_an_old_name(readme, old, value)
            check(new in said, f"{old}={value} is refused, and the message has the new name {new}", said)

    # What a subclass has: install(release), upgrade(readme, release), go_back(readme, release), give_roles(readme, release),
    # with_an_old_name(readme, name, value), sql(query), inside(service, command, node), restart_control(), set_rotation_days(days),
    # logs(service, since), pods(), restarts(), host_address(), keep_logs(), removal, remove().


def reasons(log: str, last: int = 25) -> str:
    """The part of a log that says why something failed: the warnings and errors with their text, and the last lines."""
    lines, kept, keep = log.splitlines(), [], False
    for line in lines:
        text = re.sub(r"^\S+ +\| ", "", line)
        if re.match(r"[a-z]{4}: ", text):
            keep = text.startswith(("warn", "fail", "crit"))
        if keep:
            kept.append(line)
    end = [line for line in lines if "Npgsql.Command" not in line and "advisory" not in line][-last:]
    return "\n".join(line[:300] for line in [*kept[-60:], "…", *end])


def errors_in(log: str) -> list[str]:
    """The errors in the log of a service: the line with the category, for example "fail: Kyberware.Edge.X[1]", and its text.
    A process that ends with an exception writes no category."""
    lines = [line.strip() for line in log.splitlines()]
    if not any(re.match(r"(info|warn): ", line) for line in lines):
        # Without a normal line, the log is empty or has a different format, and nobody would see an error in it.
        raise CommandFailed(f"the log has no line that starts with `info: `: {log[-300:]!r}")
    pairs = zip(lines, [*lines[1:], ""])
    error = re.compile(r"(fail|crit): |Unhandled exception")
    return sorted({f"{line} {text}"[:300] for line, text in pairs if error.match(line)})


def check_the_migration(said: str, *wanted: str) -> None:
    """The output of the migration must have these texts of "Database Roles", and no warning about a right of a service."""
    missing = [text for text in wanted if text not in said]
    warnings = [line for line in said.splitlines() if "WARNING: The role" in line]
    if missing or warnings:
        raise CommandFailed(f"the output of the migration lacks {missing}, and its warnings are {warnings}\n{said[-2000:]}")


def wait_for(read, wanted, seconds: float, what: str):
    """Reads until the value is right. The message of the failure has the last value."""
    end = time.monotonic() + seconds
    while True:
        value = read()
        if wanted(value):
            return value
        if time.monotonic() > end:
            raise CommandFailed(f"after {seconds:.0f} s, {what}: {str(value)[:400]}")
        time.sleep(0.5)


class Compose(Installation):
    """README.md, Option A."""

    def __init__(self, work: Path, *, project: str, http_port: int, https_port: int, subnet: str) -> None:
        super().__init__(work, https_port)
        self.deploy = work / "deploy"
        self._values = {
            "KYBERWARE_DOMAIN": "localhost",
            "KYBERWARE_TLS": "internal",
            "KYBERWARE_HTTP_PORT": f"127.0.0.1:{http_port}",
            "KYBERWARE_HTTPS_PORT": f"127.0.0.1:{https_port}",
            "KYBERWARE_NETWORK_SUBNET": subnet,
            "KYBERWARE_CONSENT_MODE": "full",
            "POSTGRES_PASSWORD": random_text(40),
            "KYBERWARE_CONTROL_DB_PASSWORD": random_text(40),
            "KYBERWARE_EDGE_DB_PASSWORD": random_text(40),
            "VALKEY_PASSWORD": random_text(40),
            "KYBERWARE_MASTER_SECRET": random_text(60),
            "KYBERWARE_EDGE_SECRET": random_text(60),
            "KYBERWARE_BOOTSTRAP_INITIAL_API_KEY": f"kyberware_{random_text(8)}_{random_text(43)}",
            # The limits of a small server make each start slow, and a busy computer then fails the health checks.
            **{f"KYBERWARE_{name}_CPUS": str(cpus()) for name in ("EDGE", "CONTROL", "POSTGRES")},
        }
        self.owner_key = self._values["KYBERWARE_BOOTSTRAP_INITIAL_API_KEY"]
        hide(*(value for name, value in self._values.items() if re.search("PASSWORD|SECRET|API_KEY", name)))
        self._project, self._env = project, {"COMPOSE_PROJECT_NAME": project, "COMPOSE_PROGRESS": "quiet"}
        self._subnet = subnet

    @property
    def own_roles(self) -> bool:
        return "\nKYBERWARE_EDGE_DB_USER=" in (self.deploy / ".env").read_text(encoding="utf-8")

    # ---- the commands of an operator -----------------------------------------------------------

    def command(self, line: str, **options) -> str:
        return run(line, cwd=self.deploy, env=self._env, **options)

    def _copy_tree(self) -> None:
        """The folder `deploy` of the working tree, without the files of a local installation of the contributor."""
        own = shutil.ignore_patterns(".env", "docker-compose.override.yml", "geoip")
        shutil.copytree(ROOT / "deploy", self.deploy, ignore=own, dirs_exist_ok=True)

    def prepare_tree(self, version: str) -> None:
        """The folder `deploy` of the working tree with the .env of an operator who has one database role for all services, as
        each release before 1.0.0-b1. There is no installation yet."""
        self._copy_tree()
        file = self.deploy / ".env"
        shutil.copy(self.deploy / ".env.example", file)
        for name, value in {**self._values, "KYBERWARE_VERSION": version}.items():
            self.set_value(name, value)
        lines = file.read_text(encoding="utf-8").splitlines(keepends=True)
        kept = [line for line in lines if not re.match(r"KYBERWARE_(CONTROL|EDGE)_DB_(USER|PASSWORD)=", line)]
        file.write_text("".join(kept), encoding="utf-8", newline="\n")

    def set_value(self, name: str, value: str) -> None:
        file = self.deploy / ".env"
        text, count = re.subn(
            rf"^{name}=.*$", lambda _: f"{name}={value}", file.read_text(encoding="utf-8"), flags=re.M
        )
        file.write_text(text if count else f"{text}\n{name}={value}\n", encoding="utf-8", newline="\n")

    def install(self, release: str) -> None:
        """The steps of the release, from its own README.md."""
        self.release = release
        self._extract(release)
        own = f"label=com.docker.compose.project={self._project}"
        line = "{{.Actor.Attributes.name}} {{.Action}} {{.Actor.Attributes.exitCode}}"
        filters = [part for wanted in ("event=die", "event=oom", own) for part in ("--filter", wanted)]
        self.follow("events.txt", ["docker", "events", *filters, "--format", line])

        def set_required(_: Step) -> None:
            example = (self.deploy / ".env").read_text(encoding="utf-8")
            unknown = [name for name in self._values if f"\n{name}=" not in example]
            if unknown and release == tree_version():
                raise CommandFailed(f"deploy/.env.example does not have {', '.join(unknown)}")
            for name, value in self._values.items():
                if name not in unknown:  # an old release does not have the variables of a later one
                    self.set_value(name, value)
            if release.endswith("-dev"):
                self.set_value("KYBERWARE_VERSION", release)  # between two releases, the files name the last one
            elif f"KYBERWARE_VERSION={release}\n" not in (self.deploy / ".env").read_text(encoding="utf-8"):
                raise CommandFailed(f"the tag v{release} does not pin its own version in deploy/.env.example")
            if release in ("1.0.0-a1", "1.0.0-a2"):
                self._change_compose_file()
            else:
                self._write_override_file()

        def verify(_: Step) -> None:
            self.trust()
            wait_for(
                lambda: self.status("/healthz"),
                lambda status: status == 200,
                60,
                "/healthz does not answer 200",
            )
            self._wait_for_control(60)

        steps = Readme(self.work / "README.md").steps("Option A: Single Server (Docker Compose)")
        # This list is for the README.md of each release that the test installs, and for the one of this version. An old README.md
        # does not have a new step, so add a new step only when `steps` has it.
        known = [
            ("Open the `deploy` directory", lambda _: None),
            (
                "Copy `.env.example` to `.env`",
                lambda _: shutil.copy(self.deploy / ".env.example", self.deploy / ".env"),
            ),
            ("Set every `REQUIRED` variable", set_required),
            ("Run `docker compose up -d`", lambda step: self._up(step.command("docker compose up"))),
            ("**Verification:**", verify),
        ]
        play(steps, known)

    def _extract(self, release: str) -> None:
        """The folder `deploy` and README.md of the tag, or of the working tree when this is its version."""
        if release == tree_version():
            self._copy_tree()
            shutil.copy(ROOT / "README.md", self.work / "README.md")
            return
        files = ["archive", "--format=tar", f"v{release}", "deploy", "README.md"]
        archive = subprocess.run([*GIT, *files], capture_output=True)
        if archive.returncode != 0:
            said = archive.stderr.decode("utf-8", "replace").strip()
            raise CommandFailed(f"git cannot read the tag v{release} (`git fetch --tags` gets the tags): {said}")
        with tarfile.open(fileobj=BytesIO(archive.stdout)) as tar:
            tar.extractall(self.work, filter="data")

    def _write_override_file(self) -> None:
        """The own additions of the operator, as README.md says since 1.0.0-a3."""
        lines = ["services:"]
        for service, settings in OWN_SETTINGS.items():
            lines += [
                f"  kyberware-{service}:",
                "    environment:",
                *(f'      {name}: "{value}"' for name, value in settings.items()),
            ]
        (self.deploy / "docker-compose.override.yml").write_text(
            "\n".join(lines) + "\n", encoding="utf-8", newline="\n"
        )

    def _change_compose_file(self) -> None:
        """The operator adds variables to docker-compose.yml, as README.md of 1.0.0-a1 and 1.0.0-a2 says."""
        file = self.deploy / "docker-compose.yml"
        lines = file.read_text(encoding="utf-8").splitlines()
        for service, settings in OWN_SETTINGS.items():
            environment = lines.index("    environment:", lines.index(f"  kyberware-{service}:"))
            lines[environment + 1 : environment + 1] = [f'      {name}: "{value}"' for name, value in settings.items()]
        file.write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")

    def back_up(self, readme: Readme) -> None:
        copies = self.deploy.parent / "backup"

        def copy_away(_: Step) -> None:
            copies.mkdir(exist_ok=True)
            for name in ("kyberware.dump", ".env", "docker-compose.override.yml"):
                if (self.deploy / name).exists():
                    shutil.copy(self.deploy / name, copies / name)

        def verify(step: Step) -> None:
            if "TABLE DATA public links" not in self.command(step.command("docker compose exec")):
                raise CommandFailed("pg_restore --list does not name the table links")

        play(
            readme.steps("Back Up the Database and the Secrets"),
            [
                (
                    "Run `docker compose exec -T postgres pg_dump",
                    lambda step: self.command(step.command("docker compose exec")),
                ),
                ("Copy `kyberware.dump` and `.env`", copy_away),
                ("**Verification:**", verify),
            ],
        )

    def upgrade(self, readme: Readme, release: str) -> None:
        file = self.deploy / "docker-compose.yml"

        def take_compose_file(_: Step) -> None:
            before = variables(file.read_text(encoding="utf-8"))
            self._take_compose_file(release)
            lost = before - variables(file.read_text(encoding="utf-8")) - set(REMOVED_VARIABLES)
            if lost:  # the service then uses the default value, and nobody sees an error
                raise CommandFailed(f"these settings do not use their variable of deploy/.env anymore: {', '.join(sorted(lost))}")

        def set_version(step: Step) -> None:
            self.set_value("KYBERWARE_VERSION", release)
            output = self.command(step.command("docker compose config"))
            missing = [name for settings in OWN_SETTINGS.values() for name in settings if name not in output]
            if missing:
                raise CommandFailed(f"docker compose config does not have {', '.join(missing)}")

        play(
            readme.steps("Upgrade"),
            [
                ("If you changed `deploy/docker-compose.yml`", lambda _: self._write_override_file()),
                ("Back up the database and the secrets", lambda _: self.back_up(readme)),
                ("Replace `deploy/docker-compose.yml`", take_compose_file),
                ("In `deploy/.env`, set `KYBERWARE_VERSION`", set_version),
                ("Run `docker compose pull`", lambda step: self._pull(step.command("docker compose pull"), release)),
                ("Make sure that no backup", lambda _: self._no_backup_runs()),
                ("Run `docker compose up -d`", lambda step: self._up(step.command("docker compose up"))),
                ("**Verification:**", lambda step: self.verify(step, release)),
            ],
        )

    def go_back(self, readme: Readme, release: str) -> None:
        def pull_and_start(step: Step) -> None:
            self._pull(step.command("docker compose pull"), release)
            self._up(step.command("docker compose up"))

        play(
            readme.steps("Go Back to the Previous Release", "Docker Compose"),
            [
                ("Wait until no backup", lambda _: self._no_backup_runs()),
                ("Replace `deploy/docker-compose.yml`", lambda _: self._take_compose_file(release)),
                ("In `deploy/.env`, set `KYBERWARE_VERSION`", lambda _: self.set_value("KYBERWARE_VERSION", release)),
                ("Run `docker compose pull`, and then `docker compose up -d`", pull_and_start),
                (
                    "**Verification:** Do the last step of [Upgrade](#upgrade)",
                    lambda _: self.verify(readme.steps("Upgrade")[-1], release),
                ),
            ],
        )

    def give_roles(self, readme: Readme, release: str) -> None:
        """An operator of a release before 1.0.0-b1 does this some time after the upgrade, or never."""

        def add_variables(step: Step) -> None:
            for name, value in (line.split("=") for line in step.block("sh").splitlines()):
                self.set_value(name, value or self._values[name])

        def migrate(step: Step) -> None:
            lines = re.findall(r"must have the line `([^`]+)`", step.text)
            check_the_migration(self.command(step.command("docker compose run")), *lines)

        def verify(step: Step) -> None:
            self._wait_until_ready()
            self._wait_for_control(40)
            self._verify_roles(lambda: self.command(step.command("docker compose exec")))

        play(
            readme.steps(*ROLES_WITH_COMPOSE),
            [
                ("Add these lines to `deploy/.env`", add_variables),
                ("Make sure that no backup", lambda _: self._no_backup_runs()),
                ("Run `docker compose run --rm migrate`", migrate),
                ("Run `docker compose up -d`", lambda step: self._up(step.command("docker compose up"))),
                ("**Verification:**", verify),
            ],
        )

    def keep_backup(self) -> None:
        """The backup from before the first upgrade. The next one would replace it."""
        shutil.copytree(self.work / "backup", self.work / "first-backup", dirs_exist_ok=True)

    def restore(self, readme: Readme, release: str) -> None:
        """A new server with the release of the backup. This is the way back when an old release cannot use the new database."""
        copies = self.work / "first-backup"
        self.command("docker compose down --volumes --remove-orphans")
        shutil.rmtree(self.deploy)
        self._extract(release)

        def copy_back(_: Step) -> None:
            for name in (".env", "docker-compose.override.yml"):
                if (copies / name).exists():
                    shutil.copy(copies / name, self.deploy / name)

        def restore_dump(step: Step) -> None:
            shutil.copy(copies / "kyberware.dump", self.deploy / "kyberware.dump")
            try:
                self.command(step.command("docker compose exec"))
            except CommandFailed as error:
                # README.md: "If step 3 then ends with a connection error, wait some seconds and do step 3 again."
                if "connection" not in str(error):
                    raise
                print("      again, because PostgreSQL was not ready", flush=True)
                time.sleep(10)
                self.command(step.command("docker compose exec"))

        def verify(_: Step) -> None:
            self.trust()
            self.verify(readme.steps("Upgrade")[-1], release)

        play(
            readme.steps("Restore the Database"),
            [
                ("Copy `.env` from the backup", copy_back),
                ("Start only PostgreSQL", lambda step: self.command(step.command("docker compose up"))),
                ("Restore the dump", restore_dump),
                (
                    "Set the storage parameter of the `links` table",
                    lambda step: self.command(step.command("docker compose exec")),
                ),
                ("Start the stack", lambda step: self._up(step.command("docker compose up"))),
                ("**Verification:**", verify),
            ],
        )

    def with_an_old_name(self, _: Readme, variable: str, value: str) -> str:
        """What the control plane says when deploy/.env still has the old variable with this value. This is one more container, so
        the services continue to run."""
        file = self.deploy / ".env"
        before = file.read_text(encoding="utf-8")
        self.set_value(variable, value)
        try:
            self.command("timeout 90 docker compose run --rm --no-deps -T kyberware-control")
        except CommandFailed as error:
            return str(error)
        finally:
            file.write_text(before, encoding="utf-8", newline="\n")
        return "the control plane ended without an error"

    def _take_compose_file(self, release: str) -> None:
        text = file_of(release, "deploy/docker-compose.yml")
        (self.deploy / "docker-compose.yml").write_text(text, encoding="utf-8", newline="\n")

    def _pull(self, line: str, release: str) -> None:
        # The registry does not have the images that this computer built. For a published release, the command is the one of
        # README.md.
        self.command(f"{line} --policy missing" if release == self.built else line)

    def _no_backup_runs(self) -> None:
        wait_for(
            lambda: self.sql("select count(*) from pg_stat_activity where application_name = 'pg_dump'"),
            lambda count: count == "0",
            60,
            "a pg_dump still runs",
        )

    def _up(self, line: str) -> None:
        started = time.monotonic()
        try:
            self.command(line)
        except CommandFailed as error:
            logs = {
                name: self.command(f"docker compose logs --no-color --no-log-prefix {name}", check=False)
                for name in ("migrate", "kyberware-control", "kyberware-edge")
            }
            raise CommandFailed(
                "\n".join([str(error), *(f"--- the log of {name}:\n{reasons(log)}" for name, log in logs.items())])
            ) from None
        print(f"      {time.monotonic() - started:.0f} s", flush=True)

    def verify(self, step: Step, release: str) -> None:
        """The last step of "Upgrade": the versions, the states, /healthz, and a control plane that answers. The checks after
        the move read the list of the short links, from the API (data.py) and, with --cli, with `kyberware links list` of both
        versions (clients.py)."""
        self.command(step.command("docker compose ps"))
        rows = self._wait_until_ready()
        wrong = [row for row in rows if not row[1].endswith(f":{release}")]
        if {row[0] for row in rows} != {"migrate", "kyberware-control", "kyberware-edge"} or wrong:
            raise CommandFailed(f"docker compose ps -a does not show {release}: {rows}")
        self._wait_for_control(40)
        self.release = release

    # ---- what the checks need ------------------------------------------------------------------

    def _wait_until_ready(self) -> list[tuple[str, str, str]]:
        rows = wait_for(
            self.pods,
            lambda found: all(state in ("healthy", "exited 0") for _, _, state in found),
            240,
            "a service is not healthy",
        )
        wait_for(
            lambda: self.status("/healthz"),
            lambda value: value == 200,
            40,
            "/healthz does not answer 200",
        )
        return rows

    def trust(self) -> None:
        """The certificate authority that Caddy made at its first start (KYBERWARE_TLS=internal)."""
        path = "/data/caddy/pki/authorities/local/root.crt"
        certificate = wait_for(
            lambda: self.command(f"docker compose exec -T caddy cat {path}", check=False),
            lambda text: "END CERTIFICATE" in text,
            60,
            "Caddy has no certificate authority",
        )
        (self.deploy.parent / "ca.crt").write_text(certificate, encoding="utf-8", newline="\n")
        self.context = ssl.create_default_context(cadata=certificate)

    def pods(self) -> list[tuple[str, str, str]]:
        lines = self.command(
            'docker compose ps -a --format "{{.Service}}|{{.Image}}|{{.State}}|{{.ExitCode}}|{{.Health}}"'
        ).splitlines()
        rows = [line.split("|") for line in lines if "/kyberware-" in line]
        return [
            (service, image, health or (f"exited {code}" if state == "exited" else state))
            for service, image, state, code, health in rows
        ]

    # The checks make hundreds of these calls, and `docker compose exec` takes three times as long as `docker exec`.

    def sql(self, query: str) -> str:
        container = f"{self._project}-postgres-1"
        return run(["docker", "exec", "-i", container, *PSQL, "kyberware"], stdin=query).strip()

    def inside(self, service: str, command: list[str], node: int = 1) -> str:
        return run(["docker", "exec", f"{self._project}-kyberware-{service}-{node}", *command])

    def restart_control(self) -> None:
        self.command("docker compose restart kyberware-control")
        self._wait_for_control(240)

    def _restart_edge(self) -> None:
        self.command("docker compose restart kyberware-edge")

    def _valkey(self, command: str) -> str:
        return self.command(
            f"docker compose exec -T valkey sh -c 'REDISCLI_AUTH=\"$VALKEY_PASSWORD\" valkey-cli {command}'"
        ).strip()

    def restarts(self) -> list[str]:
        """The services that ended by themselves and that Docker started again, with the reason. The reason comes from the
        events, because Docker forgets it at the next start. A restart by the test sets the number to 0."""
        containers = self.command("docker compose ps -aq").split()
        rows = run(["docker", "inspect", "-f", "{{.Name}} {{.RestartCount}}", *containers]).splitlines()
        events = [line.split() for line in (self.work / "events.txt").read_text(encoding="utf-8").splitlines()]
        found = []
        for name, count in (row.removeprefix("/").split() for row in rows):
            if count != "0":
                own = [event for event in events if event[0] == name]
                codes = [event[2] for event in own if event[1] == "die"][-int(count) :]
                memory = " (out of memory)" if any(event[1] == "oom" for event in own) else ""
                found.append(f"{name} (restarts: {count}), exit code {', '.join(codes) or 'unknown'}{memory}")
        return found

    def set_rotation_days(self, days: int) -> None:
        self.set_value("KYBERWARE_KEY_ROTATION_DAYS", str(days))
        self.command("docker compose up -d kyberware-control")
        self._wait_for_control(240)

    def logs(self, service: str, since: float) -> str:
        # For a service that does not exist, Docker Compose answers with nothing and with exit code 0.
        name = service if service in ("postgres", "migrate") else f"kyberware-{service}"
        return self.command(
            f"docker compose logs --no-color --no-log-prefix --since {int(time.time() - since) + 1}s {name}"
        )

    def host_address(self) -> str:
        """The address of this computer in the network of the containers."""
        return self._subnet.rsplit(".", 1)[0] + ".1"

    @property
    def removal(self) -> str:
        return f"docker compose -p {self._project} down --volumes, and delete {self.work}"

    def keep_logs(self) -> None:
        self.keep_sessions()
        for name in ("migrate", "kyberware-control", "kyberware-edge", "postgres", "valkey", "caddy"):
            self.save(f"{name}.log", self.command(f"docker compose logs --no-color --timestamps {name}", check=False))
        self.save("containers.txt", self.command("docker compose ps -a", check=False))
        if (self.work / "events.txt").exists():
            self.save("events.txt", (self.work / "events.txt").read_text(encoding="utf-8"))

    def remove(self) -> None:
        if (self.deploy / "docker-compose.yml").exists():
            self.command("docker compose down --volumes --remove-orphans")


class Helm(Installation):
    """README.md, Option B, in a kind cluster, with a PostgreSQL that does not belong to the chart."""

    REGISTRY = f"oci://ghcr.io/{OWNER}/charts/kyberware"
    # The cluster ends with the test, and only this computer can reach it.
    PASSWORDS = {
        "kyberware": "kind-ci-postgres",
        "kyberware_control": "kind-ci-control",
        "kyberware_edge": "kind-ci-edge",
    }

    def __init__(self, work: Path, *, cluster: str, https_port: int) -> None:
        super().__init__(work, https_port)
        self._cluster, self._env = cluster, {"KUBECONFIG": str(work / "kubeconfig")}
        self._days, self._tag = 90, ""
        self._secrets: dict[str, str] = {}

    def command(self, line: str, **options) -> str:
        return run(line, cwd=self.work, env={**self._env, **self._secrets}, **options)

    # ---- the commands of an operator -----------------------------------------------------------

    def _write_values(self) -> None:
        text = (Path(__file__).parent / "kind/my-values.yaml").read_text(encoding="utf-8")
        for service, settings in OWN_SETTINGS.items():
            text = text.replace(
                f"@{service.upper()}@", "\n".join(f'      {name}: "{value}"' for name, value in settings.items())
            )
        # An old chart refuses a value that it does not know, so these two are only there after the step that asks for them.
        connection = 'ConnectionString: "Host=kyberware-postgres;Database=kyberware;Username=kyberware'
        roles = [
            f'  {service}{connection}_{service};Password={self.PASSWORDS[f"kyberware_{service}"]}"'
            for service in ("control", "edge")
            if self.own_roles
        ]
        text = text.replace("@ROLES@", "\n".join(roles)).replace("@TAG@", self._tag).replace("@DAYS@", str(self._days))
        (self.work / "my-values.yaml").write_text(text, encoding="utf-8", newline="\n")

    def _chart(self, line: str, release: str) -> str:
        """The command of README.md with the chart of `release`. A chart that is not published comes from the working tree."""
        published = re.compile(re.escape(self.REGISTRY) + r" --version \S+")
        if not published.search(line):
            raise CommandFailed(f"the command does not install {self.REGISTRY}: {line}")
        packaged = self.work / f"kyberware-{release}.tgz"
        chart = str(packaged) if packaged.exists() else f"{self.REGISTRY} --version {release}"
        return published.sub(lambda _: chart, line)

    def package_tree(self, release: str) -> None:
        """As the job `helm` of .github/workflows/release.yml makes the chart."""
        copy = self.work / "chart"
        shutil.copytree(ROOT / "deploy/helm/kyberware", copy, dirs_exist_ok=True)
        self.command(
            f"helm dependency update {copy} && helm package {copy} --version {release} --app-version {release} --destination {self.work}"
        )

    def prepare(self) -> None:
        """The cluster with a PostgreSQL, a Valkey and a proxy, and with the images that only this computer has."""
        here = Path(__file__).parent
        self.command(
            f"kind create cluster --name {self._cluster} --image {KIND_NODE} --config {here / 'kind/cluster.yaml'} --wait 120s"
        )
        if self.built:
            images = " ".join(f"ghcr.io/{OWNER}/kyberware-{name}:{self.built}" for name in ("edge", "control"))
            self.command(f"kind load docker-image {images} --name {self._cluster}")
        stores = (ROOT / ".github/helm/stores.yaml").read_text(encoding="utf-8")
        # README.md permits PostgreSQL 16 or later. The Compose stack has 19, so this test takes the oldest one.
        stores, versions = re.subn("image: postgres:19-alpine", "image: postgres:16-alpine", stores)
        # The names of README.md are free for the installation: its role is no superuser, and its database does not exist yet.
        stores, names = re.subn(r'(value: |")kyberware(?=["\n])', r"\1postgres", stores)
        assert (versions, names) == (1, 4), ".github/helm/stores.yaml has a different form"
        (self.work / "stores.yaml").write_text(stores, encoding="utf-8", newline="\n")
        self.command(f"kubectl apply -f stores.yaml -f {here / 'kind/front.yaml'}")
        for target in ("deploy/kyberware-postgres", "deploy/kyberware-valkey", "deploy/front -n ingress-nginx"):
            self.command(f"kubectl rollout status {target} --timeout=180s")
        # As with a managed service, the operator has an administrator that can create roles and databases, and no superuser.
        self.command(
            "kubectl exec -i deploy/kyberware-postgres -- psql -U postgres -v ON_ERROR_STOP=1",
            stdin="CREATE ROLE administrator LOGIN CREATEROLE CREATEDB;",
        )

    def _as_administrator(self, sql: str) -> str:
        """SQL of README.md, with the passwords of this installation."""
        with_password = lambda role: f"{role[1]} '{self.PASSWORDS[role[2]]}'"
        return self.command(
            "kubectl exec -i deploy/kyberware-postgres -- psql -U administrator -d postgres -v ON_ERROR_STOP=1",
            stdin=re.sub(r"(ROLE (\w+) LOGIN PASSWORD) 'REPLACE_ME'", with_password, sql),
        )

    def install(self, release: str) -> None:
        self.release = self._tag = release
        own = self.work / "README.md"
        own.write_text(file_of(release, "README.md"), encoding="utf-8", newline="\n")
        readme = Readme(own)

        def create_roles(_: Step) -> None:
            for step in readme.steps(*ROLES_ON_AN_EXTERNAL_SERVER)[:2]:  # the owner with the database, then the services
                self._as_administrator(step.block("sql"))
            self.own_roles = True

        def generate(step: Step) -> None:
            block = step.commands[0]
            values = self.command(block + '\nprintf "%s\\n" "$owner_key" "$master_secret" "$edge_secret"').split()
            hide(*values)
            self._secrets = dict(zip(("owner_key", "master_secret", "edge_secret"), values))
            self.owner_key = values[0]

        def verify(step: Step) -> None:
            self.command(step.command("kubectl get pods"))
            self._wait_for_pods(240)  # `helm install` of README.md has no --wait, and the cluster does not have the images yet
            if "1" != self.command("kubectl get job kyberware-migrate -o jsonpath='{.status.succeeded}'"):
                raise CommandFailed("the migration job did not complete")
            self.trust()
            wait_for(
                lambda: self.status("/healthz"),
                lambda status: status == 200,
                60,
                "/healthz does not answer 200",
            )
            self._wait_for_control(60)
            if self.own_roles:
                self._verify_job_and_roles(readme)

        steps = readme.steps("Option B: Kubernetes (Helm)")
        # As in the class Compose: add a new step only when `steps` has it.
        known = [
            ("Create `my-values.yaml`", lambda _: self._write_values()),
            ("Generate a bootstrap owner key", generate),
            ("Install the chart", lambda step: self._helm(self._chart(step.command("helm install"), release))),
            ("**Verification:**", verify),
        ]
        if steps[0].text.startswith("Create the database and the three roles"):  # since 1.0.0-b1
            known.insert(0, ("Create the database and the three roles", create_roles))
        else:
            # An older README.md only asks for a server. The database and its owner then come from the README.md of today.
            self._as_administrator(Readme(ROOT / "README.md").steps(*ROLES_ON_AN_EXTERNAL_SERVER)[0].block("sql"))
        play(steps, known)

    def _verify_job_and_roles(self, readme: Readme) -> None:
        """Steps 5 and 6 of "Database Roles" for an external server, without `helm upgrade`."""
        log = self.command(readme.steps(*ROLES_ON_AN_EXTERNAL_SERVER)[4].command("kubectl logs"))
        check_the_migration(log, "kyberware_control", "kyberware_edge")
        above = readme.steps(*ROLES_WITH_COMPOSE)[-1].command("docker compose exec")  # "the `SELECT` statement above"
        self._verify_roles(lambda: self._as_administrator(re.search(r'"(SELECT .+)"$', above)[1]))

    def give_roles(self, readme: Readme, release: str) -> None:
        """As in the class Compose."""

        def name_roles(_: Step) -> None:
            self.own_roles = True
            self._write_values()

        def apply(step: Step) -> None:
            upgrade = readme.step_named_in(step, "Upgrade a Helm Installation")
            self._helm(self._chart(upgrade.command("helm upgrade kyberware"), release))

        def verify(_: Step) -> None:
            self._wait_until_ready()
            self._verify_job_and_roles(readme)

        self._follow_logs("edge, control", "--since=1s")  # what they say during the move
        self.migrated = True
        play(
            readme.steps(*ROLES_ON_AN_EXTERNAL_SERVER),
            [
                ("Sign in to the server as an administrator", lambda _: None),  # The database and its owner exist.
                ("Create the roles of the two services", lambda step: self._as_administrator(step.block("sql"))),
                ("Set the three roles in your configuration", name_roles),
                ("If the edge nodes read from a replica", lambda _: None),  # They do not.
                ("Apply the configuration", apply),
                ("**Verification:**", verify),
            ],
        )

    def upgrade(self, readme: Readme, release: str) -> None:
        def back_up(_: Step) -> None:
            self.command("kubectl exec deploy/kyberware-postgres -- pg_dump -U postgres -Fc kyberware > kyberware.dump")

        def remove_tags(_: Step) -> None:
            self._tag = ""
            self._write_values()

        self._follow_logs("edge, control", "--since=1s")  # what they say during the move
        self.migrated = True
        play(
            readme.steps("Upgrade a Helm Installation"),
            [
                ("Back up your external PostgreSQL server", back_up),
                ("In every values file that has them, set `image.edge.tag`", remove_tags),
                (
                    "Set the shell variables `master_secret` and `edge_secret`",
                    lambda _: self._secrets.pop("owner_key", None),
                ),
                (
                    "Run `helm upgrade`",
                    lambda step: self._helm(self._chart(step.command("helm upgrade kyberware"), release)),
                ),
                ("**Verification:**", lambda step: self.verify(step, release)),
            ],
        )

    def with_an_old_name(self, readme: Readme, name: str, value: str) -> str:
        """What `helm upgrade` says when the values of the operator still have the old name with this value. The chart stops before
        it changes the cluster."""
        step = next(step for step in readme.steps("Upgrade a Helm Installation") if step.text.startswith("Run `helm upgrade`"))
        line = self._chart(step.command("helm upgrade kyberware"), self.release)
        try:
            self.command(f"{line} --set {name}={value}")
        except CommandFailed as error:
            return str(error)
        return "helm upgraded the installation"

    def go_back(self, readme: Readme, release: str) -> None:
        def find(step: Step) -> None:
            history = self.command(step.command("helm history")).splitlines()
            names, *rows = [[cell.strip() for cell in line.split("\t")] for line in history]
            version, status = names.index("APP VERSION"), names.index("STATUS")
            found = [row[0] for row in rows if row[version] == release and row[status] == "superseded"]
            if not found:
                raise CommandFailed("helm history has no superseded revision of " + release + "\n" + "\n".join(history))
            self._revision = found[-1]

        self._follow_logs("edge, control", "--since=1s")  # what they say during the move
        self.migrated = False  # README.md: "The migration job does not run."
        play(
            readme.steps("Go Back to the Previous Release", "Helm"),
            [
                ("Run `helm history kyberware`", find),
                (
                    "Run `helm rollback kyberware <revision>",
                    lambda step: self._helm(step.command("helm rollback").replace("<revision>", self._revision)),
                ),
                (
                    "**Verification:** Do the last step of [Upgrade a Helm Installation]",
                    lambda _: self.verify(readme.steps("Upgrade a Helm Installation")[-1], release),
                ),
            ],
        )

    def _helm(self, line: str) -> None:
        started = time.monotonic()
        try:
            self.command(line, timeout=1500)
        except CommandFailed as error:
            seen = self.command(
                "kubectl get pods,jobs -o wide; kubectl get events --sort-by=.lastTimestamp | tail -20; "
                "kubectl logs job/kyberware-migrate --tail 40; kubectl logs -l app.kubernetes.io/component=control --tail 30",
                check=False,
            )
            raise CommandFailed(f"{error}\n--- the cluster:\n{seen[-6000:]}") from None
        print(f"      {time.monotonic() - started:.0f} s", flush=True)

    def verify(self, step: Step, release: str) -> None:
        def current() -> bool:
            lines = self.command(step.command("kubectl get pods")).splitlines()[1:]
            ours = [line.split()[1] for line in lines if "/kyberware-" in line and "migrate" not in line]
            return len(ours) == 4 and all(image.endswith(f":{release}") for image in ours)

        wait_for(current, bool, 90, f"a pod does not have the image of {release}")
        self._wait_until_ready()
        self.release = release

    # ---- what the checks need ------------------------------------------------------------------

    def _wait_for_pods(self, seconds: float) -> None:
        wait_for(
            self.pods,
            lambda rows: len(rows) == 4 and all(state == "ready" for _, _, state in rows),
            seconds,
            "a pod is not ready",
        )

    def _wait_until_ready(self) -> None:
        self._wait_for_pods(120)
        wait_for(
            lambda: self.status("/healthz"),
            lambda status: status == 200,
            40,
            "/healthz does not answer 200",
        )
        self._wait_for_control(40)

    def trust(self) -> None:
        path = "/data/caddy/pki/authorities/local/root.crt"
        certificate = wait_for(
            lambda: self.command(f"kubectl exec -n ingress-nginx deploy/front -- cat {path}", check=False),
            lambda text: "END CERTIFICATE" in text,
            60,
            "Caddy has no certificate authority",
        )
        (self.work / "ca.crt").write_text(certificate, encoding="utf-8", newline="\n")
        self.context = ssl.create_default_context(cadata=certificate)

    def _items(self) -> list[dict]:
        pods = self.command("kubectl get pods -l 'app.kubernetes.io/component in (edge, control)' -o json")
        return json.loads(pods)["items"]

    def pods(self) -> list[tuple[str, str, str]]:
        return [
            (
                item["metadata"]["labels"]["app.kubernetes.io/component"],
                item["spec"]["containers"][0]["image"],
                (
                    "ready"
                    if any(c["type"] == "Ready" and c["status"] == "True" for c in item["status"].get("conditions", []))
                    and "deletionTimestamp" not in item["metadata"]
                    else "stopping" if "deletionTimestamp" in item["metadata"] else "not ready"
                ),
            )
            for item in self._items()
        ]

    def restarts(self) -> list[str]:
        """The edge and control pods whose container ended by itself and that Kubernetes started again, with the reason. The
        migration job is not one of them: it starts again when the database is locked."""
        found = []
        for name, container in (
            (item["metadata"]["name"], container)
            for item in self._items()
            for container in item["status"].get("containerStatuses", [])
        ):
            if container["restartCount"]:
                end = container.get("lastState", {}).get("terminated", {})
                said = " ".join(self.command(f"kubectl logs {name} --previous --tail 10", check=False).split())
                found.append(
                    f"{name} (restarts: {container['restartCount']}), exit code {end.get('exitCode', 'unknown')} "
                    f"({end.get('reason')}), its last words: {said[-200:]}"
                )
        return found

    def sql(self, query: str) -> str:
        server = ["kubectl", "exec", "-i", "deploy/kyberware-postgres", "--"]
        return run([*server, *PSQL, "postgres"], env=self._env, stdin=query).strip()

    def inside(self, service: str, command: list[str], node: int = 1) -> str:
        pods = sorted(self.command(f"kubectl get pods -l app.kubernetes.io/component={service} -o name").split())
        return run(["kubectl", "exec", pods[node - 1], "--", *command], env=self._env)

    def restart_control(self) -> None:
        self.command(
            "kubectl rollout restart deploy/kyberware-control && kubectl rollout status deploy/kyberware-control --timeout=180s"
        )
        self._wait_for_pods(120)
        self._wait_for_control(40)

    def _restart_edge(self) -> None:
        self._follow_logs("edge")
        self.command("kubectl delete pods -l app.kubernetes.io/component=edge --timeout=180s")

    def _valkey(self, command: str) -> str:
        return self.command(f"kubectl exec deploy/kyberware-valkey -- valkey-cli {command}").strip()

    def set_rotation_days(self, days: int) -> None:
        self._days = days
        self._write_values()
        line = (
            f'helm upgrade kyberware {self.REGISTRY} --version {self.release} -f my-values.yaml --set secrets.masterSecret="$master_secret" '
            '--set secrets.edgeSecret="$edge_secret" --set secrets.bootstrapOwnerKey="$owner_key" --wait --timeout 10m'
        )
        self._helm(self._chart(line, self.release))

    def _follow_logs(self, components: str, *options: str) -> None:
        """The logs of pods that go now. Kubernetes deletes them with the pod."""
        for name in self.command(
            f"kubectl get pods -l 'app.kubernetes.io/component in ({components})' -o name"
        ).split():
            self.follow(f"old-{name.split('/')[1]}.log", ["kubectl", "logs", "-f", *options, name], self._env)

    def logs(self, service: str, since: float) -> str:
        if service == "postgres":
            return self.command(f"kubectl logs deploy/kyberware-postgres --since={int(time.time() - since) + 1}s")
        if service == "migrate":
            return self.command("kubectl logs job/kyberware-migrate")
        new = self.command(
            f"kubectl logs -l app.kubernetes.io/component={service} --since={int(time.time() - since) + 1}s --tail=-1"
        )
        old = [
            path.read_text(encoding="utf-8", errors="replace")
            for path in self.work.glob(f"old-kyberware-{service}-*.log")
            if path.stat().st_mtime >= since
        ]
        return "\n".join([new, *old])

    def host_address(self) -> str:
        found = run(
            ["docker", "network", "inspect", "kind", "-f", "{{range .IPAM.Config}}{{.Gateway}} {{end}}"]
        ).split()
        return next(address for address in found if ":" not in address)

    @property
    def removal(self) -> str:
        return f"kind delete cluster --name {self._cluster}, and delete {self.work}"

    def keep_logs(self) -> None:
        self.keep_sessions()
        self.save(
            "cluster.txt",
            self.command(
                "kubectl get pods,jobs,deploy,networkpolicy -A -o wide; kubectl get events --sort-by=.lastTimestamp; "
                "kubectl describe pods; helm history kyberware",
                check=False,
            ),
        )
        for name in self.command("kubectl get pods -o name", check=False).split():
            for end, option in (("", ""), ("-previous", " --previous")):  # a container that started again has two logs
                log = self.command(f"kubectl logs {name} --all-containers --timestamps{option}", check=False)
                if log or not option:
                    self.save(f"{name.split('/')[1]}{end}.log", log)
        for path in self.work.glob("old-*.log"):
            self.save(path.name, path.read_text(encoding="utf-8", errors="replace"))

    def remove(self) -> None:
        self.command(f"kind delete cluster --name {self._cluster}")


# kind v0.33.0 and its node image, as in .github/workflows/helm.yml.
KIND_NODE = "kindest/node:v1.34.11@sha256:44e222ee2132dab25ff87301682f89eb82c7880ea3a1bf543bfe9708fd08d67d"
