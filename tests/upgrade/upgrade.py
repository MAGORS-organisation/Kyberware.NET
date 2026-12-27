#!/usr/bin/env python3
"""Upgrades a running installation of a published release to this version, goes back, and upgrades again. When the old release
has one database role for all services, it then gives each service its own role, and goes back one more time.

Each step is a step of README.md, and the commands are the ones that README.md has: when a procedure changes, this test
plays the new one, or it stops and says which step it does not know. After each move it checks that each stored value is
still there, that short links, apps, keys and webhooks behave as before, that what one release started ends in the next,
and that the release can write into each of its tables.
README.md in this folder says what the tests need when you change a procedure, a setting, a route or the database.

    python3 tests/upgrade/upgrade.py compose --from 1.0.0-a3 --build --restore --cli artifacts/cli
    python3 tests/upgrade/upgrade.py helm    --from 1.0.0-a3 --build
    python3 tests/upgrade/upgrade.py size    --build
    python3 tests/upgrade/upgrade.py plan

compose  Option A of README.md with the tag of the old release: PostgreSQL 19, two edge nodes, one control plane. When
         --from is the new version itself, only its first start, with three database roles. With --restore, it also plays
         "Restore the Database". With --cli <folder>, it compares the CLI clients of both versions.
helm     Option B with the published chart of the old release, in a kind cluster: PostgreSQL 16, two pods of each service.
         When --from is the new version itself, only its first start, as for compose.
size     Each migration since 1.0.0-a1 on 1 million short links and 5 million clicks, with the time that a visitor waits.
plan     The versions for .github/workflows/upgrade.yml, as lines for GITHUB_OUTPUT.

Without --to, the new version is this working tree. Its images must be on this computer: --build makes them. With --to, it is
a published release, and its images come from the registry. You need Linux (WSL 2 is enough) with Docker Engine: the
containers reach the receiver of the webhooks at the address of the Docker network. You also need Python 3.12, bash, git with
the tags of the releases, and openssl, and for `helm` also helm, kubectl and kind.
Nothing leaves the computer except the downloads of the published images, charts and CLI clients. The ports are
127.0.0.1:18088 and 127.0.0.1:18443. --keep leaves the installation running, and the end of the log says how to remove it.
"""

from __future__ import annotations

import argparse
import functools
import json
import os
import re
import shutil
import sys
import tempfile
import threading
import time
import traceback
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from clients import Clients
from data import Checks, Data
from hooks import Receiver
from installation import ONE_ROLE, OWNER, ROOT, CommandFailed, Compose, Helm, Installation, run, tree_version
from readme import ProcedureChanged, Readme
from size import measure

NAME = "kyberware-upgrade-test"
# The longest time without an answer for a visitor, in seconds. README.md says "usually for some seconds" for Compose. In
# Kubernetes, the old pods serve until the new ones are ready.
LONGEST_BREAK = {Compose: 60.0, Helm: 2.0}

# A release whose services cannot use the database of this version, and where CHANGELOG.md says so. Its way back is the backup
# from before the upgrade. The newest release never belongs here: in Kubernetes its pods serve while the migration runs.
ONLY_WITH_THE_BACKUP: dict[str, str] = {}


class Visitor(threading.Thread):
    """Opens a short link again and again during a move. What counts is the time from one answer to the next: a request
    that hangs and then gets its answer is a wait too."""

    def __init__(self, installation: Installation) -> None:
        super().__init__(daemon=True)
        self.visits = 0  # with an answer
        self._on, self._end = installation, threading.Event()
        self._longest, self._last = 0.0, time.monotonic()

    def run(self) -> None:
        while not self._end.wait(0.1):
            if self._on.status("/promo") == 302:
                self.visits += 1
                self._answered()

    def _answered(self) -> None:
        now = time.monotonic()
        self._longest, self._last = max(self._longest, now - self._last), now

    def stop(self) -> float:
        """The longest time between two answers, in seconds."""
        self._end.set()
        self.join()
        self._answered()  # the move is over: a visitor who still has no answer counts until now
        return self._longest


def releases(count: int = 3) -> list[str]:
    """The newest releases of CHANGELOG.md, without this version."""
    found = re.findall(
        r"^## \[([^\]]+)\] - \d{4}-\d{2}-\d{2}", (ROOT / "CHANGELOG.md").read_text(encoding="utf-8"), re.M
    )
    return [release for release in found if release != tree_version()][:count]


