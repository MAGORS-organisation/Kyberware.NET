#!/usr/bin/env python3
"""Tests of the upgrade test that need no Docker: the procedures of README.md, the reader of them, and the visitor.

A pull request that changes a procedure of README.md fails here when the upgrade test does not play the new one.
"""

from __future__ import annotations

import base64
import contextlib
import functools
import hashlib
import hmac
import json
import os
import platform
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
import time
import unittest
from pathlib import Path
from unittest import mock

sys.path.insert(0, str(Path(__file__).resolve().parent))

import installation
import rows
import size
import upgrade
from clients import Clients
from data import NO_LEAK, Checks, Data, app_or_store, known_part
from hooks import Delivery, signature_problem
from readme import ProcedureChanged, Readme, play

README = installation.ROOT / "README.md"


def readme_with(text: str) -> Readme:
    with tempfile.TemporaryDirectory() as folder:
        path = Path(folder) / "README.md"
        path.write_text(text, encoding="utf-8")
        return Readme(path)


class ReaderTests(unittest.TestCase):
    TEXT = """# A

### First

> **CAUTION:** Read this.

1. Run `docker compose pull`.
   - A note with `docker compose config`.
2. Run the command:
   ```sh
   helm upgrade a \\
     --wait
   ```
   Text after it with `kubectl get pods`.

To stop it, run `docker compose down`.

**Helm:**

1. Run `helm history a`.

### Second

1. Do the command of a different procedure (step 2 of [First](#first)):
   ```sql
   CREATE ROLE a;
   ```
"""

    def test_a_step_has_its_notes_and_commands(self) -> None:
        steps = readme_with(self.TEXT).steps("First")
        self.assertEqual([step.number for step in steps], [1, 2])
        self.assertEqual(steps[0].commands, ["docker compose pull", "docker compose config"])
        self.assertEqual(steps[1].commands, ["helm upgrade a \\\n  --wait", "kubectl get pods"])

    def test_a_step_has_one_block_of_a_language(self) -> None:
        step = readme_with(self.TEXT).steps("Second")[0]
        self.assertEqual((step.block("sql"), step.commands), ("CREATE ROLE a;", []))
        with self.assertRaisesRegex(ProcedureChanged, "expected one block of yaml, found 0"):
            step.block("yaml")

    def test_a_step_can_name_a_step_of_another_procedure(self) -> None:
        text = readme_with(self.TEXT)
        named = text.step_named_in(text.steps("Second")[0], "First")
        self.assertEqual((named.procedure, named.number), ("First", 2))
        for changed in (self.TEXT.replace("step 2 of", "step 3 of"), self.TEXT.replace("step 2 of", "the end of")):
            with self.subTest(changed=changed[-120:]), self.assertRaisesRegex(ProcedureChanged, "names no step"):
                readme_with(changed).step_named_in(readme_with(changed).steps("Second")[0], "First")

    def test_a_part_ends_before_the_next_heading(self) -> None:
        self.assertEqual(
            [step.commands for step in readme_with(self.TEXT).steps("First", "Helm")], [["helm history a"]]
        )

    def test_a_missing_section_or_part_is_an_error(self) -> None:
        for arguments in (("Third",), ("First", "Docker Compose")):
            with self.subTest(arguments=arguments), self.assertRaises(ProcedureChanged):
                readme_with(self.TEXT).steps(*arguments)

    def test_a_new_step_stops_before_the_first_action(self) -> None:
        done: list[int] = []
        steps = readme_with(self.TEXT).steps("First")
        with self.assertRaisesRegex(ProcedureChanged, "has 2 steps, the upgrade test plays 1"):
            play(steps, [("Run `docker compose pull`", lambda step: done.append(step.number))])
        self.assertEqual(done, [])

    def test_a_step_with_other_words_stops_before_the_first_action(self) -> None:
        done: list[int] = []
        action = lambda step: done.append(step.number)
        with self.assertRaisesRegex(ProcedureChanged, "step 2 starts with"):
            play(
                readme_with(self.TEXT).steps("First"),
                [("Run `docker compose pull`", action), ("Start the stack", action)],
            )
        self.assertEqual(done, [])


class AnswerTests(unittest.TestCase):
    def test_a_new_member_of_an_answer_is_no_difference(self) -> None:
        before = {"id": 1, "og": {"title": "x"}}
        self.assertEqual(known_part({"id": 1, "og": {"title": "x", "new": 2}, "more": 3}, before), before)

    def test_a_failure_shows_only_the_members_that_are_different(self) -> None:
        checks = Checks()
        with mock.patch("data.print", create=True):
            checks.same({"/apps": 500, "/links": 200}, {"/apps": 200, "/links": 200}, "routes")
            checks.same({"/links": 200}, {"/links": 200}, "routes")
        self.assertEqual(checks.failed, [("", "routes: was {'/apps': 200}, is {'/apps': 500}")])

    def test_a_changed_or_a_missing_member_is_a_difference(self) -> None:
        before = {"id": 1, "og": {"title": "x"}}
        for now in ({"id": 1, "og": {"title": "y"}}, {"id": 1}):
            with self.subTest(now=now):
                self.assertNotEqual(known_part(now, before), before)

    def test_a_group_that_ends_early_is_a_failure_and_the_next_one_runs(self) -> None:
        checks = Checks()

        def broken() -> None:
            {}["items"]

        with mock.patch("data.print", create=True):
            checks.group(broken, lambda: checks(True, "the next one"))
        self.assertRegex(checks.failed[0][1], r"^broken: KeyError: 'items' \(test_upgrade\.py, line \d+\)$")
        self.assertEqual(checks.results[1], ("", True, "the next one"))


class LogTests(unittest.TestCase):
    def test_an_error_has_its_category_and_its_text(self) -> None:
        log = "info: A[1]\n      Started\nfail: B[2]\n      It broke\n      at C()\nwarn: A[3]\n      Slow\n"
        self.assertEqual(installation.errors_in(log), ["fail: B[2] It broke"])

    def test_a_process_that_ends_with_an_exception_is_an_error(self) -> None:
        """.NET writes this line without a level, and Docker or Kubernetes starts the service again."""
        start = "info: A[1]\n      Started\n"
        log = f"{start}Unhandled exception. System.IO.IOException: Full\n   at C()\n{start}"
        self.assertEqual(installation.errors_in(log), ["Unhandled exception. System.IO.IOException: Full at C()"])

    def test_a_log_that_nobody_can_read_is_no_success(self) -> None:
        for log in ("", '{"LogLevel":"Error","Message":"It broke"}\n'):
            with self.subTest(log=log), self.assertRaises(installation.CommandFailed):
                installation.errors_in(log)

    def test_the_report_has_no_secret(self) -> None:
        with tempfile.TemporaryDirectory() as folder, mock.patch("installation._hidden", {"s3cret"}):
            installation.Installation(Path(folder), 1).save("a.log", "Password=s3cret;")
            self.assertEqual((Path(folder) / "report/a.log").read_text(encoding="utf-8"), "Password=***;")


class ServerLogTests(unittest.TestCase):
    def failed(self, *lines: str) -> list[str]:
        """The failures of the last check of a move, when PostgreSQL has these lines in its log."""
        logs = {"postgres": "\n".join([*lines, "LOG:  upgrade test, move 1"])}
        on = mock.Mock(migrated=False, restarts=lambda: [], logs=lambda service, _: logs.get(service, "info: A[1]\n"))
        checks = Checks()
        found = Data(on, mock.Mock(), checks)
        found.run, found.started = 1, 0.0
        with mock.patch("data.print", create=True):
            found.logs()
        self.assertEqual(len(checks.results), 4)
        return [text for _, text in checks.failed]

    def test_a_start_and_a_lost_connection_are_no_error(self) -> None:
        self.assertEqual(
            self.failed("FATAL:  the database system is starting up", "FATAL:  connection to client lost"), []
        )

    def test_a_server_process_that_crashes_is_an_error(self) -> None:
        crash = "LOG:  client backend (PID 96) was terminated by signal 9: Killed"
        after = "FATAL:  the database system is in recovery mode"
        for line in (crash, after):
            with self.subTest(line=line):
                self.assertIn(line, self.failed(line)[0])


