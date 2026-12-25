#!/usr/bin/env python3
"""Restarts jobs of CI, a release or the iOS SDK check that GitHub ended only because it had no machine for them.

GitHub cancels a job that finds no free hosted runner within 15 minutes. This happens to the macOS jobs of ci.yml,
and they are required checks, so the pull request waits until somebody restarts them. A release runs the same jobs and
two more on macOS, and it stops when one of them gets no Mac. The iOS SDK check also needs a Mac. rerun-unassigned.yml
runs this script after every attempt of these workflows that failed, the restarted ones included.

A run is restarted only when nothing else stopped it: if a job failed, or a person or a newer push cancelled it, a
restart would hide that. And only while somebody waits for its commit: ci.yml keeps one run for each pull request,
so the restart of an outdated run would cancel the run of the newer commit.
"""

from __future__ import annotations

import argparse
import json
import subprocess
import sys
from typing import Any

# An attempt without a machine takes 15 minutes, so this is six hours. After that a person has to restart the jobs.
MAX_ATTEMPTS = 24

# What GitHub writes to such a job, in two versions. The sentence alone proves nothing, because a job that runs can
# write it as well. A missing runner alone proves nothing either: a job that still waits when a newer push cancels it
# has none.
NO_MACHINE = (
    "The job was not acquired by Runner of type hosted",
    "The job was not started because it repeatedly failed to be acquired",
)


def api(path: str, *options: str) -> Any:
    """Calls the GitHub API with `gh api`, which takes the token from GH_TOKEN. Its errors go to the log."""
    answer = subprocess.run(["gh", "api", path, *options], check=True, stdout=subprocess.PIPE, encoding="utf-8").stdout
    return json.loads(answer) if answer.strip() else None


def got_no_machine(repo: str, job: dict[str, Any]) -> bool:
    """Tells whether GitHub ended the job because no hosted runner took it."""
    return not job["runner_id"] and any(
        note["message"].startswith(NO_MACHINE) for note in api(f"repos/{repo}/check-runs/{job['id']}/annotations"))


def is_awaited(repo: str, run: dict[str, Any]) -> bool:
    """Tells whether the commit of the run is still that of its branch or tag, or the head of an open pull request."""
    # Only a push is compared with a ref of the repository, because a push needs write access. The author of a pull
    # request chooses the name of its branch.
    if run["event"] == "push":
        # A run for a tag has the name of the tag in head_branch. This request accepts the name of a branch or a tag.
        return api(f"repos/{repo}/commits/{run['head_branch']}")["sha"] == run["head_sha"]
    owner = run["head_repository"]["owner"]
    if owner is None:
        # The account has been removed, and its pull requests are closed.
        return False
    # GitHub finds no pull request by the commit alone when the commit is in a fork.
    head = f"{owner['login']}:{run['head_branch']}"
    pulls = api(f"repos/{repo}/pulls", "-X", "GET", "-f", "state=open", "-f", f"head={head}")
    return any(pull["head"]["sha"] == run["head_sha"] for pull in pulls)


def main(arguments: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Restarts the jobs that GitHub ended for lack of a machine.")
    parser.add_argument("--repo", required=True, help="owner/name")
    parser.add_argument("--run-id", type=int, required=True)
    parser.add_argument("--attempt", type=int, help="the attempt that has ended (default: the last one)")
    parser.add_argument("--dry-run", action="store_true", help="decide as if the attempt had just ended, restart nothing")
    options = parser.parse_args(arguments)

    path = f"repos/{options.repo}/actions/runs/{options.run_id}"
    run = api(path)
    attempt = options.attempt or run["run_attempt"]
    jobs = api(f"{path}/attempts/{attempt}/jobs?per_page=100")["jobs"]
    stopped = [job for job in jobs if job["conclusion"] not in ("success", "skipped")]
    others = [job for job in stopped if not got_no_machine(options.repo, job)]

    # The names of the jobs come from the pull request, so the log of this privileged run gets their links instead.
    if not stopped:
        reason = "every job passed"
    elif others:
        reason = "these jobs did not end for lack of a machine: " + ", ".join(job["html_url"] for job in others)
    elif not is_awaited(options.repo, run):
        reason = "nobody waits for this commit anymore"
    elif attempt >= MAX_ATTEMPTS:
        reason = f"{attempt} attempts found no machine, so a person has to decide"
    elif not options.dry_run and (run["run_attempt"], run["status"]) != (attempt, "completed"):
        reason = "somebody has restarted the run already"
    else:
        print("No machine took these jobs, restarting them: " + ", ".join(job["html_url"] for job in stopped))
        if not options.dry_run:
            # In spite of its name, this also restarts the jobs that ended as cancelled. GitHub does not document it.
            api(f"{path}/rerun-failed-jobs", "-X", "POST")
        return 0

    print(f"Not restarted: {reason}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
