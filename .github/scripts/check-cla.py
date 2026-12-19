#!/usr/bin/env python3
"""
Verify that every contributor to a pull request has signed the Kyberware CLA (CLA.md).

Security invariants:
  - Always load .github/cla-signers.json from the protected base branch checkout, never from an
    untrusted fork head.
  - Match exempt bots by BOTH login and immutable numeric GitHub user ID + user.type == "Bot".
  - Match pre-recorded signers by BOTH login and immutable numeric GitHub user ID.
  - Match PR comment signatures by exact standalone declaration line AND comment.user.id == author.id.
  - Fail closed on unlinked git commit emails (author == null), except for trusted project git emails
    (e.g. dev@kyberware.net) when the pull request itself was opened by a verified maintainer.
  - Fail closed on unrecognized Co-authored-by trailers unless matched to a verified signer or to an
    exempt bot (both id and login of its id+login[bot]@users.noreply.github.com address).
"""

from __future__ import annotations

import argparse
import json
import os
import re
import sys
import urllib.error
import urllib.parse
import urllib.request
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Protocol

GITHUB_WEB_FLOW_ID = 19864447
DEFAULT_PHRASE = "I have read the CLA Document and I hereby sign the CLA"
REVOCATION_PHRASE = "I revoke my CLA"

CO_AUTHOR_RE = re.compile(
    r"^\s*Co-authored-by:\s*(?P<name>[^<\r\n]+?)\s*<(?P<email>[^>\s]+)>\s*$",
    re.IGNORECASE | re.MULTILINE,
)
NOREPLY_ID_LOGIN_RE = re.compile(
    r"^(?P<id>\d+)\+(?P<login>[A-Za-z0-9](?:[A-Za-z0-9]|-(?=[A-Za-z0-9])){0,38})@users\.noreply\.github\.com$",
    re.IGNORECASE,
)
NOREPLY_LOGIN_RE = re.compile(
    r"^(?P<login>[A-Za-z0-9](?:[A-Za-z0-9]|-(?=[A-Za-z0-9])){0,38})@users\.noreply\.github\.com$",
    re.IGNORECASE,
)
# GitHub App bots, e.g. 49699333+dependabot[bot]@users.noreply.github.com. The resolved user still
# passes only if the roster lists exactly this id and login as an exempt bot.
NOREPLY_ID_BOT_RE = re.compile(
    r"^(?P<id>\d+)\+(?P<login>[A-Za-z0-9](?:[A-Za-z0-9]|-(?=[A-Za-z0-9])){0,38}\[bot\])@users\.noreply\.github\.com$",
    re.IGNORECASE,
)


class GitHubClient(Protocol):
    def get_pull(self, repo: str, pr_number: int) -> dict[str, Any]: ...
    def list_pull_commits(self, repo: str, pr_number: int) -> list[dict[str, Any]]: ...
    def list_issue_comments(self, repo: str, pr_number: int) -> list[dict[str, Any]]: ...
    def get_user_by_login(self, login: str) -> dict[str, Any] | None: ...
    def find_prior_repo_signature(self, repo: str, uid: int, login: str, phrase: str) -> str | None: ...