@unittest.skipIf(shutil.which("openssl") is None, "needs openssl")
class SignatureTests(unittest.TestCase):
    """A check of a signature that accepts each one would never fail."""

    def setUp(self) -> None:
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.folder = Path(folder.name)
        self.secret = base64.b64encode(b"s" * 32).decode()
        self.openssl("genpkey", "-algorithm", "ed25519", "-out", "key.pem")
        self.openssl("pkey", "-in", "key.pem", "-pubout", "-outform", "DER", "-out", "public.der")
        public = (self.folder / "public.der").read_bytes()[-32:]
        self.key_set = {"keys": [{"kid": "k1", "x": base64.urlsafe_b64encode(public).decode().rstrip("=")}]}

    def openssl(self, *arguments: str) -> None:
        subprocess.run(["openssl", *arguments], cwd=self.folder, check=True, capture_output=True)

    def delivery(self, body: bytes = b"{}", kid: str = "k1", recipient: str = "w1.") -> Delivery:
        signed = b"1700000000." + body
        (self.folder / "message").write_bytes(b"1700000000." + recipient.encode() + body)
        self.openssl("pkeyutl", "-sign", "-inkey", "key.pem", "-rawin", "-in", "message", "-out", "signature")
        v1 = base64.b64encode(hmac.new(b"s" * 32, signed, hashlib.sha256).digest()).decode()
        v2 = base64.b64encode((self.folder / "signature").read_bytes()).decode()
        return Delivery("/", {"kyberware-signature": f"t=1700000000,v1={v1},v2={v2},kid={kid}"}, body, 0)

    def problem(self, delivery: Delivery, release: str = "1.0.0-b1", secret: str = "") -> str:
        return signature_problem(delivery, release, "w1", secret or self.secret, self.key_set) or ""

    def test_both_signatures_are_correct(self) -> None:
        self.assertEqual(self.problem(self.delivery()), "")

    def test_v2_has_the_form_of_its_release(self) -> None:
        old, new, foreign = self.delivery(recipient=""), self.delivery(), self.delivery(recipient="w2.")
        self.assertEqual(self.problem(old, "1.0.0-a3"), "")
        for delivery, release in ((new, "1.0.0-a3"), (old, "1.0.0-b1"), (foreign, "1.0.0-b1"), (old, "1.0.0")):
            with self.subTest(release=release):
                self.assertIn("v2 does not fit", self.problem(delivery, release))

    def test_each_wrong_part_is_a_problem(self) -> None:
        other = base64.b64encode(b"o" * 32).decode()
        changed, unsigned = self.delivery(), self.delivery()
        header = changed.headers["kyberware-signature"]
        v2 = header.split("v2=")[1].split(",")[0]
        changed.headers["kyberware-signature"] = header.replace(v2, base64.b64encode(b"x" * 64).decode())
        unsigned.headers["kyberware-signature"] = "t=1700000000"
        for delivery, secret, problem in (
            (self.delivery(), other, "v1 does not fit"),
            (changed, self.secret, "v2 does not fit"),
            (self.delivery(kid="k2"), self.secret, "does not have the key k2"),
            (unsigned, self.secret, "has only"),
        ):
            with self.subTest(problem=problem):
                self.assertIn(problem, self.problem(delivery, secret=secret))


@unittest.skipIf(os.name == "nt", "the CLI client of this test is a shell script")
class ClientTests(unittest.TestCase):
    def client(self, script: str) -> Clients:
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        program = Path(folder.name) / "kyberware-1.0.0"
        program.write_text(f"#!/bin/sh\n{script}\n", encoding="utf-8")
        program.chmod(0o755)
        return Clients(Path(folder.name), mock.Mock(on=mock.Mock(port=1, work=program.parent), keys={"owner": "k"}))

    def compare(self, script: str, seconds: float = 60, name: str = "it", before: tuple[str, ...] = ()) -> Checks:
        checks, clients = Checks(), self.client(script)
        clients._data.before = {"short links in the list": [f"{number} {slug}" for number, slug in enumerate(before)]}
        reads = {name: (["links", "list"], ("slug",))}
        with mock.patch("clients.SECONDS", seconds), mock.patch("clients.READS", reads):
            with mock.patch("data.print", create=True):
                clients.compare(checks, "1.0.0", "1.0.0")
        return checks

    def test_a_new_archive_replaces_the_program_of_an_earlier_run(self) -> None:
        clients = self.client("echo old")
        folder = clients.program("1.0.0").parent
        name = f"kyberware-cli-1.0.0-linux-{'arm64' if platform.machine() == 'aarch64' else 'x64'}"
        (folder / "kyberware").write_text("echo new", encoding="utf-8")
        with tarfile.open(folder / f"{name}.tar.gz", "w:gz") as tar:
            tar.add(folder / "kyberware", f"{name}/kyberware")
        os.utime(folder / f"{name}.tar.gz", (time.time() + 60, time.time() + 60))
        self.assertEqual(clients.program("1.0.0").read_text(encoding="utf-8"), "echo new")

    def test_a_missing_archive_of_the_working_tree_says_what_to_do(self) -> None:
        """Also without -dev in the version: nobody can download the client of a release before its release."""
        clients = self.client("echo old")
        clients._data.on.built = "2.0.0"
        with mock.patch("clients._download", side_effect=AssertionError("a download")):
            with self.assertRaisesRegex(installation.CommandFailed, r"kyberware-cli-2\.0\.0-linux-\w+\.tar\.gz is missing"):
                clients.program("2.0.0")

    def test_a_command_that_hangs_is_one_failure_with_its_message(self) -> None:
        checks = self.compare("echo '[]'; echo 'Retrying in 30 s' >&2; exec sleep 60", seconds=2)
        self.assertEqual(len(checks.results), 1)
        self.assertIn(
            "kyberware 1.0.0 links list did not end after 2 s. It printed 2 characters, and it says: Retrying in 30 s",
            checks.failed[0][1],
        )

    def test_a_client_does_not_listen_for_changes_of_the_network(self) -> None:
        """With HTTP/3, a client can hang at its end when a container starts at this moment (issue #69)."""
        clients = self.client('echo "$DOTNET_SYSTEM_NET_HTTP_SOCKETSHTTPHANDLER_HTTP3SUPPORT"')
        self.assertEqual(clients._run("1.0.0", ["links", "list"]).stdout, "false\n")

    def test_the_same_values_are_good(self) -> None:
        checks = self.compare("""echo '{"items": [{"slug": "a", "new": 1}, {"slug": "b"}]}'""")
        self.assertEqual((len(checks.results), checks.failed), (2, []))

    def test_two_answers_without_a_value_are_a_failure(self) -> None:
        checks = self.compare("""echo '{"items": [{"name": "a"}]}'""")
        self.assertEqual(len(checks.failed), 1)
        self.assertIn("kyberware 1.0.0: it: 0 values: the answer has none of the members slug", checks.failed[0][1])

    # The second call is the one of the other client.
    SECOND = 'test -e "$KYBERWARE_CONFIG_DIR" && second=1; mkdir -p "$KYBERWARE_CONFIG_DIR"\n'
    REFUSED = SECOND + "if test $second; then echo 'too old' >&2; exit 5; fi; "

    def test_a_refused_client_does_not_hide_a_wrong_answer_of_the_own_one(self) -> None:
        """Since 1.0.0-b1, the server refuses each older client. So only the answer of its own client shows that a client works."""
        for answer in ("""echo '{"items": []}'""", "true", "echo '<html>502</html>'"):
            with self.subTest(answer=answer):
                self.assertEqual(len(self.compare(self.REFUSED + answer).failed), 1)

    def test_the_list_of_the_own_client_has_each_known_short_link(self) -> None:
        """README.md verifies an upgrade with this list. When a client reads only one page, its answer looks good too."""
        script = self.REFUSED + """echo '{"items": [{"slug": "a"}, {"slug": "new"}]}'"""
        self.assertEqual(self.compare(script, name="all short links", before=("a",)).failed, [])
        failed = self.compare(script, name="all short links", before=("a", "b")).failed
        self.assertEqual(failed, [("", "kyberware 1.0.0: all short links: 2 values: the answer does not have ['slug=b']")])

    def test_different_values_are_a_failure(self) -> None:
        checks = self.compare(
            self.SECOND + """test $second && more=', {"slug": "b"}'; echo '{"items": [{"slug": "a"}'"$more"']}'"""
        )
        self.assertIn("is ['slug=a', 'slug=b']", checks.failed[0][1])

    def test_a_client_that_ends_with_a_reason_is_good_and_one_without_a_reason_is_not(self) -> None:
        answer = """echo '{"items": [{"slug": "a"}]}'"""
        self.assertEqual(
            self.compare(self.REFUSED + answer).results,
            [
                ("", True, "kyberware 1.0.0: it: 1 values"),
                ("", True, "kyberware 1.0.0 with the server 1.0.0: it: an error, exit 5: too old"),
            ],
        )
        self.assertEqual(len(self.compare(self.SECOND + "if test $second; then exit 1; fi; " + answer).failed), 1)


