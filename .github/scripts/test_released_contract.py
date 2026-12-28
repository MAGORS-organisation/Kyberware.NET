#!/usr/bin/env python3
"""Unit tests for .github/scripts/released-contract.sh."""

from __future__ import annotations

import os
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

SCRIPT_PATH = Path(__file__).resolve().parent / "released-contract.sh"
CONTRACT = "tests/Kyberware.ContractTests/Contracts/released"


class ReleasedContractTests(unittest.TestCase):
    def setUp(self) -> None:
        folder = tempfile.TemporaryDirectory(ignore_cleanup_errors=True)
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.origin = self.root / "origin"
        self.target = self.root / "target"
        self.origin.mkdir()
        self.git("init", "--quiet")

    def git(self, *arguments: str) -> None:
        identity = ("-c", "user.name=t", "-c", "user.email=t@example.com", "-c", "commit.gpgsign=false", "-c", "tag.gpgsign=false")
        subprocess.run(["git", *identity, *arguments], cwd=self.origin, check=True, capture_output=True)

    def release(self, version: str, *, contract: bool = True) -> None:
        """Makes a tag whose contract says from which release it is."""
        folder = self.origin / CONTRACT
        shutil.rmtree(folder, ignore_errors=True)
        (self.origin / "CHANGELOG.md").write_text(version, encoding="utf-8")
        if contract:
            folder.mkdir(parents=True)
            (folder / "version.txt").write_text(f"{version}\n", encoding="utf-8")
        self.git("add", "--all")
        self.git("commit", "--quiet", "--message", version)
        self.git("tag", f"v{version}")

    def run_script(self, *sections: str, repository: Path | None = None) -> subprocess.CompletedProcess[str]:
        """Runs the script in a source tree whose changelog has these releases, the newest one first."""
        bash = shutil.which("bash")
        assert bash is not None
        tree = self.root / "tree"
        script = tree / ".github" / "scripts" / SCRIPT_PATH.name
        script.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(SCRIPT_PATH, script)
        text = "".join(f"## [{version}] - 2027-01-01\n\nText.\n\n" for version in sections)
        (tree / "CHANGELOG.md").write_text(f"# Changelog\n\n## [Unreleased]\n\n{text}", encoding="utf-8", newline="\n")
        return subprocess.run(
            [bash, ".github/scripts/released-contract.sh", self.target.as_posix(), (repository or self.origin).as_posix()],
            cwd=tree,
            capture_output=True,
            text=True,
            encoding="utf-8",
            env={**os.environ, "GIT_TERMINAL_PROMPT": "0"},
            check=False,
        )

    def assert_contract(self, version: str | None, result: subprocess.CompletedProcess[str]) -> None:
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        file = self.target / "version.txt"
        self.assertEqual(file.read_text(encoding="utf-8").strip() if self.target.exists() else None, version)

    def test_before_the_first_stable_release_there_is_no_contract(self) -> None:
        self.release("1.0.0-a3", contract=False)
        self.assert_contract(None, self.run_script("1.0.0-a3", "1.0.0-a2"))

    def test_the_pull_request_of_a_release_compares_with_the_release_before(self) -> None:
        """Its section is in the changelog, but its tag does not exist."""
        self.release("1.0.0-a3", contract=False)
        self.assert_contract(None, self.run_script("1.0.0-b1", "1.0.0-a3"))
        self.release("1.0.0-b1")
        self.assert_contract("1.0.0-b1", self.run_script("1.0.0-b2", "1.0.0-b1", "1.0.0-a3"))

    def test_after_the_tag_its_own_contract_counts(self) -> None:
        self.release("1.0.0-b1")
        self.release("1.0.0-b2")
        self.assert_contract("1.0.0-b2", self.run_script("1.0.0-b2", "1.0.0-b1"))

    def test_a_tag_that_is_no_release_does_not_count(self) -> None:
        """The release workflow can stop after the tag. Such a version has no section."""
        self.release("1.0.0-b1")
        self.release("1.0.0-b2")
        self.assert_contract("1.0.0-b1", self.run_script("1.0.0-b1"))

    def test_a_version_with_the_same_start_is_a_different_one(self) -> None:
        self.release("1.0.0-RC1")
        self.assert_contract("1.0.0-RC1", self.run_script("1.0.0", "1.0.0-RC1"))

    def test_a_contract_that_cannot_be_read_is_an_error(self) -> None:
        self.release("1.0.0-b1")
        self.release("1.0.0-b2", contract=False)
        for name, sections, repository in (
            ("a tag without the folder", ("1.0.0-b2",), None),
            ("no tag of a release", ("1.0.0-b3",), None),
            ("no repository", ("1.0.0-b1",), self.root / "missing"),
        ):
            with self.subTest(name=name):
                result = self.run_script(*sections, repository=repository)
                self.assertNotEqual(result.returncode, 0, result.stdout + result.stderr)


if __name__ == "__main__":
    unittest.main()