class RestGitHubClient:
    def __init__(self, token: str, api_url: str = "https://api.github.com") -> None:
        self._token = token
        self._api_url = api_url.rstrip("/")

    def request_json(
        self,
        method: str,
        path_or_url: str,
        payload: dict[str, Any] | None = None,
    ) -> tuple[Any, dict[str, str]]:
        url = (
            path_or_url
            if path_or_url.startswith("https://") or path_or_url.startswith("http://")
            else f"{self._api_url}/{path_or_url.lstrip('/')}"
        )
        body = None if payload is None else json.dumps(payload).encode("utf-8")
        headers = {
            "Accept": "application/vnd.github+json",
            "Authorization": f"Bearer {self._token}",
            "X-GitHub-Api-Version": "2022-11-28",
            "User-Agent": "kyberware-cla-check/1.0",
        }
        if body is not None:
            headers["Content-Type"] = "application/json"
        req = urllib.request.Request(url, data=body, headers=headers, method=method)
        with urllib.request.urlopen(req, timeout=30) as resp:
            raw = resp.read().decode("utf-8")
            data = json.loads(raw) if raw.strip() else None
            resp_headers = {k.lower(): v for k, v in resp.headers.items()}
            return data, resp_headers

    def paginate(self, path: str) -> list[dict[str, Any]]:
        sep = "&" if "?" in path else "?"
        next_url: str | None = f"{path}{sep}per_page=100"
        items: list[dict[str, Any]] = []
        while next_url is not None:
            data, headers = self.request_json("GET", next_url)
            if isinstance(data, list):
                items.extend(data)
            next_url = _parse_next_link(headers.get("link", ""))
        return items

    def get_pull(self, repo: str, pr_number: int) -> dict[str, Any]:
        data, _ = self.request_json("GET", f"/repos/{repo}/pulls/{pr_number}")
        return data

    def list_pull_commits(self, repo: str, pr_number: int) -> list[dict[str, Any]]:
        return self.paginate(f"/repos/{repo}/pulls/{pr_number}/commits")

    def list_issue_comments(self, repo: str, pr_number: int) -> list[dict[str, Any]]:
        return self.paginate(f"/repos/{repo}/issues/{pr_number}/comments")

    def get_user_by_login(self, login: str) -> dict[str, Any] | None:
        encoded = urllib.parse.quote(login, safe="")
        try:
            data, _ = self.request_json("GET", f"/users/{encoded}")
            return data if isinstance(data, dict) else None
        except urllib.error.HTTPError as exc:
            if exc.code == 404:
                return None
            raise

    def find_prior_repo_signature(self, repo: str, uid: int, login: str, phrase: str) -> str | None:
        query = urllib.parse.quote(f'repo:{repo} is:pr commenter:{login} "{phrase}"', safe="")
        try:
            data, _ = self.request_json("GET", f"/search/issues?q={query}&sort=updated&order=desc&per_page=5")
        except (urllib.error.URLError, TimeoutError):
            return None
        items = (data or {}).get("items") or []
        for item in items:
            pr_num = item.get("number")
            if not isinstance(pr_num, int):
                continue
            try:
                pr_comments = self.list_issue_comments(repo, pr_num)
            except (urllib.error.URLError, TimeoutError):
                continue
            found = signed_user_ids_from_comments(pr_comments, phrase).get(uid)
            if found:
                return found
        return None


def _parse_next_link(link_header: str) -> str | None:
    if not link_header:
        return None
    for part in link_header.split(","):
        section = part.strip()
        if 'rel="next"' in section:
            match = re.search(r"<([^>]+)>", section)
            if match:
                return match.group(1)
    return None


@dataclass(frozen=True)
class Roster:
    cla_version: str
    cla_document: str
    signature_phrase: str
    exempt_bots: dict[int, str]
    signers_by_id: dict[int, dict[str, Any]]
    maintainer_ids: frozenset[int]
    trusted_maintainer_emails: frozenset[str]

    @staticmethod
    def load(path: Path) -> "Roster":
        raw = json.loads(path.read_text(encoding="utf-8"))
        exempt_bots: dict[int, str] = {}
        for entry in raw.get("exempt_bots", []):
            exempt_bots[int(entry["id"])] = str(entry["login"]).lower()

        signers_by_id: dict[int, dict[str, Any]] = {}
        maintainer_ids: set[int] = set()
        for entry in raw.get("signers", []):
            uid = int(entry["id"])
            signers_by_id[uid] = entry
            if str(entry.get("kind", "")).lower() == "maintainer":
                maintainer_ids.add(uid)

        trusted_emails = frozenset(
            str(e).strip().lower() for e in raw.get("trusted_git_emails_for_maintainers", []) if str(e).strip()
        )
        return Roster(
            cla_version=str(raw.get("cla_version", "1.0")),
            cla_document=str(raw.get("cla_document", "CLA.md")),
            signature_phrase=str(raw.get("signature_phrase", DEFAULT_PHRASE)).strip(),
            exempt_bots=exempt_bots,
            signers_by_id=signers_by_id,
            maintainer_ids=frozenset(maintainer_ids),
            trusted_maintainer_emails=trusted_emails,
        )


@dataclass(frozen=True)
class ContributorStatus:
    display: str
    ok: bool
    reason: str