class DataTests(unittest.TestCase):
    def test_a_move_ends_with_the_same_questions_to_the_database(self) -> None:
        """A move does not empty Valkey, so a new edge node first answers with the entries of the release before."""
        done: list[str] = []
        note = lambda text, answer=None: lambda *source: done.append(text + "".join(map(str, source))) or answer
        on = mock.Mock(
            restarts=note("look for restarts", []),
            empty_the_caches=note("empty the caches"),
            start_of_valkey=note("look at Valkey", ""),
        )
        found = Data(on, mock.Mock(), Checks())
        for name in """stored_values same_answers settings_of_the_operator database_roles _tokens_in_flight _login_hint
                _consent_form_in_flight _request_in_flight _deliveries_in_flight _new_data _consent_modes _write_each_table
                _each_event_once""".split():
            setattr(found, name, note(name))
        with mock.patch("data.print", create=True):
            found.after_move(0.0)
        # The number of the restarts is 0 again after a restart by the test, so the test looks at it before.
        self.assertEqual(
            done[-7:],
            [
                "look for restarts",
                "empty the caches",
                "same_answers, from the database",
                "_login_hint2, from the database",
                "_consent_modes, from the database",
                "_write_each_table",  # it ends entries that the comparisons need
                "_each_event_once",
            ],
        )
        self.assertEqual(done[:3], ["look at Valkey", "stored_values", "same_answers"])

    def test_a_restored_installation_also_writes_and_shows_its_logs(self) -> None:
        """For example, the edge nodes can have no right to store a click on a new server, and all short links work."""
        done: list[str] = []
        found = Data(mock.Mock(), mock.Mock(), Checks())
        for name in """settings_of_the_operator database_roles stored_values same_answers _new_data _consent_modes
                _write_each_table logs""".split():
            setattr(found, name, lambda name=name: done.append(name))
        found.run, found.made = 3, ["an app of the third move"]
        found.after_restore(1.0, {"links": {}}, {"answer": 1})
        self.assertEqual(done[:2], ["settings_of_the_operator", "database_roles"])
        self.assertEqual(done[-4:], ["_new_data", "_consent_modes", "_write_each_table", "logs"])
        self.assertEqual((found.run, found.made, found.tables, found.before), (4, [], {"links": {}}, {"answer": 1}))

    def test_the_consent_mode_of_a_tenant_counts_without_an_override(self) -> None:
        for mode, wrong in (("aggregate_only|f|f", ["silent"]), ("full|f|f", ["silent", "counted", "other tenant"])):
            checks, clicks = Checks(), iter(range(100))
            sql = lambda query, mode=mode: str(next(clicks)) if query.startswith("select count") else mode
            found = Data(mock.Mock(sql=sql), mock.Mock(), checks)
            found.links = {name: {"id": 1, "slug": "x", "host": name} for name in ("silent", "counted", "other tenant")}
            with self.subTest(mode=mode), mock.patch("data.print", create=True):
                found._consent_modes()
                self.assertEqual(len(checks.results), 3)
                self.assertEqual([text.split("domain ")[1].split(" counts")[0] for _, text in checks.failed], wrong)

    def test_the_log_says_when_the_entries_of_valkey_are_gone(self) -> None:
        """A changed service `valkey` in the Compose file gets a new container, and then nobody reads the old entries."""
        answers = {"INFO server": "# Server\r\nvalkey_version:8.1.4\r\nrun_id:a1\r\n"}
        on = installation.Compose(Path(), project="t", http_port=1, https_port=2, subnet="10.0.0.0/24")
        on._valkey = lambda command: answers[command]  # type: ignore[method-assign]
        found = Data(on, mock.Mock(), Checks())
        found.valkey = on.start_of_valkey()
        for run, count in (("a1", 0), ("b2", 1)):
            answers["INFO server"] = answers["INFO server"].replace("a1", run)
            with self.subTest(run=run), mock.patch("data.print", create=True) as said:
                found._entries_of_valkey()
                self.assertEqual(said.call_count, count)
        self.assertIn("this move started Valkey again", said.call_args.args[0])

    def test_a_lost_short_link_is_a_failure_when_a_new_one_takes_its_place(self) -> None:
        checks = Checks()
        found = Data(mock.Mock(), mock.Mock(), checks)
        name = "short links in the list"
        found.before, found._read = {name: ["1", "2"]}, lambda: {name: ["2", "3"]}  # type: ignore[method-assign]
        with mock.patch("data.print", create=True):
            found.same_answers()
        self.assertEqual(checks.failed, [("", f"{name}: all 2 are still there: missing ['1']")])

    def test_an_entry_that_is_two_times_in_a_list_is_an_error(self) -> None:
        pages = [{"items": [{"id": "1"}, {"id": "2"}], "next_cursor": "x"}, {"items": [{"id": "2"}]}]
        found = Data(mock.Mock(), mock.Mock(), Checks())
        found.api = lambda *_, **__: mock.Mock(status=200, json=pages.pop(0))  # type: ignore[method-assign]
        with self.assertRaisesRegex(AssertionError, "two times"):
            found._entries("/api/v1/links", "slug")

    def lists(self, *hidden: str, all_tenants: bool = False, failing: str = "none") -> dict[str, object]:
        """What the test reads from an API with one app of the first tenant and one domain of each tenant."""
        found = Data(mock.Mock(release="1.0.0"), mock.Mock(), Checks())
        found.links = {"edited": {"id": "7"}}
        stored = {"apps": [("owner", "a1")], "domains": [("owner", "d1"), ("other tenant", "d2")]}

        def api(_: str, path: str, *, key: str, expect: tuple) -> mock.Mock:
            kind = path.partition("?")[0].split("/")[-1]
            items = [
                {"id": entry, "host": f"{entry}.example.com", "bundle_id": entry}
                for owner, entry in stored.get(kind, [])
                if (owner == key or all_tenants) and entry not in hidden
            ]
            # Before 1.0.0-b1, the list of the webhooks had no pages.
            return mock.Mock(status=500 if kind == failing else 200, json=items if kind == "webhooks" else {"items": items})

        found._templates, found.api = lambda _: "/templates", api  # type: ignore[method-assign]
        return found._lists()

    def test_a_list_that_hides_an_old_entry_is_a_failure(self) -> None:
        """Its status is 200, and the row is still in the database."""
        checks = Checks()
        found = Data(mock.Mock(), mock.Mock(), checks)
        found.before, found._read = self.lists(), lambda: self.lists("d1")  # type: ignore[method-assign]
        with mock.patch("data.print", create=True):
            found.same_answers()
        said = "domains in the list: all 1 are still there: missing ['d1 d1.example.com']"
        self.assertEqual(checks.failed, [("", said)])

    def test_a_list_without_the_filter_of_the_tenant_is_a_failure(self) -> None:
        self.assertEqual(self.lists()[NO_LEAK], [])
        self.assertEqual(
            self.lists(all_tenants=True)[NO_LEAK],
            ["apps: a1 a1", "domains: d1 d1.example.com", "domains: d2 d2.example.com"],
        )

    def test_a_list_that_fails_does_not_end_the_comparison_of_the_others(self) -> None:
        found = self.lists(failing="apps")
        self.assertEqual([name for name, status in found["status of the lists"].items() if status != 200], ["apps"])
        self.assertEqual(found["domains in the list"], ["d1 d1.example.com"])

    def test_a_run_that_passes_midnight_asks_for_the_same_days(self) -> None:
        asked: list[str] = []
        with mock.patch("data.time.time", lambda: 1_798_415_990):  # ten seconds before the end of the day
            found = Data(mock.Mock(), mock.Mock(), Checks())
        found.api = lambda _, path, **__: (  # type: ignore[method-assign]
            asked.append(path) or mock.Mock(status=200, json={"points": [{"clicks": 2}, {"clicks": 1}]})
        )
        for now in (1_798_415_990, 1_798_416_010):
            with mock.patch("data.time.time", lambda now=now: now):
                self.assertEqual(found._old_clicks("hour", 30, 10), 3)
        self.assertEqual(asked[0], asked[1])
        self.assertIn("?from=2026-11-27T00:00:00Z&to=2026-12-17T00:00:00Z&grain=hour", asked[0])

    def test_the_words_of_the_operator_are_a_part_of_a_preview(self) -> None:
        page = '<meta property="og:title" content="{}"><meta content="Popis"><meta content="https://example.com/a.png">'
        found = [
            Data._essence(installation.Answer(200, {}, page.format(title).encode())) for title in ("Jar", "Open the app")
        ]
        self.assertEqual(found[0], [200, "", ["https://example.com/a.png"], ["Jar", "Popis"]])
        self.assertEqual(found[1][3], ["Popis"])

    def test_a_rule_of_the_cli_client_has_no_path(self) -> None:
        """The path of the short link counts then, and an entry of Valkey can lose it."""
        self.assertEqual([rule["then"].get("deeplink_path") for rule in app_or_store()], [None] * 3)
        self.assertEqual([rule["then"].get("deeplink_path") for rule in app_or_store("/x")], ["/x", "/x", None])

    def test_a_click_that_an_edge_node_loses_is_a_failure(self) -> None:
        for stored, count in ((7, 0), (6, 1)):
            checks = Checks()
            found = Data(mock.Mock(sql=lambda _, stored=stored: str(stored)), mock.Mock(), checks)
            found.started = 0.0
            with self.subTest(stored=stored), mock.patch("data.print", create=True):
                with mock.patch("installation.time.monotonic", side_effect=[0, 21]):
                    checks.group(functools.partial(found._clicks_of_the_visitor, 7))
                self.assertEqual((len(checks.results), len(checks.failed)), (1, count))

    def test_an_event_that_arrives_two_times_is_a_failure(self) -> None:
        def arrive(*events: tuple[str, str]) -> list[str]:
            checks, body = Checks(), lambda event: json.dumps({"id": event, "data": {}}).encode()
            receiver = mock.Mock(deliveries=[Delivery(path, {}, body(event), 0) for path, event in events])
            with mock.patch("data.print", create=True):
                Data(mock.Mock(), receiver, checks)._each_event_once()
            return [text for _, text in checks.failed]

        # The deliveries to /refused are sent again on purpose.
        self.assertEqual(arrive(("/accepted", "1"), ("/accepted", "2"), ("/refused", "1"), ("/refused", "1")), [])
        said = "the receiver gets each of 2 events one time: again: ['1']"
        self.assertEqual(arrive(("/accepted", "1"), ("/accepted", "2"), ("/accepted", "1")), [said])

    def entries(self, broken: str = "none", silent: tuple[str, ...] = ()) -> tuple[list[list[str]], list[str], set[str]]:
        """The calls of two moves, their failures, and the tables that need a new row. The route `broken` answers 500."""
        checks, calls, asked = Checks(), [], []

        def api(method: str, path: str, body: object = None, *, key: str, expect: tuple) -> mock.Mock:
            calls[-1].append(f"{method} {path}")
            status = 500 if calls[-1][-1] == broken else 200
            return mock.Mock(status=status, text="no", json={"id": path.split("/")[-1], "secret": "s"})

        found = Data(mock.Mock(release="1.0.0"), mock.Mock(), checks)
        found.links = {name: {"domain_id": name} for name in ("silent", "custom")}
        found.hooks = {"accepted": {"url": "http://receiver/accepted"}}
        found.api, found.click, found.visit = api, lambda: "c", lambda *_: None  # type: ignore[method-assign]
        found._templates = lambda _: "/templates"  # type: ignore[method-assign]
        tables = {"apps": {}, "signing_keys": {}}
        with (
            mock.patch("data.print", create=True),
            mock.patch("installation._hidden", set()),
            mock.patch("rows.tables", lambda _: tables),
            mock.patch("rows.without_new_rows", lambda _, names: asked.append(names) or list(silent)),
        ):
            for found.run in (1, 2):
                calls.append([])
                found._write_each_table()
                tables["new"] = {}  # a table of a later version, which this release does not know
        self.assertEqual(asked[0], asked[1])
        return calls, [text for _, text in checks.failed], asked[0]

    def test_a_release_ends_the_entries_of_the_one_before(self) -> None:
        (first, second), failed, tables = self.entries()
        self.assertEqual((failed, tables), ([], {"apps"}))
        self.assertEqual({call.split()[0] for call in first}, {"POST"})
        changed = ["/api/v1/apps/apps", "/api/v1/domains/domains", "/templates/templates", "/api/v1/tenants/tenants"]
        ended = [*changed, "/api/v1/api-keys/api-keys", "/api/v1/webhooks/webhooks"]
        self.assertEqual([call.split()[1] for call in second if call.startswith("PATCH")], changed)
        self.assertEqual([call.split()[1] for call in second if call.startswith("DELETE")], ended)
        self.assertEqual(second[-len(first) :], first)

    def test_a_table_that_the_old_release_cannot_write_to_is_a_failure(self) -> None:
        """For example, a migration adds a column that needs a value, and only the new release fills it."""
        _, failed, _ = self.entries(broken="POST /v1/events", silent=("sdk_events",))
        self.assertEqual(len(failed), 4)
        self.assertTrue(failed[0].endswith("and makes its own: POST /v1/events answers 500: no"))
        self.assertTrue(failed[1].endswith("has a new row from the release: sdk_events"))


