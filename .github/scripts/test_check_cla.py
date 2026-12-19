#!/usr/bin/env python3
"""Unit tests for .github/scripts/check-cla.py."""

from __future__ import annotations

import importlib.util
import sys
import unittest
from pathlib import Path

SCRIPT_PATH = Path(__file__).resolve().parent / "check-cla.py"
SPEC = importlib.util.spec_from_file_location("check_cla", SCRIPT_PATH)
assert SPEC is not None and SPEC.loader is not None
check_cla = importlib.util.module_from_spec(SPEC)
sys.modules["check_cla"] = check_cla
SPEC.loader.exec_module(check_cla)

SIGNERS_PATH = Path(__file__).resolve().parent.parent / "cla-signers.json"


class FakeClient:
    def __init__(
        self,
        users: dict[str, dict[str, object]] | None = None,
        prior: dict[int, str] | None = None,
    ) -> None:
        self._users = {k.lower(): v for k, v in (users or {}).items()}
        self._prior = prior or {}

    def get_user_by_login(self, login: str) -> dict[str, object] | None:
        return self._users.get(login.lower())

    def find_prior_repo_signature(self, repo: str, uid: int, login: str, phrase: str) -> str | None:
        return self._prior.get(uid)


class CheckClaTests(unittest.TestCase):
    def setUp(self) -> None:
        self.roster = check_cla.Roster.load(SIGNERS_PATH)

    def test_maintainer_with_release_git_identity_passes(self) -> None:
        pull = {"user": {"id": 45663590, "login": "PRAESTAR", "type": "User"}}
        commits = [
            {
                "sha": "9448e0c123456",
                "commit": {"author": {"email": "dev@kyberware.net"}, "message": "fix: release prep"},
                "author": None,
                "committer": None,
            }
        ]
        result = check_cla.evaluate_pull_request(self.roster, pull, commits, comments=[])
        self.assertTrue(result.passed)

    def test_external_user_spoofing_maintainer_git_email_fails(self) -> None:
        pull = {"user": {"id": 999999, "login": "mallory", "type": "User"}}
        commits = [
            {
                "sha": "deadbeef1234",
                "commit": {"author": {"email": "dev@kyberware.net"}, "message": "spoofed author"},
                "author": None,
                "committer": None,
            }
        ]
        comments = [
            {
                "user": {"id": 999999, "login": "mallory", "type": "User"},
                "body": "I have read the CLA Document and I hereby sign the CLA",
                "html_url": "https://github.com/example/pull/1#issuecomment-1",
            }
        ]
        result = check_cla.evaluate_pull_request(self.roster, pull, commits, comments)
        self.assertFalse(result.passed)
        self.assertIn("deadbeef1234", result.unlinked_commits)

    def test_dependabot_passes_and_spoofed_bot_id_fails(self) -> None:
        bot = {"id": 49699333, "login": "dependabot[bot]", "type": "Bot"}
        web_flow = {"id": 19864447, "login": "web-flow", "type": "User"}
        pull = {"user": bot}
        commits = [
            {
                "sha": "111122223333",
                "commit": {"author": {"email": "49699333+dependabot[bot]@users.noreply.github.com"}, "message": "bump"},
                "author": bot,
                "committer": web_flow,
            }
        ]
        self.assertTrue(check_cla.evaluate_pull_request(self.roster, pull, commits, []).passed)

        spoof = {"id": 12345, "login": "dependabot[bot]", "type": "User"}
        bad = check_cla.evaluate_pull_request(
            self.roster,
            {"user": spoof},
            [{"sha": "aaaa", "commit": {"author": {"email": "x@y"}, "message": "m"}, "author": spoof, "committer": spoof}],
            [],
        )
        self.assertFalse(bad.passed)

    def test_exempt_bot_co_author_trailer_passes(self) -> None:
        # A squash merge of a Dependabot pull request that a maintainer updated adds these trailers.
        maintainer = {"id": 45663590, "login": "PRAESTAR", "type": "User"}
        bot = {"id": 49699333, "login": "dependabot[bot]", "type": "Bot"}
        web_flow = {"id": 19864447, "login": "web-flow", "type": "User"}
        commits = [
            {
                "sha": "96d6e6b5f275",
                "commit": {
                    "author": {"email": "49699333+dependabot[bot]@users.noreply.github.com"},
                    "message": (
                        "build(deps): bump the web-sdk-minor-patch group (#1)\n\n"
                        "Signed-off-by: dependabot[bot] <support@github.com>\n"
                        "Co-authored-by: dependabot[bot] <49699333+dependabot[bot]@users.noreply.github.com>\n"
                        "Co-authored-by: Matej Langsfeld <45663590+PRAESTAR@users.noreply.github.com>"
                    ),
                },
                "author": bot,
                "committer": web_flow,
            }
        ]
        result = check_cla.evaluate_pull_request(self.roster, {"user": maintainer}, commits, [])
        self.assertTrue(result.passed)
        self.assertEqual(result.unlinked_commits, [])

    def test_co_author_trailer_naming_a_bot_outside_the_roster_fails(self) -> None:
        maintainer = {"id": 45663590, "login": "PRAESTAR", "type": "User"}
        for email in (
            "12345+evil[bot]@users.noreply.github.com",
            "12345+dependabot[bot]@users.noreply.github.com",
            "49699333+renovate[bot]@users.noreply.github.com",
        ):
            with self.subTest(email=email):
                commits = [
                    {
                        "sha": "badc0ffee000",
                        "commit": {
                            "author": {"email": "dev@kyberware.net"},
                            "message": f"chore: work\n\nCo-authored-by: Bot <{email}>",
                        },
                        "author": maintainer,
                        "committer": maintainer,
                    }
                ]
                result = check_cla.evaluate_pull_request(self.roster, {"user": maintainer}, commits, [])
                self.assertFalse(result.passed)

    def test_external_contributor_requires_exact_comment_from_same_user_id(self) -> None:
        alice = {"id": 700001, "login": "alice", "type": "User"}
        bob = {"id": 700002, "login": "bob", "type": "User"}
        pull = {"user": alice}
        commits = [
            {
                "sha": "abcdef012345",
                "commit": {"author": {"email": "alice@example.com"}, "message": "feat: add widget"},
                "author": alice,
                "committer": alice,
            }
        ]
        # Unsigned initially
        r1 = check_cla.evaluate_pull_request(self.roster, pull, commits, [])
        self.assertFalse(r1.passed)
        self.assertEqual(r1.unsigned_logins, ["alice"])

        # Someone else signing does not sign for Alice
        bob_comment = [
            {
                "user": bob,
                "body": "I have read the CLA Document and I hereby sign the CLA",
                "html_url": "https://github.com/example/pull/2#issuecomment-1",
            }
        ]
        self.assertFalse(check_cla.evaluate_pull_request(self.roster, pull, commits, bob_comment).passed)

        # Quoted phrase inside markdown quote does NOT count as a signature
        quoted = [
            {
                "user": alice,
                "body": "> I have read the CLA Document and I hereby sign the CLA",
                "html_url": "https://github.com/example/pull/2#issuecomment-2",
            }
        ]
        self.assertFalse(check_cla.evaluate_pull_request(self.roster, pull, commits, quoted).passed)

        # Alice signs with exact standalone line
        signed = [
            {
                "user": alice,
                "body": "Thanks!\n\nI have read the CLA Document and I hereby sign the CLA\n",
                "html_url": "https://github.com/example/pull/2#issuecomment-3",
            }
        ]
        self.assertTrue(check_cla.evaluate_pull_request(self.roster, pull, commits, signed).passed)

        # Subsequent revocation invalidates prior signature
        revoked = signed + [
            {
                "user": alice,
                "body": "I revoke my CLA",
                "html_url": "https://github.com/example/pull/2#issuecomment-4",
            }
        ]
        self.assertFalse(check_cla.evaluate_pull_request(self.roster, pull, commits, revoked).passed)

    def test_co_author_must_also_sign(self) -> None:
        alice = {"id": 700001, "login": "alice", "type": "User"}
        bob = {"id": 700002, "login": "bob", "type": "User"}
        pull = {"user": alice}
        commits = [
            {
                "sha": "cafebabe0001",
                "commit": {
                    "author": {"email": "alice@example.com"},
                    "message": "feat: pair work\n\nCo-authored-by: Bob <700002+bob@users.noreply.github.com>",
                },
                "author": alice,
                "committer": alice,
            }
        ]
        alice_only = [
            {
                "user": alice,
                "body": "I have read the CLA Document and I hereby sign the CLA",
            }
        ]
        r_partial = check_cla.evaluate_pull_request(self.roster, pull, commits, alice_only)
        self.assertFalse(r_partial.passed)
        self.assertEqual(r_partial.unsigned_logins, ["bob"])

        both = alice_only + [
            {
                "user": bob,
                "body": "I have read the CLA Document and I hereby sign the CLA",
            }
        ]
        self.assertTrue(check_cla.evaluate_pull_request(self.roster, pull, commits, both).passed)

    def test_returning_contributor_with_prior_repo_signature_passes(self) -> None:
        alice = {"id": 700001, "login": "alice", "type": "User"}
        pull = {"user": alice}
        commits = [
            {
                "sha": "123456789abc",
                "commit": {"author": {"email": "alice@example.com"}, "message": "fix: typo"},
                "author": alice,
                "committer": alice,
            }
        ]
        client = FakeClient(prior={700001: "https://github.com/example/pull/1#issuecomment-99"})
        res = check_cla.evaluate_pull_request(
            self.roster,
            pull,
            commits,
            comments=[],
            client=client,
            repo="MAGORS-organisation/Kyberware.NET",
        )
        self.assertTrue(res.passed)


if __name__ == "__main__":
    unittest.main()