@dataclass(frozen=True)
class EvaluationResult:
    passed: bool
    statuses: list[ContributorStatus]
    unsigned_logins: list[str]
    unlinked_commits: list[str]


def comment_carries_valid_signature(body: str, phrase: str) -> tuple[bool, bool]:
    norm_phrase = phrase.strip()
    signed = False
    revoked = False
    for raw_line in (body or "").splitlines():
        cleaned = raw_line.strip()
        if cleaned == norm_phrase:
            signed = True
        if cleaned.lower() == REVOCATION_PHRASE.lower():
            revoked = True
    return signed, revoked


def signed_user_ids_from_comments(comments: list[dict[str, Any]], phrase: str) -> dict[int, str]:
    """
    Map GitHub user.id -> comment html_url for users whose latest CLA action on the PR is a valid signature.
    """
    active: dict[int, str] = {}
    for comment in comments:
        user = comment.get("user")
        if not isinstance(user, dict) or user.get("type") != "User":
            continue
        uid = user.get("id")
        if not isinstance(uid, int):
            continue
        body = str(comment.get("body") or "")
        signed, revoked = comment_carries_valid_signature(body, phrase)
        if revoked:
            active.pop(uid, None)
        elif signed:
            active[uid] = str(comment.get("html_url") or "PR comment")
    return active


def is_verified_bot(user: dict[str, Any], roster: Roster) -> bool:
    uid = user.get("id")
    login = str(user.get("login") or "").lower()
    utype = str(user.get("type") or "")
    return isinstance(uid, int) and utype == "Bot" and roster.exempt_bots.get(uid) == login


def is_recorded_signer(user: dict[str, Any], roster: Roster) -> bool:
    uid = user.get("id")
    login = str(user.get("login") or "").lower()
    if not isinstance(uid, int) or uid not in roster.signers_by_id:
        return False
    expected_login = str(roster.signers_by_id[uid].get("login") or "").lower()
    return expected_login == login


def is_verified_maintainer(user: dict[str, Any], roster: Roster) -> bool:
    uid = user.get("id")
    return is_recorded_signer(user, roster) and isinstance(uid, int) and uid in roster.maintainer_ids