class RowTests(unittest.TestCase):
    """The comparison of the stored values, with a database that only says which tables and columns it has."""

    def table(self, name: str, *columns: str, required: tuple[str, ...] = ("id",)) -> dict:
        return {"name": name, "columns": ["id", *columns], "key": ["id"], "required": list(required)}

    def compare(self, before: dict, now: dict) -> tuple[list[str], str]:
        """The differences, and the queries for the values."""
        asked: list[str] = []

        def sql(query: str) -> str:
            asked.append(query)
            return json.dumps([now]) if "json_agg(t ORDER" in query else "[]"

        return [str(difference) for difference in rows.compare(sql, {before["name"]: before})], asked[-1]

    def test_a_new_column_that_needs_a_value_is_a_difference(self) -> None:
        """The release before does not know this column. After the way back, it cannot store a row anymore."""
        before = self.table("sdk_events", "url")
        for now, count in (
            (self.table("sdk_events", "url", "source"), 0),
            (self.table("sdk_events", "url", "source", required=("id", "source")), 1),
            (self.table("sdk_events", "url", required=("id", "url")), 1),  # it can write NULL there
        ):
            with self.subTest(now=now):
                self.assertEqual(len(self.compare(before, now)[0]), count)
        said = "sdk_events: each new row needs a value for source now, and the release before does not know this"
        self.assertEqual(self.compare(before, self.table("sdk_events", "source", "url", required=("id", "source")))[0], [said])

    def test_a_settled_row_keeps_also_the_values_that_a_service_changes(self) -> None:
        """A migration can empty the statistics of the last months, or put each old delivery into the queue again."""
        for name, column, settled in (
            ("click_rollup_hourly", "clicks", "o.bucket < now() - interval '3 days'"),
            ("webhook_deliveries", "status", "o.status = 'delivered'"),
            ("claim_codes", "consumed_at", "o.consumed_at IS NOT NULL"),
        ):
            table = self.table(name, column)
            with self.subTest(table=name):
                self.assertRegex(self.compare(table, table)[1], rf"SELECT '{column}'.* AND \({re.escape(settled)}\)")
        table = self.table("click_rollup_hourly", "updated_at", "country")
        query = self.compare(table, table)[1]
        self.assertNotIn("'updated_at'", query)
        self.assertRegex(query, r"SELECT 'country'.*IS DISTINCT FROM n\.\"country\"::text\) d")

    def test_a_row_of_the_last_installs_can_go(self) -> None:
        """The rollup worker deletes the row without a match when each of its installations has a match now."""
        lost = r"SELECT '' AS col.* WHERE n\.\"id\" IS NULL( AND \(o\.bucket < now\(\) - interval '3 days'\))? UNION"
        for name, can_go in (("install_rollup_daily", True), ("attribution_quality_daily", True), ("click_rollup_daily", False)):
            table = self.table(name, "country")
            with self.subTest(table=name):
                found = re.search(lost, self.compare(table, table)[1])
                self.assertEqual(found is not None and found[1] is not None, can_go)

    def test_a_table_of_the_new_release_counts_when_it_has_a_row(self) -> None:
        """The copy has only the tables from before the migration."""
        apps = {**self.table("apps", "tenant"), "key": ["id", "tenant"]}
        found = {"public": [apps, self.table("new"), self.table("unknown")], rows.SCHEMA: [apps]}

        def sql(query: str) -> str:
            schema = re.search("nspname = '(\\w+)'", query)
            return json.dumps(found[schema[1]]) if schema else query

        self.assertEqual(
            rows.without_new_rows(sql, {"apps", "new"}),
            [
                "SELECT 'apps' WHERE NOT EXISTS (SELECT FROM public.\"apps\" n WHERE NOT EXISTS "
                "(SELECT FROM upgrade_test.\"apps\" o WHERE o.\"id\" = n.\"id\" AND o.\"tenant\" = n.\"tenant\"));",
                "SELECT 'new' WHERE NOT EXISTS (SELECT FROM public.\"new\" n);",
            ],
        )


class RoleTests(unittest.TestCase):
    """Which database role each service must have, and what the test says when it has a different one."""

    OWN = "kyberware_control|kyberware-analytics\nkyberware_control|kyberware-control\nkyberware_edge|kyberware-edge"
    ONE = "kyberware|kyberware-control\nkyberware|kyberware-edge"

    def failures(self, answer: str, *, own_roles: bool, release: str = "1.0.0-b1") -> list[str]:
        on = installation.Installation(Path(), 1)
        on.own_roles, on.release, on.owner_key, asked = own_roles, release, "", []  # type: ignore[attr-defined]
        on.on_edge = lambda *arguments, node: asked.append((*arguments, node))  # type: ignore[method-assign]
        on.sql = lambda _: answer if len(asked) == 2 else ""  # type: ignore[attr-defined]
        checks = Checks()
        with mock.patch("data.print", create=True):
            Data(on, mock.Mock(), checks).database_roles()
        self.assertEqual(asked, [("localhost", "/readyz", 1), ("localhost", "/readyz", 2)])
        self.assertEqual(len(checks.results), 1)
        return [text for _, text in checks.failed]

    def test_each_service_has_its_role(self) -> None:
        self.assertEqual(self.failures(self.OWN, own_roles=True), [])
        self.assertEqual(self.failures(self.ONE, own_roles=False), [])

    def test_a_service_with_the_role_that_owns_the_tables_is_a_failure(self) -> None:
        """It has all rights, so no answer and no log is different."""
        said = "the services sign in to PostgreSQL with kyberware_control and kyberware_edge"
        analytics = self.OWN.replace("kyberware_control|kyberware-analytics", "kyberware|kyberware-analytics")
        for answer, wrong in (
            (self.OWN + "\nkyberware|kyberware-edge", "kyberware-edge has the role kyberware"),
            (analytics, "kyberware-analytics has the role kyberware"),
            (self.OWN.replace("kyberware_edge|kyberware-edge", ""), "kyberware-edge is absent"),
        ):
            with self.subTest(wrong=wrong):
                self.assertEqual(self.failures(answer, own_roles=True), [f"{said}: {wrong}"])

    def test_an_old_release_uses_one_role_although_the_configuration_names_three(self) -> None:
        self.assertEqual(self.failures(self.ONE, own_roles=True, release="1.0.0-a3"), [])
        self.assertEqual(len(self.failures(self.OWN, own_roles=True, release="1.0.0-a3")), 1)


