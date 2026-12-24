#!/usr/bin/env python3
"""Unit tests for .github/scripts/rerun-unassigned.py."""

from __future__ import annotations

import contextlib
import importlib.util
import io
import sys
import unittest
from pathlib import Path
from typing import Any
from unittest import mock

SCRIPT_PATH = Path(__file__).resolve().parent / "rerun-unassigned.py"
SPEC = importlib.util.spec_from_file_location("rerun_unassigned", SCRIPT_PATH)
assert SPEC is not None and SPEC.loader is not None
rerun_unassigned = importlib.util.module_from_spec(SPEC)
sys.modules["rerun_unassigned"] = rerun_unassigned
SPEC.loader.exec_module(rerun_unassigned)

RESTART = "repos/o/r/actions/runs/7/rerun-failed-jobs"

# What GitHub wrote to real jobs of this repository. The second line also appears on macOS jobs that got a Mac, so it
# proves nothing.
BUSY = "Due to capacity constraints, jobs targeting macOS arm64 runners may experience longer queue times."
NO_MACHINE = ["The job was not acquired by Runner of type hosted even after multiple attempts", BUSY]
NO_MACHINE_AFTER_RETRIES = ["The job was not started because it repeatedly failed to be acquired (5 attempts)."]
NEWER_PUSH = ["Canceling since a higher priority waiting request for ci-CI-refs/pull/9/merge exists", BUSY]


class FakeGitHub:
    """One CI run of an open pull request from a fork, with one job that passed. It answers as `gh api` does."""

    def __init__(self, event: str = "pull_request", attempt: int = 1) -> None:
        self.attempt = attempt
        self.run: dict[str, Any] = {
            "event": event,
            "status": "completed",
            "run_attempt": attempt,
            "head_sha": "c1",
            "head_branch": "feature/x" if event == "pull_request" else "develop",
            "head_repository": {"owner": {"login": "contributor" if event == "pull_request" else "o"}},
        }
        self.jobs: list[dict[str, Any]] = []
        self.notes: dict[int, list[str]] = {}
        self.open_pulls = {"contributor:feature/x": "c1"}
        self.refs = {"develop": "c1", "v1.0.0-a2": "c1"}
        self.writes: list[str] = []
        self.add("Build, analyze, test", "success", [], runner=1)

    def add(self, name: str, conclusion: str, notes: list[str], runner: int = 0) -> None:
        number = len(self.jobs) + 1
        url = f"https://github.test/job/{number}"
        self.jobs.append({"id": number, "name": name, "conclusion": conclusion, "runner_id": runner, "html_url": url})
        self.notes[number] = notes

    def api(self, path: str, *options: str) -> Any:
        fields = dict(value.split("=", 1) for flag, value in zip(options, options[1:]) if flag == "-f")
        method = options[options.index("-X") + 1] if "-X" in options else "POST" if fields else "GET"
        if method != "GET":
            self.writes.append(path)
            return None
        resource = path.removeprefix("repos/o/r/")
        if resource == "actions/runs/7":
            return self.run
        if resource == f"actions/runs/7/attempts/{self.attempt}/jobs?per_page=100":
            return {"total_count": len(self.jobs), "jobs": self.jobs}
        if resource.startswith("check-runs/"):
            return [{"message": note} for note in self.notes[int(resource.split("/")[1])]]
        if resource == "pulls" and fields["state"] == "open":
            return [{"head": {"sha": sha}} for head, sha in self.open_pulls.items() if head == fields["head"]]
        if resource.startswith("commits/"):
            return {"sha": self.refs[resource.removeprefix("commits/")]}
        raise AssertionError(f"unexpected call: {path} {options}")