def evaluate_pull_request(
    roster: Roster,
    pull: dict[str, Any],
    commits: list[dict[str, Any]],
    comments: list[dict[str, Any]],
    client: GitHubClient | None = None,
    repo: str = "",
) -> EvaluationResult:
    comment_signatures = signed_user_ids_from_comments(comments, roster.signature_phrase)

    pr_user = pull.get("user")
    if not isinstance(pr_user, dict) or not isinstance(pr_user.get("id"), int):
        return EvaluationResult(
            passed=False,
            statuses=[ContributorStatus("<unknown-pr-author>", False, "Pull request author has no GitHub user ID.")],
            unsigned_logins=[],
            unlinked_commits=[],
        )

    pr_opened_by_maintainer = is_verified_maintainer(pr_user, roster)

    required_users: dict[int, dict[str, Any]] = {int(pr_user["id"]): pr_user}
    statuses: list[ContributorStatus] = []
    unlinked_commits: list[str] = []

    if not commits:
        statuses.append(ContributorStatus("<commits>", False, "Pull request contains zero commits."))
        return EvaluationResult(False, statuses, [], unlinked_commits)

    for item in commits:
        sha = str(item.get("sha") or "")[:12]
        commit_meta = item.get("commit") or {}
        git_author = commit_meta.get("author") or {}
        git_email = str(git_author.get("email") or "").strip().lower()
        message = str(commit_meta.get("message") or "")

        gh_author = item.get("author")
        gh_committer = item.get("committer")

        if isinstance(gh_author, dict) and isinstance(gh_author.get("id"), int):
            required_users[int(gh_author["id"])] = gh_author
        else:
            if pr_opened_by_maintainer and git_email in roster.trusted_maintainer_emails:
                statuses.append(
                    ContributorStatus(
                        f"commit {sha} ({git_email})",
                        True,
                        f"Trusted maintainer release identity submitted by @{pr_user.get('login')}",
                    )
                )
            else:
                reason = (
                    f"Commit {sha} ({git_email or 'missing email'}) is not linked to a GitHub account. "
                    "Add the commit email to your GitHub account settings and push again."
                )
                statuses.append(ContributorStatus(f"commit {sha}", False, reason))
                unlinked_commits.append(sha)

        if (
            isinstance(gh_committer, dict)
            and isinstance(gh_committer.get("id"), int)
            and int(gh_committer["id"]) != GITHUB_WEB_FLOW_ID
        ):
            required_users[int(gh_committer["id"])] = gh_committer

        for match in CO_AUTHOR_RE.finditer(message):
            co_email = match.group("email").strip().lower()
            co_name = match.group("name").strip()
            if pr_opened_by_maintainer and co_email in roster.trusted_maintainer_emails:
                continue

            resolved_user: dict[str, Any] | None = None
            m_bot = NOREPLY_ID_BOT_RE.match(co_email)
            m_id = NOREPLY_ID_LOGIN_RE.match(co_email)
            m_login = NOREPLY_LOGIN_RE.match(co_email)
            if m_bot:
                resolved_user = {
                    "id": int(m_bot.group("id")),
                    "login": m_bot.group("login"),
                    "type": "Bot",
                }
            elif m_id:
                resolved_user = {
                    "id": int(m_id.group("id")),
                    "login": m_id.group("login"),
                    "type": "User",
                }
            elif m_login and client is not None:
                resolved_user = client.get_user_by_login(m_login.group("login"))

            if resolved_user is not None and isinstance(resolved_user.get("id"), int):
                required_users[int(resolved_user["id"])] = resolved_user
            else:
                statuses.append(
                    ContributorStatus(
                        f"co-author {co_name} <{co_email}> ({sha})",
                        False,
                        "Co-author could not be matched to a GitHub user ID (`id+login@users.noreply.github.com`).",
                    )
                )
                unlinked_commits.append(sha)

    unsigned_logins: list[str] = []
    for uid, user in sorted(required_users.items(), key=lambda kv: str(kv[1].get("login") or "").lower()):
        login = str(user.get("login") or f"id:{uid}")
        if is_verified_bot(user, roster):
            statuses.append(ContributorStatus(f"@{login}", True, f"Exempt automation bot (id {uid})"))
        elif is_recorded_signer(user, roster):
            kind = str(roster.signers_by_id[uid].get("kind") or "signer")
            statuses.append(ContributorStatus(f"@{login}", True, f"Recorded in cla-signers.json ({kind}, id {uid})"))
        elif uid in comment_signatures:
            statuses.append(
                ContributorStatus(
                    f"@{login}",
                    True,
                    f"Signed in PR comment ({comment_signatures[uid]}, id {uid})",
                )
            )
        elif client is not None and repo and (
            prior := client.find_prior_repo_signature(repo, uid, login, roster.signature_phrase)
        ):
            statuses.append(
                ContributorStatus(
                    f"@{login}",
                    True,
                    f"Signed in prior repository PR comment ({prior}, id {uid})",
                )
            )
        else:
            statuses.append(ContributorStatus(f"@{login}", False, "CLA signature missing"))
            unsigned_logins.append(login)

    passed = all(s.ok for s in statuses)
    return EvaluationResult(
        passed=passed,
        statuses=statuses,
        unsigned_logins=unsigned_logins,
        unlinked_commits=unlinked_commits,
    )


def render_summary(result: EvaluationResult, roster: Roster, repo: str, base_ref: str) -> str:
    cla_url = f"https://github.com/{repo}/blob/{base_ref}/{roster.cla_document}"
    lines = [
        f"## Kyberware CLA Check — {'Passed' if result.passed else 'Action Required'}",
        "",
        "| Contributor / Commit | Status | Details |",
        "|---|---|---|",
    ]
    for st in result.statuses:
        badge = "PASS" if st.ok else "MISSING"
        lines.append(f"| `{st.display}` | **{badge}** | {st.reason} |")

    if not result.passed:
        lines.extend(
            [
                "",
                "### How to sign the CLA",
                "",
                f"1. Read the [Kyberware Contributor License Agreement (`{roster.cla_document}`)]({cla_url}).",
                "2. Post a comment on this pull request from each unsigned GitHub account containing the exact line:",
                "",
                "```text",
                roster.signature_phrase,
                "```",
            ]
        )
        if result.unsigned_logins:
            mentions = ", ".join(f"`@{u}`" for u in result.unsigned_logins)
            lines.append(f"\nUnsigned GitHub account(s): {mentions}")
        if result.unlinked_commits:
            commits_str = ", ".join(f"`{c}`" for c in sorted(set(result.unlinked_commits)))
            lines.append(
                f"\nUnlinked commit(s): {commits_str} — associate your git commit email with your GitHub account."
            )
    return "\n".join(lines) + "\n"