class MoveTests(unittest.TestCase):
    """The order of the moves, with an installation and checks that do nothing."""

    def moves(
        self,
        old: str,
        new: str = "1.0.0-b1",
        *,
        tree: str = "1.0.0-b1-dev",
        restore: bool = False,
        by_backup: bool = False,
    ) -> list[str]:
        """tree is the version of the working tree. In the pull request of a release, it is the new version."""
        done: list[str] = []
        on = installation.Compose(Path(), project="t", http_port=1, https_port=2, subnet="10.0.0.0/24")
        on.install = lambda release: done.append(f"install {release}")  # type: ignore[method-assign]
        for name in ("upgrade", "go_back", "give_roles", "restore"):
            setattr(on, name, lambda _, release, name=name: done.append(f"{name} {release}"))
        on.back_up, on.keep_backup = lambda _: done.append("back_up"), lambda: None  # type: ignore[method-assign]
        on.refuse_old_names = lambda *_: done.append("old names")  # type: ignore[method-assign]
        checks = Checks()
        with (
            mock.patch("upgrade.Data") as data,
            mock.patch("upgrade.tree_version", lambda: tree),
            mock.patch("upgrade.Visitor", **{"return_value.stop.return_value": 0.1}),
            mock.patch("upgrade.print", create=True),
            mock.patch("data.print", create=True),
            mock.patch.object(installation.Compose, "own_roles", False),
            mock.patch.dict(upgrade.ONLY_WITH_THE_BACKUP, {old: "a reason"} if by_backup else {}),
        ):
            found, copies = data.return_value, iter(range(1, 9))
            found.prepare_move.side_effect = lambda: setattr(found, "tables", f"copy {next(copies)}")
            found.after_move.side_effect = lambda *_: done.append("check")
            found.after_restore.side_effect = lambda _, tables, before: done.append(f"check with {tables}")
            upgrade.upgrade(mock.Mock(old=old, new=new, cli=None, restore=restore), on, checks, mock.Mock())
        self.assertEqual(checks.failed, [])
        return done

    def test_an_installation_with_one_role_gets_three_after_the_moves_and_goes_back(self) -> None:
        three = ["upgrade 1.0.0-b1", "check", "go_back 1.0.0-a3", "check", "upgrade 1.0.0-b1", "check"]
        self.assertEqual(
            self.moves("1.0.0-a3"),
            ["install 1.0.0-a3", *three, "give_roles 1.0.0-b1", "check", "go_back 1.0.0-a3", "check"],
        )

    def test_this_version_shows_one_time_that_it_refuses_the_old_names(self) -> None:
        for tree in ("1.0.0-b1-dev", "1.0.0-b1"):
            with self.subTest(tree=tree):
                moves = self.moves("1.0.0-a3", tree, tree=tree)
                self.assertEqual(
                    moves[:5], ["install 1.0.0-a3", f"upgrade {tree}", "check", "old names", "go_back 1.0.0-a3"]
                )
                self.assertEqual(moves.count("old names"), 1)

    def test_an_installation_that_has_three_roles_or_cannot_have_them_makes_three_moves(self) -> None:
        for old, new in (("1.0.0-b1", "1.0.0-b2"), ("1.0.0-a2", "1.0.0-a3")):
            with self.subTest(old=old):
                moves = [line for line in self.moves(old, new) if line != "check"]
                self.assertEqual(moves, [f"install {old}", f"upgrade {new}", f"go_back {old}", f"upgrade {new}"])

    def test_a_release_that_cannot_use_the_new_database_goes_back_only_with_the_backup(self) -> None:
        self.assertEqual(
            [line for line in self.moves("1.0.0-a3", by_backup=True) if line != "check"],
            ["install 1.0.0-a3", "upgrade 1.0.0-b1", "give_roles 1.0.0-b1", "restore 1.0.0-a3", "check with copy 1"],
        )

    def test_a_first_start_restores_its_own_backup(self) -> None:
        self.assertEqual(self.moves("1.0.0-b1"), ["install 1.0.0-b1", "check"])
        self.assertEqual(
            self.moves("1.0.0-b1", restore=True),
            ["install 1.0.0-b1", "check", "back_up", "restore 1.0.0-b1", "check with copy 1"],
        )


class SizeTests(unittest.TestCase):
    def test_the_rollups_are_the_ones_of_the_oldest_release(self) -> None:
        """A release that changes these statements must not change the database that its own migration gets."""
        with mock.patch("size.git_show", lambda release, path: f"-- {release}:{path} @from @to @now\n"):
            text = size._rollups()
        files = re.findall(r"^-- 1\.0\.0-a1:src/Kyberware\.Analytics\.Postgres/Sql/00(\d)_\w+\.sql", text, re.M)
        self.assertEqual(files, list("124356"))
        self.assertEqual(len(re.findall("@(?:from|to|now)", text)), 3, "only the file with the tables keeps its text")

    def test_a_small_computer_gives_all_its_cpus(self) -> None:
        def command(line: str, **_: object) -> str:
            if line.startswith("docker update"):
                raise installation.CommandFailed(line)
            return "id"

        with mock.patch("os.cpu_count", lambda: 2):
            with self.assertRaisesRegex(installation.CommandFailed, "--cpus 2 "):
                size.measure(mock.Mock(command=command), Checks(), 1, 1)


class OptionTests(unittest.TestCase):
    """Where the images of the new version are: "built" is empty when the registry has them."""

    def built(self, *arguments: str, tree: str = "1.0.0-b1-dev") -> str:
        with mock.patch("upgrade.tree_version", lambda: tree):
            return upgrade.parse([*arguments]).built

    def test_the_images_of_the_working_tree_are_only_here(self) -> None:
        # Without -dev: the pull request of a release, before anybody has published it.
        for tree in ("1.0.0-b1-dev", "1.0.0-b1"):
            for line in ("compose", "size --build", f"compose --to {tree} --build"):
                with self.subTest(tree=tree, line=line):
                    self.assertEqual(self.built(*line.split(), tree=tree), tree)
            self.assertEqual(self.built("helm", "--to", "", tree=tree), tree)  # as the workflow writes it

    def test_the_images_of_a_published_release_are_in_the_registry(self) -> None:
        self.assertEqual(self.built("compose", "--to", "1.0.0-b1", tree="1.0.0-b1"), "")
        self.assertEqual(self.built("compose", "--from", "1.0.0-a2", "--to", "1.0.0-a3"), "")

    def test_the_images_of_a_tag_with_build_metadata_do_not_have_it(self) -> None:
        """release.yml permits the tag v1.0.0+5, and publishes the images and the CLI client as 1.0.0."""
        self.assertEqual(upgrade.parse(["plan", "--to", "1.0.0+5"]).new, "1.0.0")


class ReleaseTests(unittest.TestCase):
    def test_the_workflow_takes_the_last_three_releases(self) -> None:
        found = upgrade.releases()
        self.assertEqual(len(found), 3, "CHANGELOG.md has other headings")
        self.assertNotIn(installation.tree_version(), found)

    def test_the_newest_release_goes_back_without_the_backup(self) -> None:
        """In Kubernetes, its pods serve while the migration runs, so it must work with the new database."""
        self.assertNotIn(upgrade.releases(1)[0], upgrade.ONLY_WITH_THE_BACKUP)


class ReportTests(unittest.TestCase):
    def test_a_run_without_a_check_fails(self) -> None:
        options = mock.Mock(way="compose", old="1.0.0", new="2.0.0", summary=None)
        with mock.patch("upgrade.print", create=True):
            self.assertEqual(upgrade.report(options, Checks(), None, []), 1)

    def test_an_annotation_keeps_its_title_and_its_lines(self) -> None:
        checks = Checks()
        checks.results.append(("a, b: c", False, "50 % are lost\nfor example 1"))
        options = mock.Mock(way="compose", old="1.0.0", new="2.0.0", summary=None)
        with mock.patch.dict(os.environ, {"GITHUB_ACTIONS": "true"}), mock.patch("upgrade.print", create=True) as said:
            self.assertEqual(upgrade.report(options, checks, None, []), 1)
        self.assertEqual(
            said.call_args.args[0],
            "::error title=Upgrade test%2C compose 1.0.0 -> 2.0.0%2C a%2C b%3A c::50 %25 are lost%0Afor example 1",
        )


