#!/usr/bin/env python3
"""Unit tests for .github/scripts/cli-affected.py."""

from __future__ import annotations

import importlib.util
import posixpath
import re
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

SCRIPT_PATH = Path(__file__).resolve().parent / "cli-affected.py"
SPEC = importlib.util.spec_from_file_location("cli_affected", SCRIPT_PATH)
assert SPEC is not None and SPEC.loader is not None
cli_affected = importlib.util.module_from_spec(SPEC)
sys.modules["cli_affected"] = cli_affected
SPEC.loader.exec_module(cli_affected)


def decide(*paths: str) -> str:
    """Runs the script as ci.yml does and returns the line it writes for $GITHUB_OUTPUT."""
    result = subprocess.run(
        [sys.executable, str(SCRIPT_PATH)], input="".join(f"{path}\0" for path in paths).encode(),
        capture_output=True, check=True)
    return result.stdout.decode().strip()


class DecisionTests(unittest.TestCase):
    def test_changes_the_cli_is_built_from(self) -> None:
        for path in (
            "src/Kyberware.Cli/Credentials/MacKeychainStore.cs",
            "src/Kyberware.Domain/Contracts/AdminContracts.cs",
            "tests/Kyberware.Cli.Tests/Commands/LoginCommandTests.cs",
            "tests/Directory.Build.props",
            "Directory.Build.props",
            "Directory.Packages.props",
            "global.json",
            "LICENSE",
            ".github/workflows/ci.yml",
            ".github/scripts/cli-package.py",
            ".github/scripts/cli-affected.py",
        ):
            with self.subTest(path=path):
                self.assertEqual("affected=true", decide("docs/arch.md", path))

    def test_changes_the_cli_does_not_see(self) -> None:
        self.assertEqual("affected=false", decide(
            "README.md",
            "CHANGELOG.md",
            "docs/cli.md",
            "deploy/docker-compose.yml",
            "sdk/web/package.json",
            "src/Kyberware.Control/Features/Attribution/ResolveInstall.cs",
            "src/Kyberware.Control/openapi/kyberware-control.json",
            "src/Kyberware.Persistence.Fast/Telemetry/ClickEventBatchWriter.cs",
            "tests/Kyberware.UnitTests/Control/ResolveInstallTests.cs",
            "tests/load/run-on-compose.sh",
            ".github/workflows/security.yml",
        ))

    def test_what_nobody_classified_counts_as_affected(self) -> None:
        for path in ("tools/new.py", "src/Directory.Build.props", "NuGet.config", "Kyberware.Cli.sln"):
            with self.subTest(path=path):
                self.assertEqual("affected=true", decide(path))

    def test_a_project_whose_name_only_starts_like_the_cli_is_not_the_cli(self) -> None:
        self.assertEqual("affected=false", decide("src/Kyberware.Client/Client.cs"))

    def test_an_empty_list_is_a_failed_comparison(self) -> None:
        self.assertEqual("affected=true", decide())


class ProjectTests(unittest.TestCase):
    def test_references_are_followed_to_the_end(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            for project, references in {
                "tests/Kyberware.Cli.Tests/Kyberware.Cli.Tests.csproj": [r"..\..\src\Kyberware.Cli\Kyberware.Cli.csproj"],
                "src/Kyberware.Cli/Kyberware.Cli.csproj": [r"..\Kyberware.Domain\Kyberware.Domain.csproj", "../Kyberware.Crypto/Kyberware.Crypto.csproj"],
                "src/Kyberware.Domain/Kyberware.Domain.csproj": [],
                "src/Kyberware.Crypto/Kyberware.Crypto.csproj": [r"..\Kyberware.Domain\Kyberware.Domain.csproj"],
                "src/Kyberware.Control/Kyberware.Control.csproj": [],
            }.items():
                file = root / project
                file.parent.mkdir(parents=True)
                file.write_text(
                    "<Project>" + "".join(f'<ProjectReference Include="{reference}" />' for reference in references) + "</Project>",
                    encoding="utf-8")

            self.assertEqual(
                {"tests/Kyberware.Cli.Tests", "src/Kyberware.Cli", "src/Kyberware.Domain", "src/Kyberware.Crypto"},
                cli_affected.cli_projects(root))

    def test_each_file_that_the_cli_takes_from_another_project_is_decided(self) -> None:
        # The script follows only the references between projects. If this test fails, decide whether a change of the new
        # file needs a Mac: add it to JOB_FILES, or with a reason to SAME_ON_EACH_SYSTEM.
        root = cli_affected.ROOT
        projects = cli_affected.cli_projects(root)
        included = {
            posixpath.normpath(posixpath.join(directory, path.replace("\\", "/")))
            for directory in projects
            for project in (root / directory).glob("*.csproj")
            for path in re.findall(
                r'<(?!ProjectReference\b)\w+\s[^>]*?Include="(\.\.[^"]+)"', project.read_text(encoding="utf-8-sig"))
        }

        self.assertEqual(cli_affected.SAME_ON_EACH_SYSTEM, included - cli_affected.JOB_FILES)

    def test_the_repository_has_the_projects_the_script_starts_from(self) -> None:
        self.assertLessEqual(
            {"tests/Kyberware.Cli.Tests", "src/Kyberware.Cli", "src/Kyberware.Domain"},
            cli_affected.cli_projects(cli_affected.ROOT))


if __name__ == "__main__":
    unittest.main()