def cmd_check(args: argparse.Namespace) -> int:
    roster = Roster.load(Path(args.signers))
    client = RestGitHubClient(token=args.token, api_url=args.api_url)
    pull = client.get_pull(args.repo, args.pr)
    commits = client.list_pull_commits(args.repo, args.pr)
    comments = client.list_issue_comments(args.repo, args.pr)

    result = evaluate_pull_request(roster, pull, commits, comments, client=client, repo=args.repo)
    base_ref = str((pull.get("base") or {}).get("ref") or "develop")
    summary = render_summary(result, roster, args.repo, base_ref)

    print(summary)
    summary_path = os.environ.get("GITHUB_STEP_SUMMARY")
    if summary_path:
        with open(summary_path, "a", encoding="utf-8") as handle:
            handle.write(summary)

    return 0 if result.passed else 1


def cmd_rerun(args: argparse.Namespace) -> int:
    client = RestGitHubClient(token=args.token, api_url=args.api_url)
    pull = client.get_pull(args.repo, args.pr)
    if str(pull.get("state") or "") != "open":
        print(f"PR #{args.pr} is not open; skipping CLA rerun.")
        return 0

    head_sha = str((pull.get("head") or {}).get("sha") or "")
    if not head_sha:
        print("PR head SHA missing; skipping.")
        return 0

    data, _ = client.request_json(
        "GET",
        f"/repos/{args.repo}/actions/workflows/cla.yml/runs?event=pull_request&head_sha={urllib.parse.quote(head_sha)}",
    )
    runs = (data or {}).get("workflow_runs") or []
    for run in runs:
        run_id = run.get("id")
        status = run.get("status")
        conclusion = run.get("conclusion")
        if status == "completed" and conclusion != "success" and isinstance(run_id, int):
            client.request_json("POST", f"/repos/{args.repo}/actions/runs/{run_id}/rerun")
            print(f"Triggered rerun of CLA workflow run {run_id} for head {head_sha}.")
            return 0

    print(f"No failed completed CLA run found for head {head_sha}; nothing to rerun.")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description="Kyberware CLA verifier")
    sub = parser.add_subparsers(dest="command", required=True)

    check_p = sub.add_parser("check", help="Evaluate CLA compliance for a pull request")
    check_p.add_argument("--repo", default=os.environ.get("GITHUB_REPOSITORY", ""))
    check_p.add_argument("--pr", type=int, default=int(os.environ.get("PR_NUMBER", "0") or "0"))
    check_p.add_argument("--signers", required=True)
    check_p.add_argument("--token", default=os.environ.get("GITHUB_TOKEN", ""))
    check_p.add_argument("--api-url", default=os.environ.get("GITHUB_API_URL", "https://api.github.com"))

    rerun_p = sub.add_parser("rerun", help="Rerun failed CLA check run after a signature comment")
    rerun_p.add_argument("--repo", default=os.environ.get("GITHUB_REPOSITORY", ""))
    rerun_p.add_argument("--pr", type=int, default=int(os.environ.get("PR_NUMBER", "0") or "0"))
    rerun_p.add_argument("--token", default=os.environ.get("GITHUB_TOKEN", ""))
    rerun_p.add_argument("--api-url", default=os.environ.get("GITHUB_API_URL", "https://api.github.com"))

    args = parser.parse_args()
    if not args.repo or args.pr <= 0 or not args.token:
        print("Missing --repo, --pr, or GITHUB_TOKEN.", file=sys.stderr)
        return 2

    if args.command == "check":
        return cmd_check(args)
    return cmd_rerun(args)


if __name__ == "__main__":
    sys.exit(main())