class VisitorTests(unittest.TestCase):
    def longest(self, *answers: tuple[float, int]) -> float:
        """The result for requests that take these seconds and end with these answers. The clock moves only in this test."""
        clock, waiting = [0.0], list(answers)

        def status(_: str) -> int:
            seconds, answer = waiting.pop(0)
            clock[0] += seconds
            return answer

        def wait(seconds: float) -> bool:
            clock[0] += seconds
            return not waiting  # the move ends after the last request

        with mock.patch("upgrade.time.monotonic", lambda: clock[0]):
            visitor = self.visitor = upgrade.Visitor(mock.Mock(status=status))
            visitor._end, visitor.join = mock.Mock(wait=wait), lambda: None  # type: ignore[method-assign]
            visitor.run()
            return visitor.stop()

    def test_a_request_that_hangs_is_a_wait(self) -> None:
        self.assertAlmostEqual(self.longest((0, 302), (6, 302), (0, 302)), 6.1)

    def test_requests_without_an_answer_are_a_wait(self) -> None:
        self.assertAlmostEqual(self.longest((0, 302), (0, 0), (5, 502), (0, 503), (0, 302), (0, 302)), 5.4)

    def test_a_visitor_without_an_answer_at_the_end_waits_until_then(self) -> None:
        self.assertAlmostEqual(self.longest((0, 302), (0, 0), (0, 0)), 0.3)

    def test_quick_answers_are_no_wait(self) -> None:
        self.assertAlmostEqual(self.longest(*[(0, 302)] * 50), 0.1)

    def test_only_a_visit_with_an_answer_counts(self) -> None:
        """Each of them must become a click. For the other ones, nobody knows."""
        self.longest((0, 302), (0, 0), (5, 502), (0, 302))
        self.assertEqual(self.visitor.visits, 2)


class PinTests(unittest.TestCase):
    """What two files must say in the same way, and nothing else keeps the same."""

    def text(self, name: str) -> str:
        return (installation.ROOT / name).read_text(encoding="utf-8")

    def test_the_workflow_names_a_version_only_when_the_registry_has_it(self) -> None:
        own = self.text(".github/workflows/upgrade.yml")
        ways = [(way, '"$TO"') for way in ("plan", "compose", "helm", "size")]
        self.assertEqual(re.findall(r"upgrade\.py (\w+) .*?--to (\S+)", own), ways)
        self.assertEqual(set(re.findall(r"^ +TO: (.*?)(?: #.*)?$", own, re.M)), {"${{ inputs.version }}"})

    def test_a_release_waits_for_the_upgrade(self) -> None:
        """A job that does not name this gate also runs when the gate fails, and nothing else says so."""
        text = self.text(".github/workflows/release.yml")
        jobs = dict(re.findall(r"^  ([\w-]+):\n(.*?)(?=^  [\w-]+:\n|\Z)", text, re.M | re.S))
        for name in ("helm", "promote", "release"):
            with self.subTest(job=name):
                self.assertRegex(jobs[name], r"(?m)^    needs: \[.*\bupgrade\b.*\]$")
        # This job has a condition of its own, and then GitHub does not look at the results of the needs.
        self.assertIn("needs.upgrade.result == 'success'", jobs["release"])

    def test_the_workflow_runs_when_a_command_of_a_procedure_changes(self) -> None:
        """The unit tests of this file do not run the commands."""
        paths = re.search(r"^    paths:\n(.*?)^  workflow_dispatch:", self.text(".github/workflows/upgrade.yml"), re.M | re.S)
        self.assertLessEqual({"README.md", "src/**", "deploy/**"}, set(re.findall(r'^      - "(.*)"$', paths[1], re.M)))

    def test_the_size_job_gets_the_tag_of_the_oldest_release(self) -> None:
        tag = f"refs/tags/v{size.OLDEST_RELEASE}"
        self.assertIn(f"origin {tag}:{tag}\n", self.text(".github/workflows/upgrade.yml"))

    def test_postgres_of_the_cluster_is_ready_after_its_first_start(self) -> None:
        """During the first start, a temporary server answers on the Unix socket, and psql of prepare() then loses it."""
        self.assertIn('command: ["pg_isready", "-h", "127.0.0.1", ', self.text(".github/helm/stores.yaml"))

    def test_the_cluster_is_the_one_of_helm_yml(self) -> None:
        """Two workflows and installation.py name the version of kind."""
        helm, own = (self.text(f".github/workflows/{name}.yml") for name in ("helm", "upgrade"))
        self.assertIn(f'KIND_NODE_IMAGE: "{installation.KIND_NODE}"', helm)
        for pin in ("KIND_VERSION", "KIND_SHA256"):
            with self.subTest(pin=pin):
                pins = [re.findall(rf'{pin}: "([^"]+)"', text) for text in (helm, own)]
                self.assertEqual(pins[0], pins[1])
                self.assertEqual(len(pins[0]), 1)


