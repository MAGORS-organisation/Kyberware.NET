"""The CLI client of one release with the server of another one.

docs/cli.md asks for the CLI client of the server's own release, but people upgrade the two at different times. The rule of
this test: a command of the other client gives the same result, or it ends with an error. It never gives a wrong result.
"""

from __future__ import annotations

import functools
import hashlib
import json
import os
import platform
import subprocess
import tarfile
import urllib.request
from pathlib import Path

from data import Checks, Data
from installation import CommandFailed

# A command that only reads, and what counts in its answer: the values of these members, in any depth.
READS: dict[str, tuple[list[str], tuple[str, ...]]] = {
    "all short links": (["links", "list", "--limit", "400"], ("slug",)),
    "the short links of one domain": (
        ["links", "list", "--domain", "counted.example.com", "--limit", "400"],
        ("slug",),
    ),
    "the short links of one template": (["links", "list", "--template", "Zľava – jar", "--limit", "400"], ("slug",)),
    "the short links that are switched off": (["links", "list", "--status", "archived", "--limit", "400"], ("slug",)),
    "the versions of a short link": (["links", "versions", "edited"], ("version",)),
    "the way of an iPhone": (
        ["links", "test", "app", "--platform", "ios"],
        ("decision", "store_url", "matched_rule_id"),
    ),
    "the templates": (["links", "templates", "list"], ("name",)),
    "the domains": (["domains", "list"], ("host",)),
    "the apps": (["apps", "list"], ("bundle_id", "platform")),
    "the API keys": (["keys", "list", "--all"], ("prefix",)),
    "the webhooks": (["webhooks", "list"], ("url",)),
    "the deliveries": (["webhooks", "deliveries", "list", "--limit", "20"], ("id",)),
    "the workspaces": (["workspaces", "list"], ("slug",)),
    "the clicks of the channels": (["stats", "breakdown", "channel", "--last", "120d"], ("key", "clicks")),
}


RELEASES = "https://github.com/MAGORS-organisation/Kyberware.NET/releases/download"
SECONDS = 60  # for one command


class Clients:
    def __init__(self, folder: Path, data: Data) -> None:
        self._data, self._folder = data, folder

    def program(self, release: str) -> Path:
        """The program from the archive in the folder. The archive of a published release is downloaded, as docs/cli.md says."""
        name = f"kyberware-cli-{release}-linux-{'arm64' if platform.machine() == 'aarch64' else 'x64'}"
        program, archive = self._folder / f"kyberware-{release}", self._folder / f"{name}.tar.gz"
        if program.exists() and not (archive.exists() and archive.stat().st_mtime > program.stat().st_mtime):
            return program  # from an earlier call; a newer archive has a new build of the working tree
        if not archive.exists() and release == self._data.on.built:
            raise CommandFailed(f"{archive} is missing: .github/scripts/cli-package.py package --rid linux-x64 makes it")
        if not archive.exists():
            content = _download(f"{RELEASES}/v{release}/{archive.name}")
            sums = _download(f"{RELEASES}/v{release}/kyberware-cli-{release}-sha256sums.txt").decode()
            if f"{hashlib.sha256(content).hexdigest()}  {archive.name}" not in sums.splitlines():
                raise ValueError(f"the checksum of {archive.name} is wrong")
            self._folder.mkdir(parents=True, exist_ok=True)
            archive.write_bytes(content)
        with tarfile.open(archive) as tar:
            program.write_bytes(tar.extractfile(f"{name}/kyberware").read())
        program.chmod(0o755)
        return program

    def _run(self, release: str, arguments: list[str]) -> subprocess.CompletedProcess[str]:
        on = self._data.on
        program = [str(self.program(release)), *arguments, "--json"]
        environment = {
            **os.environ,
            "KYBERWARE_SERVER": f"https://localhost:{on.port}",
            "KYBERWARE_API_KEY": self._data.keys["owner"],
            "KYBERWARE_CONFIG_DIR": str(on.work / "cli"),
            "SSL_CERT_FILE": str(on.work / "ca.crt"),
            "NO_COLOR": "1",
            # Caddy offers HTTP/3 in each answer. A client of 1.0.0-a1 to 1.0.0-a3 then listens for changes of the network, and it
            # can hang at its own end when a container starts or stops at this moment (issue #69). Without HTTP/3, it does not
            # listen.
            "DOTNET_SYSTEM_NET_HTTP_SOCKETSHTTPHANDLER_HTTP3SUPPORT": "false",
        }
        try:
            return subprocess.run(
                program,
                stdin=subprocess.DEVNULL,
                capture_output=True,
                text=True,
                encoding="utf-8",
                timeout=SECONDS,
                env=environment,
            )
        except subprocess.TimeoutExpired as error:
            # The client says on standard error when it waits, for example for a rate limit.
            printed, said = ((part or b"").decode("utf-8", "replace").strip() for part in (error.stdout, error.stderr))
            raise CommandFailed(
                f"kyberware {release} {' '.join(arguments)} did not end after {SECONDS} s. It printed {len(printed)} characters, "
                f"and it says: {said or 'nothing'}"
            ) from None

    def compare(self, checks: Checks, server: str, other: str) -> None:
        """The client of the server's own release says what is right."""
        for name in READS:
            checks.group(functools.partial(self._compare_command, checks, server, other, name))

    def _compare_command(self, checks: Checks, server: str, other: str, name: str) -> None:
        arguments, members = READS[name]
        own, foreign = self._run(server, arguments), self._run(other, arguments)
        if own.returncode != 0:
            checks(False, f"kyberware {server}: {name}", own.stderr)
            return
        # First the answer of the server's own client: when the server refuses the other one, nothing else looks at it.
        right = answer(own.stdout, members)
        problem = "" if right else f"the answer has none of the members {', '.join(members)}: {own.stdout[:200]!r}"
        if right and name == "all short links":  # README.md verifies an upgrade with this command
            known = {f"slug={entry.split()[-1]}" for entry in self._data.before["short links in the list"]}
            if known - set(right):
                problem = f"the answer does not have {sorted(known - set(right))}"
        if not checks(not problem, f"kyberware {server}: {name}: {len(right)} values", problem):
            return
        text = f"kyberware {other} with the server {server}: {name}"
        if foreign.returncode != 0:
            said = foreign.stderr.strip()
            checks(said != "", f"{text}: an error, exit {foreign.returncode}: {said[:160]}")
            return
        checks.same(answer(foreign.stdout, members), right, f"{text}: the same {len(right)} values")


def _download(address: str) -> bytes:
    with urllib.request.urlopen(address, timeout=60) as answer:
        return answer.read()


def answer(text: str, members: tuple[str, ...]) -> list[str]:
    """The values of these members in the output of a client. An output that is no JSON document has none."""
    try:
        return sorted(values(json.loads(text), members))
    except ValueError:
        return []


def values(document: object, members: tuple[str, ...]) -> list[str]:
    if isinstance(document, list):
        return [value for item in document for value in values(item, members)]
    if isinstance(document, dict):
        own = [
            f"{name}={value}"
            for name, value in document.items()
            if name in members and not isinstance(value, (dict, list))
        ]
        return own + [
            value for item in document.values() if isinstance(item, (dict, list)) for value in values(item, members)
        ]
    return []