def build(version: str) -> None:
    for name in ("edge", "control"):
        print(f"== build kyberware-{name}:{version}", flush=True)
        run(
            [
                "docker",
                "build",
                "-q",
                "-f",
                f"deploy/docker/Dockerfile.{name}",
                "-t",
                f"ghcr.io/{OWNER}/kyberware-{name}:{version}",
                ".",
            ],
            cwd=ROOT,
            timeout=1800,
        )


def upgrade(options: argparse.Namespace, installation: Installation, checks: Checks, receiver: Receiver) -> None:
    readme, old, new = Readme(ROOT / "README.md"), options.old, options.new
    phase = functools.partial(_phase, checks)

    phase(f"install {old}")
    started = time.time()
    if isinstance(installation, Helm):
        if new == tree_version():
            installation.package_tree(new)
        installation.prepare()
    installation.install(old)
    data = Data(installation, receiver, checks)
    data.seed(old)
    clients = Clients(options.cli, data) if options.cli else None

    if old == new:
        # The first start of the new version: its procedure in README.md, the seed data in its own API, and each check once.
        data.prepare_move()
        first = data.tables, data.before
        data.after_move(started)
        checks.group(data.logs)
    by_backup = old in ONLY_WITH_THE_BACKUP
    up, back = (old, new, installation.upgrade), (new, old, installation.go_back)
    moves = [] if old == new else [up] if by_backup else [up, back, up]
    if old in ONE_ROLE and new not in ONE_ROLE:
        # After the upgrade, the operator can give each service a database role of its own, and can still go back.
        moves += [(new, new, installation.give_roles), *([] if by_backup else [back])]
    for number, (before, after, move) in enumerate(moves):
        roles = " with three database roles" if installation.own_roles else ""
        phase(f"{before}{roles} -> {after}" if before != after else f"{after}: from one database role to three")
        data.prepare_move()
        started, visitor = time.time(), Visitor(installation)
        visitor.start()
        try:
            move(readme, after)
        finally:
            away = visitor.stop()
        checks(
            away <= LONGEST_BREAK[type(installation)],
            f"a visitor waits {away:.1f} s for an answer at most",
            f"longer than {LONGEST_BREAK[type(installation)]:.0f} s",
        )
        data.after_move(started, visitor.visits)
        if clients and before != after:
            checks.group(functools.partial(clients.compare, checks, after, before))
        elif not clients:
            print("   --    the CLI clients of both versions: not compared without --cli", flush=True)
        checks.group(data.logs)
        if number == 0 and new == tree_version():
            checks.group(functools.partial(installation.refuse_old_names, readme, checks))
        if number == 0 and isinstance(installation, Compose):
            first = data.tables, data.before
            installation.keep_backup()

    if isinstance(installation, Compose):
        phase(f"restore the backup of {old}")
        if options.restore or by_backup:
            if old == new:  # no upgrade made a backup
                installation.back_up(readme)
                installation.keep_backup()
            started = time.time()
            installation.restore(readme, old)
            data.after_restore(started, *first)
        else:
            print("   --    the restore of the backup: not played without --restore", flush=True)

    phase("the test itself")
    checks.group(data.the_comparison_finds_a_loss)


def _phase(checks: Checks, name: str) -> None:
    checks.phase = name
    print(f"== {name}  [{time.strftime('%H:%M:%S')}]", flush=True)


def escaped(text: str, *, of_a_property: bool = False) -> str:
    """The escapes of the workflow commands of GitHub: a message ends at a line break, and a property also at a comma."""
    for sign in "%\r\n" + (":," if of_a_property else ""):
        text = text.replace(sign, f"%{ord(sign):02X}")
    return text