class ProcedureTests(unittest.TestCase):
    """Plays each procedure of the real README.md with commands that do nothing."""

    def setUp(self) -> None:
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.work = Path(folder.name)
        self.lines: list[str] = []
        for target, value in {
            "installation.Compose.command": self.record,
            "installation.Helm.command": self.record,
            "installation.wait_for": lambda *_: "",
            "installation.git_show": lambda _, path: (installation.ROOT / path).read_text(encoding="utf-8"),
            "installation.Installation.follow": lambda *_: None,
            "installation._hidden": set(),
            "installation.print": lambda *_, **__: None,
            "readme.print": lambda *_, **__: None,
        }.items():
            patch = mock.patch(target, value, create=True)
            patch.start()
            self.addCleanup(patch.stop)

    def record(self, *arguments: object, **_: object) -> str:
        self.lines.append(str(arguments[-1]))
        return (
            " ".join(name for settings in installation.OWN_SETTINGS.values() for name in settings)
            + " TABLE DATA public links"
        )

    def compose(self) -> installation.Compose:
        found = installation.Compose(self.work, project="t", http_port=1, https_port=2, subnet="10.0.0.0/24")
        found.prepare_tree("1.0.0")
        found.pods = lambda: []  # type: ignore[method-assign]
        found.verify = lambda *_: None  # type: ignore[method-assign]
        found.trust = lambda: None  # type: ignore[method-assign]
        return found

    def test_install(self) -> None:
        found = self.compose()
        self.assertFalse(found.own_roles)
        found.install(installation.tree_version())
        self.assertEqual(self.lines, ["docker compose up -d"])
        self.assertTrue(found.own_roles)
        text = (self.work / "deploy/.env").read_text(encoding="utf-8")
        passwords = re.findall(r"^(?:POSTGRES|KYBERWARE_CONTROL_DB|KYBERWARE_EDGE_DB)_PASSWORD=(\w+)$", text, re.M)
        self.assertEqual(len(set(passwords)), 3)

    def test_the_images_of_this_computer_are_not_pulled(self) -> None:
        for built, line in (("1.0.0", "docker compose pull --policy missing"), ("", "docker compose pull")):
            with self.subTest(built=built):
                found = self.compose()
                found.built = built
                self.lines.clear()
                found.upgrade(Readme(README), "1.0.0")
                self.assertEqual([other for other in self.lines if other.startswith("docker compose pull")], [line])

    def test_upgrade(self) -> None:
        self.compose().upgrade(Readme(README), "1.0.0")
        self.assertIn("docker compose pull", self.lines)
        self.assertLess(self.lines.index("docker compose pull"), self.lines.index("docker compose up -d"))

    def test_the_changes_of_the_operator_move_to_the_override_file(self) -> None:
        self.compose().upgrade(Readme(README), "1.0.0")
        text = (self.work / "deploy/docker-compose.override.yml").read_text(encoding="utf-8")
        self.assertTrue(text.startswith("services:\n  kyberware-control:\n    environment:\n"))
        self.assertIn(
            '  kyberware-edge:\n    environment:\n      Kyberware__RateLimits__Edge__Resolve__PermitsPerWindow: "60000"\n',
            text,
        )

    def test_the_backup_has_the_changes_of_the_operator(self) -> None:
        self.compose().upgrade(Readme(README), "1.0.0")
        text = (self.work / "backup/docker-compose.override.yml").read_text(encoding="utf-8")
        self.assertIn('Kyberware__Privacy__Retention__RawDays: "365"', text)

    def test_a_lost_setting_of_the_operator_stops_the_upgrade(self) -> None:
        found = self.compose()
        answer = found.command
        found.command = lambda line, **options: answer(line, **options).replace(  # type: ignore[method-assign]
            "Kyberware__Privacy__Retention__RawDays", ""
        )
        with self.assertRaisesRegex(installation.CommandFailed, "Retention__RawDays"):
            found.upgrade(Readme(README), "1.0.0")
        self.assertNotIn("docker compose up -d", self.lines)

    def test_a_variable_of_the_operator_without_an_effect_stops_the_upgrade(self) -> None:
        """No service has an error then: it uses the default value."""
        text = (installation.ROOT / "deploy/docker-compose.yml").read_text(encoding="utf-8")
        for lost, old, new in (
            ("Kyberware__Privacy__IpStorage KYBERWARE_IP_STORAGE", "{KYBERWARE_IP_STORAGE:", "{KYBERWARE_IP_STORAGE_MODE:"),
            # The network itself still uses the variable, but the edge nodes do not trust its proxy anymore.
            (
                "Kyberware__Edge__Network__KnownNetworks__0 KYBERWARE_NETWORK_SUBNET",
                "Edge__Network__KnownNetworks__0: ${KYBERWARE_NETWORK_SUBNET:",
                "Edge__Network__KnownNetworks__0: ${KYBERWARE_PROXY_NETWORK:",
            ),
        ):
            self.assertEqual(text.count(old), 1)
            self.lines.clear()
            with self.subTest(lost=lost), mock.patch("installation.git_show", lambda *_: text.replace(old, new)):
                with self.assertRaisesRegex(installation.CommandFailed, f"anymore: {lost}$"):
                    self.compose().upgrade(Readme(README), "1.0.0")
                self.assertNotIn("docker compose up -d", self.lines)
                with mock.patch.dict(installation.REMOVED_VARIABLES, {lost: "a reason"}):
                    self.compose().upgrade(Readme(README), "1.0.0")

    def test_an_old_name_is_refused_with_the_new_one(self) -> None:
        """The installation itself does not change."""
        refusal = "exit code 134\nUnhandled exception. … Use KYBERWARE_SINGLE_TENANT, or control.config.singleTenant with Helm."
        for found, ran in (
            (self.compose(), "timeout 90 docker compose run --rm --no-deps -T kyberware-control"),
            (self.helm(), "--set control.config.allowTenantSelfService=true"),
        ):
            for says, good in ((refusal, True), ("exit code 124", False), (None, False)):
                found.release = "9.9.9"
                file, seen = self.work / "deploy/.env", []
                before = file.read_text(encoding="utf-8")

                def command(line: str, **_: object) -> str:
                    seen.append((line, file.read_text(encoding="utf-8")))
                    if says:
                        raise installation.CommandFailed(says)
                    return ""

                found.command = command  # type: ignore[method-assign]
                checks = Checks()
                with self.subTest(way=type(found).__name__, says=says), mock.patch("data.print", create=True):
                    found.refuse_old_names(Readme(README), checks)
                    self.assertEqual([result[1] for result in checks.results], [good])
                    self.assertEqual(len(seen), 1)
                    self.assertTrue(seen[0][0].endswith(ran))
                    if isinstance(found, installation.Compose):
                        self.assertIn("\nKYBERWARE_ALLOW_TENANT_SELF_SERVICE=true\n", seen[0][1])
                    self.assertEqual(file.read_text(encoding="utf-8"), before)

    def test_the_variables_of_a_compose_file(self) -> None:
        text = """
# A comment with ${COMMENT}
x-connection: &connection
  "Host=${HOST:-postgres};Password=${PASSWORD:?required}"
services:
  postgres:
    image: ${IMAGE:-postgres:${TAG:-19}}
    environment:
      Kyberware__A_B: "a"
    ports:
      - "${PORT:-80}:80"
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -U $${IN_THE_CONTAINER}"]
"""
        wanted = {"x-connection HOST", "x-connection PASSWORD", "image IMAGE", "image TAG", "ports PORT"}
        self.assertEqual(installation.variables(text), wanted)

    def test_go_back(self) -> None:
        self.compose().go_back(Readme(README), "1.0.0")
        self.assertEqual(self.lines[-2:], ["docker compose pull", "docker compose up -d"])

    def roles_with_compose(self, said: str = "", own: bool = True) -> list[str]:
        """The commands of the change to three roles. The migration says `said`, and the services have their own roles."""
        found = self.compose()
        answers = {"docker compose run": said, "docker compose exec": RoleTests.OWN if own else RoleTests.ONE}
        found.command = lambda line, **_: self.lines.append(line) or next(  # type: ignore[method-assign]
            (answer for start, answer in answers.items() if line.startswith(start)), ""
        )
        found.request = lambda *_: mock.Mock(text="Degraded\ndatabase: Healthy\n")  # type: ignore[method-assign]
        self.lines.clear()
        found.give_roles(Readme(README), "1.0.0-b1")
        self.assertTrue(found.own_roles)
        return self.lines

    def test_three_roles_with_compose(self) -> None:
        lines = self.roles_with_compose("The edge node uses the role kyberware_edge.\nDone.\n")
        self.assertEqual(lines[:2], ["docker compose run --rm migrate", "docker compose up -d"])
        self.assertRegex(lines[2], "SELECT DISTINCT usename, application_name FROM pg_stat_activity")
        text = (self.work / "deploy/.env").read_text(encoding="utf-8")
        self.assertEqual(len(re.findall(r"^KYBERWARE_(?:CONTROL|EDGE)_DB_(?:USER|PASSWORD)=\w+$", text, re.M)), 4)

    def test_the_services_keep_their_role_when_the_migration_does_not_say_what_it_should(self) -> None:
        good = "The edge node uses the role kyberware_edge.\n"
        for said in ("", good + "WARNING: The role kyberware_edge has more rights than its service needs, for example"):
            with self.subTest(said=said):
                with self.assertRaisesRegex(installation.CommandFailed, "the output of the migration"):
                    self.roles_with_compose(said)
                self.assertNotIn("docker compose up -d", self.lines)

    def test_a_service_that_still_has_the_old_role_stops_the_test(self) -> None:
        with self.assertRaisesRegex(installation.CommandFailed, "kyberware-edge has the role kyberware"):
            self.roles_with_compose("The edge node uses the role kyberware_edge.", own=False)

    def test_restore(self) -> None:
        found = self.compose()
        found.command("docker compose up")
        (self.work / "first-backup").mkdir()
        (self.work / "first-backup/kyberware.dump").write_bytes(b"")
        found._extract = lambda _: found.deploy.mkdir()  # type: ignore[method-assign]
        found.restore(Readme(README), "1.0.0")
        self.assertIn("docker compose up -d --wait postgres", self.lines)
        # The roles of the services do not exist yet on a new server.
        self.assertEqual([" --no-privileges " in line for line in self.lines if "pg_restore" in line], [True])
        self.assertEqual(self.lines[-1], "docker compose up -d")

    def test_a_restore_that_comes_too_early_runs_again(self) -> None:
        """README.md asks for it after a connection error, and only then."""
        (self.work / "first-backup").mkdir()
        (self.work / "first-backup/kyberware.dump").write_bytes(b"")
        for reason, count in (("connection to server on socket failed", 2), ("relation \"links\" does not exist", 1)):
            with self.subTest(reason=reason):
                found, answers = self.compose(), [installation.CommandFailed(reason)]
                answer = found.command

                def command(line: str, **options: object) -> str:
                    result = answer(line, **options)
                    if "pg_restore" in line and answers:
                        raise answers.pop()
                    return result

                self.lines.clear()
                found.command = command  # type: ignore[method-assign]
                found._extract = lambda _: found.deploy.mkdir()  # type: ignore[method-assign]
                with mock.patch("installation.time.sleep"), contextlib.suppress(installation.CommandFailed):
                    found.restore(Readme(README), "1.0.0")
                self.assertEqual(len([line for line in self.lines if "pg_restore" in line]), count)
                self.assertEqual(self.lines[-1] == "docker compose up -d", count == 2)

    def test_a_service_that_docker_started_again(self) -> None:
        # The first two lines are from the move, which stops the old containers.
        events = ["edge-2 die 0", "control-1 die 143", "control-1 oom <no value>", "control-1 die 137", "valkey-1 die 1"]
        (self.work / "events.txt").write_text("\n".join(f"t-{event}" for event in events), encoding="utf-8")
        rows = "/t-edge-1 0\n/t-edge-2 0\n/t-control-1 1\n/t-migrate-1 0\n/t-valkey-1 1\n"
        with mock.patch("installation.run", return_value=rows):
            self.assertEqual(
                self.compose().restarts(),
                ["t-control-1 (restarts: 1), exit code 137 (out of memory)", "t-valkey-1 (restarts: 1), exit code 1"],
            )
        # The Compose file of a release also has the memory and the options of PostgreSQL, Valkey and Caddy.
        self.assertEqual(self.lines, ["docker compose ps -aq"])

    def test_the_caches_are_empty_after_the_restart(self) -> None:
        """An edge node that still runs could write an entry again."""
        restarts = {"docker compose restart kyberware-edge": self.compose(), "kubectl delete pods": self.helm()}
        for restart, found in restarts.items():
            with self.subTest(restart=restart):
                self.lines.clear()
                found.command = lambda line, **_: self.lines.append(line) or "OK\n"  # type: ignore[method-assign]
                found.empty_the_caches()
                self.assertTrue(self.lines[0].startswith(restart))
                self.assertRegex(self.lines[1], "valkey-cli FLUSHALL")
                found.command = lambda *_, **__: "NOAUTH Authentication required.\n"  # type: ignore[method-assign]
                with self.assertRaisesRegex(installation.CommandFailed, "NOAUTH"):
                    found.empty_the_caches()

    def helm(self) -> installation.Helm:
        found = installation.Helm(self.work, cluster="t", https_port=2)
        found.trust = lambda: None  # type: ignore[method-assign]
        found.verify = lambda *_: None  # type: ignore[method-assign]
        found._follow_logs = lambda *_: None  # type: ignore[method-assign]
        found._secrets = {"owner_key": "k", "master_secret": "m", "edge_secret": "e"}
        found.request = lambda *_: mock.Mock(text="Healthy\ndatabase: Healthy\n")  # type: ignore[method-assign]
        self.statements: list[str] = []
        said = "The control plane uses the role kyberware_control.\nThe edge node uses the role kyberware_edge.\n"
        answers = {"owner_key=": "k m e", "kubectl get job": "1", "kubectl logs job/kyberware-migrate | grep ": said}

        def command(line: str, stdin: str = "", **_: object) -> str:
            self.lines.append(line)
            self.statements += [part.strip() for part in stdin.split(";") if part.strip()]
            if stdin.startswith("SELECT"):
                return RoleTests.OWN
            return next((answer for start, answer in answers.items() if line.startswith(start)), "")

        found.command = command  # type: ignore[method-assign]
        return found

    DATABASE = [
        "CREATE ROLE kyberware LOGIN PASSWORD 'kind-ci-postgres'",
        "GRANT kyberware TO CURRENT_USER",
        "CREATE DATABASE kyberware OWNER kyberware",
    ]
    SERVICES = [
        "CREATE ROLE kyberware_control LOGIN PASSWORD 'kind-ci-control'",
        "CREATE ROLE kyberware_edge LOGIN PASSWORD 'kind-ci-edge'",
    ]

    def connections(self) -> dict[str, str]:
        """The database role of each connection string in the values of the operator."""
        text = (self.work / "my-values.yaml").read_text(encoding="utf-8")
        server = "Host=kyberware-postgres;Database=kyberware"
        return dict(re.findall(rf'^  (\w+): "{server};Username=(\w+);Password=kind-ci-\w+"$', text, re.M))

    ROLES = {
        "connectionString": "kyberware",
        "controlConnectionString": "kyberware_control",
        "edgeConnectionString": "kyberware_edge",
    }

    def test_install_with_helm(self) -> None:
        found = self.helm()
        found.install("9.9.9")
        installs = [line for line in self.lines if line.startswith("helm install")]
        self.assertEqual(len(installs), 1)
        self.assertIn("oci://ghcr.io/magors-organisation/charts/kyberware --version 9.9.9 \\\n", installs[0])
        self.assertEqual(self.statements[:-1], self.DATABASE + self.SERVICES)
        self.assertEqual((self.connections(), found.own_roles), (self.ROLES, True))

    def test_the_checks_start_only_when_the_proxy_reaches_the_control_plane(self) -> None:
        """The edge node answers /healthz, and a pod is ready before the network of the cluster has its address."""
        compose, helm = self.compose(), self.helm()
        helm.pods = lambda: []  # type: ignore[method-assign]
        for name, found, start in (
            ("the first start with Compose", compose, lambda: compose.install(installation.tree_version())),
            ("the first start with Helm", helm, lambda: helm.install("9.9.9")),
            ("a move with Helm", helm, helm._wait_until_ready),
            ("a restart with Helm", helm, helm.restart_control),
        ):
            asked: list[str] = []
            found.status = lambda path, asked=asked: asked.append(path) or 200  # type: ignore[method-assign]
            with self.subTest(name=name), mock.patch("installation.wait_for", lambda read, *_: read()):
                start()
                self.assertEqual(asked[-1:], ["/api/v1/auth/config"])

    def test_a_first_start_with_helm_takes_the_working_tree(self) -> None:
        """Nobody has published its chart, and its tag does not exist."""
        version = installation.tree_version()
        (self.work / f"kyberware-{version}.tgz").write_bytes(b"")
        with mock.patch("installation.git_show", side_effect=AssertionError("a tag")):
            found = self.helm()
            found.install(version)
            found.set_rotation_days(1)
        charts = [line.split()[3] for line in self.lines if line.startswith("helm ")]
        self.assertEqual(charts, [str(self.work / f"kyberware-{version}.tgz")] * 2)
        self.assertEqual(self.connections(), self.ROLES)

    # Option B in the words of each release before 1.0.0-b1.
    ONE_ROLE = """### Option B: Kubernetes (Helm)

1. Create `my-values.yaml` with your host:
2. Generate a bootstrap owner key and two secrets:
   ```sh
   owner_key="k"
   ```
3. Install the chart:
   ```sh
   helm install kyberware oci://ghcr.io/magors-organisation/charts/kyberware --version 1.0.0-a3
   ```
4. **Verification:** Run `kubectl get pods`.
"""

    def test_an_old_release_gets_its_database_and_one_role(self) -> None:
        """Its chart refuses the other two connection strings."""
        with mock.patch("installation.git_show", lambda *_: self.ONE_ROLE):
            found = self.helm()
            found.install("1.0.0-a3")
        self.assertEqual(self.statements, self.DATABASE)
        self.assertEqual((self.connections(), found.own_roles), ({"connectionString": "kyberware"}, False))

    def test_three_roles_with_helm(self) -> None:
        found = self.helm()
        found._write_values()
        self.assertEqual(self.connections(), {"connectionString": "kyberware"})
        found.give_roles(Readme(README), "9.9.9")
        self.assertEqual(self.statements[:-1], self.SERVICES)
        self.assertRegex(self.statements[-1], "^SELECT DISTINCT usename, application_name FROM pg_stat_activity")
        self.assertEqual(self.connections(), self.ROLES)
        # Only the job of this `helm upgrade` says which roles the services have.
        lines = [" ".join(line.split()[:2]) for line in self.lines if line.startswith(("helm", "kubectl logs"))]
        self.assertEqual(lines, ["helm upgrade", "kubectl logs"])

    def test_the_cluster_gets_the_images_of_this_computer(self) -> None:
        for built, count in (("1.0.0", 1), ("", 0)):
            with self.subTest(built=built):
                self.lines.clear()
                found = self.helm()
                found.built = built
                found.prepare()
                images = "ghcr.io/magors-organisation/kyberware-edge:1.0.0 ghcr.io/magors-organisation/kyberware-control:1.0.0"
                self.assertEqual(self.lines.count(f"kind load docker-image {images} --name t"), count)

    def test_the_names_of_the_installation_are_free_in_the_cluster(self) -> None:
        """README.md creates them. Before that, each question of the readiness probe with one of them is an error in the log."""
        self.helm().prepare()
        text = (self.work / "stores.yaml").read_text(encoding="utf-8")
        self.assertIn("image: postgres:16-alpine", text)
        self.assertIn('command: ["pg_isready", "-h", "127.0.0.1", "-U", "postgres", "-d", "postgres"]', text)
        names = dict(re.findall(r"name: POSTGRES_(DB|USER)\n +value: (\S+)", text))
        self.assertEqual(names, {"DB": "postgres", "USER": "postgres"})

    def test_a_pod_that_kubernetes_started_again(self) -> None:
        def pod(name: str, restarts: int, **state: object) -> dict:
            return {"metadata": {"name": name}, "status": {"containerStatuses": [{"restartCount": restarts, **state}]}}

        end = {"terminated": {"exitCode": 139, "reason": "Error"}}
        waiting = {"metadata": {"name": "new"}, "status": {}}
        answers = {
            "kubectl get pods": json.dumps({"items": [pod("edge-a", 0), pod("control-b", 2, lastState=end), waiting]}),
            "kubectl logs control-b --previous": "Unhandled exception. System.Exception: x\n   at C()\n",
        }
        found = self.helm()
        found.command = lambda line, **_: next(  # type: ignore[method-assign]
            answer for start, answer in answers.items() if line.startswith(start)
        )
        # In one line: the summary of the job has only the first line of a failure.
        said = "exit code 139 (Error), its last words: Unhandled exception. System.Exception: x at C()"
        self.assertEqual(found.restarts(), [f"control-b (restarts: 2), {said}"])

    def test_upgrade_with_helm(self) -> None:
        self.helm().upgrade(Readme(README), "9.9.9")
        self.assertTrue(
            self.lines[-1].startswith(
                "helm upgrade kyberware oci://ghcr.io/magors-organisation/charts/kyberware --version 9.9.9 \\\n"
            )
        )
        self.assertNotIn("bootstrapOwnerKey", self.lines[-1])

    def test_a_chart_that_is_not_published_is_the_packaged_one(self) -> None:
        (self.work / "kyberware-9.9.9.tgz").write_bytes(b"")
        self.helm().upgrade(Readme(README), "9.9.9")
        self.assertIn(f"helm upgrade kyberware {self.work / 'kyberware-9.9.9.tgz'}", self.lines[-1])

    def test_go_back_with_helm_takes_the_last_superseded_revision(self) -> None:
        history = "\n".join(
            [
                "REVISION\tUPDATED\tSTATUS\tCHART\tAPP VERSION\tDESCRIPTION",
                "1\tx\tsuperseded\tc\t1.0.0\tInstall complete",
                "2\tx\tsuperseded\tc\t1.0.0\tUpgrade complete",
                "3\tx\tfailed\tc\t1.0.0\tUpgrade failed",
                "4\tx\tdeployed\tc\t9.9.9\tUpgrade complete",
            ]
        )
        found = self.helm()
        found.command = lambda line, **_: self.lines.append(line) or history  # type: ignore[method-assign]
        found.go_back(Readme(README), "1.0.0")
        self.assertEqual(self.lines[-1], "helm rollback kyberware 2 --wait --timeout 20m")


if __name__ == "__main__":
    unittest.main()