class RestartTests(unittest.TestCase):
    def run_script(self, github: FakeGitHub, *arguments: str) -> str:
        """Runs the script on the attempt that has just ended and returns what it prints."""
        output = io.StringIO()
        with mock.patch.object(rerun_unassigned, "api", github.api), contextlib.redirect_stdout(output):
            self.assertEqual(0, rerun_unassigned.main(["--repo", "o/r", "--run-id", "7", *arguments]))
        for job in github.jobs:
            self.assertNotIn(job["name"], output.getvalue(), "a pull request chooses the names of its jobs")
        return output.getvalue()

    def assert_restarted(self, github: FakeGitHub, *arguments: str) -> None:
        self.run_script(github, *arguments)
        self.assertEqual([RESTART], github.writes)

    def assert_left_alone(self, github: FakeGitHub, *arguments: str) -> None:
        self.run_script(github, *arguments)
        self.assertEqual([], github.writes)

    def test_a_job_that_no_machine_took_is_restarted(self) -> None:
        github = FakeGitHub()
        github.add("CLI package (macos)", "cancelled", NO_MACHINE)
        self.assert_restarted(github, "--attempt", "1")

    def test_the_other_sentence_that_github_uses_counts_too(self) -> None:
        github = FakeGitHub()
        github.add("CLI package (macos)", "failure", NO_MACHINE_AFTER_RETRIES)
        self.assert_restarted(github)

    def test_two_such_jobs_need_one_restart(self) -> None:
        github = FakeGitHub()
        github.add("CLI tests (macos-latest)", "cancelled", NO_MACHINE)
        github.add("CLI package (macos)", "cancelled", NO_MACHINE)
        self.assert_restarted(github)

    def test_a_skipped_job_does_not_stand_in_the_way(self) -> None:
        github = FakeGitHub(event="push")
        github.add("CLI affected", "skipped", [])
        github.add("CLI tests (macos-latest)", "cancelled", NO_MACHINE)
        self.assert_restarted(github)

    def test_a_real_failure_is_not_restarted_with_the_others(self) -> None:
        for conclusion in ("failure", "timed_out"):
            with self.subTest(conclusion=conclusion):
                github = FakeGitHub()
                github.add("CLI tests (windows-latest)", conclusion, ["Process completed with exit code 1."], runner=2)
                github.add("CLI package (macos)", "cancelled", NO_MACHINE)
                self.assert_left_alone(github)

    def test_a_cancellation_for_any_other_reason_is_respected(self) -> None:
        # The first one never got a machine either: it still waited for a Mac when the newer push came.
        unpaid = ["The job was not started because recent account payments have failed."]
        for notes in (NEWER_PUSH, ["The run was canceled by @someone."], unpaid, ["Something new."], [BUSY], []):
            with self.subTest(notes=notes):
                github = FakeGitHub()
                github.add("CLI tests (macos-latest)", "cancelled", NO_MACHINE)
                github.add("CLI package (macos)", "cancelled", notes)
                self.assert_left_alone(github)

    def test_a_job_cannot_pretend_that_it_had_no_machine(self) -> None:
        # A job that runs can write any annotation, also this one, and can then run into its time limit.
        for conclusion in ("cancelled", "failure"):
            with self.subTest(conclusion=conclusion):
                github = FakeGitHub()
                github.add("CLI package (macos)", conclusion, NO_MACHINE, runner=3)
                self.assert_left_alone(github)

    def test_a_run_that_passed_is_left_alone(self) -> None:
        self.assert_left_alone(FakeGitHub())

    def test_a_pull_request_that_moved_on_or_closed_is_left_alone(self) -> None:
        for pulls in ({"contributor:feature/x": "c2"}, {"another:feature/x": "c1"}, {}):
            with self.subTest(pulls=pulls):
                github = FakeGitHub()
                github.add("CLI package (macos)", "cancelled", NO_MACHINE)
                github.open_pulls = pulls
                self.assert_left_alone(github)

    def test_a_pull_request_of_a_removed_account_is_left_alone(self) -> None:
        github = FakeGitHub()
        github.add("CLI package (macos)", "cancelled", NO_MACHINE)
        github.run["head_repository"]["owner"] = None
        self.assert_left_alone(github)

    def test_only_a_push_is_compared_with_a_ref_of_the_repository(self) -> None:
        # The author of a pull request chooses the name of its branch, and can bring a workflow with another event.
        for ref in ("develop", "v1.0.0-a2"):
            with self.subTest(ref=ref):
                github = FakeGitHub(event="push")
                github.add("CLI package (macos)", "cancelled", NO_MACHINE)
                github.run.update({"event": "pull_request_review", "head_branch": ref})
                self.assert_left_alone(github)

    def test_a_push_counts_while_it_is_the_tip_of_its_branch(self) -> None:
        github = FakeGitHub(event="push")
        github.add("CLI package (macos)", "cancelled", NO_MACHINE)
        self.assert_restarted(github)

        github.writes.clear()
        github.refs["develop"] = "c2"
        self.assert_left_alone(github)

    def test_a_release_counts_while_its_tag_names_the_commit(self) -> None:
        # A release runs on a tag, and GitHub gives the name of the tag as the head branch of the run.
        github = FakeGitHub(event="push")
        github.run["head_branch"] = "v1.0.0-a2"
        github.add("CLI smoke osx-arm64", "cancelled", NO_MACHINE)
        github.add("Helm chart", "skipped", [])
        self.assert_restarted(github)

        github.writes.clear()
        github.refs["v1.0.0-a2"] = "c2"
        self.assert_left_alone(github)

    def test_an_attempt_that_somebody_already_restarted_is_left_alone(self) -> None:
        for change in ({"run_attempt": 2}, {"run_attempt": 2, "status": "in_progress"}, {"status": "queued"}):
            with self.subTest(change=change):
                github = FakeGitHub()
                github.add("CLI package (macos)", "cancelled", NO_MACHINE)
                github.run.update(change)
                self.assert_left_alone(github, "--attempt", "1")

    def test_it_gives_up_in_the_end(self) -> None:
        for attempt, restarts in ((rerun_unassigned.MAX_ATTEMPTS - 1, [RESTART]), (rerun_unassigned.MAX_ATTEMPTS, [])):
            with self.subTest(attempt=attempt):
                github = FakeGitHub(attempt=attempt)
                github.add("CLI package (macos)", "cancelled", NO_MACHINE)
                self.run_script(github, "--attempt", str(attempt))
                self.assertEqual(restarts, github.writes)

    def test_a_dry_run_says_what_it_would_restart(self) -> None:
        # Also for an attempt that has been restarted since: a dry run shows what was decided at its end.
        github = FakeGitHub()
        github.add("CLI package (macos)", "cancelled", NO_MACHINE)
        github.run.update({"run_attempt": 2, "status": "in_progress"})
        self.assertIn("https://github.test/job/2", self.run_script(github, "--attempt", "1", "--dry-run"))
        self.assertEqual([], github.writes)


if __name__ == "__main__":
    unittest.main()