def report(options: argparse.Namespace, checks: Checks, problem: str | None, lines: list[str]) -> int:
    """The end of the log, the summary of the job, and one annotation for each failure."""
    if not checks.results and problem is None:
        problem = "the test made no check"
    failed = [*checks.failed, *([(checks.phase, problem)] if problem else [])]
    title = f"{options.way} {options.old} -> {options.new}" if options.old else f"{options.way} {options.new}"
    print(f"== {title}: {len(checks.results)} checks, {len(failed)} failed", flush=True)
    for phase, text in failed:
        print(f"FAIL  [{phase}] {text}")
    if os.environ.get("GITHUB_ACTIONS") == "true":
        for phase, text in failed[:10]:
            name = escaped(f"Upgrade test, {title}, {phase}", of_a_property=True)
            print(f"::error title={name}::{escaped(text[:3000])}")
    if options.summary:
        with options.summary.open("a", encoding="utf-8") as file:
            file.write(
                f"### {title}: {'failed' if failed else 'passed'}\n\n{len(checks.results)} checks, {len(failed)} failed.\n\n"
            )
            for phase, text in failed:
                file.write(f"- **{phase}:** {text.splitlines()[0][:500]}\n")
            file.write("\n".join(["", *lines, ""]))
    return 1 if failed else 0


def parse(arguments: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("way", choices=["compose", "helm", "size", "plan"])
    parser.add_argument("--from", dest="old", default="", help="a published release, the newest one by default")
    parser.add_argument("--to", dest="new", default="", help="a published release, this working tree by default")
    parser.add_argument("--build", action="store_true", help="first build both images from this working tree")
    parser.add_argument(
        "--restore",
        action="store_true",
        help="compose: at the end, also restore the backup from before the first upgrade, or the one of the first start",
    )
    parser.add_argument(
        "--cli",
        type=Path,
        help="compose: compare the CLI clients of both versions; a folder with the archive of the new one",
    )
    parser.add_argument("--links", type=int, default=1_000_000)
    parser.add_argument("--clicks", type=int, default=5_000_000)
    parser.add_argument("--work", type=Path, help="a folder that does not exist yet")
    parser.add_argument("--summary", type=Path)
    parser.add_argument("--keep", action="store_true")
    options = parser.parse_args(arguments)
    # The tag of a release can have build metadata (v1.0.0+5). Its images, its files and its CLI client do not have it.
    options.new = options.new.partition("+")[0]
    # --to names a published release, so its images are in the registry. Without it, they are only on this computer. The version
    # does not say this: on the pull request of a release, the working tree already has the one that nobody has published yet.
    published = options.new != "" and not options.build and not options.new.endswith("-dev")  # a -dev version never is
    options.new = options.new or tree_version()
    options.built = "" if published else options.new
    if options.build and options.new != tree_version():
        parser.error(f"--build makes the images of this working tree ({tree_version()}), not of {options.new}")
    options.old = (options.old or releases(1)[0]) if options.way in ("compose", "helm") else ""
    return options


def main() -> int:
    options = parse()
    if options.way == "plan":
        known = releases()
        print(f"version={options.new}\nreleases={json.dumps([*known, options.new])}\nnewest={known[0]}")
        return 0
    if options.build:
        build(options.new)
    work = (options.work or Path(tempfile.mkdtemp(prefix="kyberware-upgrade-"))).resolve()
    work.mkdir(parents=True, exist_ok=True)
    installation: Installation = (
        Helm(work, cluster=NAME, https_port=18443)
        if options.way == "helm"
        else Compose(work, project=NAME, http_port=18088, https_port=18443, subnet="172.28.44.0/24")
    )
    installation.built = options.built
    checks, receiver, problem, lines = Checks(), Receiver(), None, []
    try:
        if options.way == "size":
            _phase(checks, "size")
            installation.prepare_tree(options.new)
            lines = measure(installation, checks, options.links, options.clicks)
            print("\n".join(lines))
        else:
            upgrade(options, installation, checks, receiver)
    except (CommandFailed, ProcedureChanged) as error:
        problem = str(error)
    except Exception as error:  # a defect of the test itself: the trace says where
        problem = f"{type(error).__name__}: {error}\n{traceback.format_exc()}"
    finally:
        receiver.close()
        installation.stop_following()
        bad = problem is not None or bool(checks.failed)
        if bad:
            try:
                installation.keep_logs()
            except Exception as error:  # the first failure counts, not this one
                print(f"The report is not complete: {error}")
            print(f"The report is in {work / 'report'}")
        if options.keep:
            print(f"The installation still runs. Remove it with: {installation.removal}")
        else:
            try:
                installation.remove()
            except CommandFailed as error:  # the result of the checks counts, not this one
                print(f"Something is left. Remove it with: {installation.removal}\n{error}")
            if options.work is None and not bad:
                shutil.rmtree(work, ignore_errors=True)
    return report(options, checks, problem, lines)


if __name__ == "__main__":
    sys.exit(main())
