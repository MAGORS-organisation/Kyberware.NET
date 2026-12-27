#!/usr/bin/env python3
"""Decides whether a change can affect the kyberware CLI, so that ci.yml asks for a Mac only when there is
something to check on it.

Standard input is the output of `git diff --name-only --no-renames -z`. Standard output is one line for
$GITHUB_OUTPUT, affected=true or affected=false; the files that decided it go to standard error.

GitHub counts a skipped job as a passed check, so a mistake here must cost a run and never a check: a file that
nobody classified counts as affected, and so does an empty list, which means that the comparison failed.
"""

from __future__ import annotations

import posixpath
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]

# The macOS jobs run these tests, and start the program they reference.
TEST_PROJECT = "tests/Kyberware.Cli.Tests/Kyberware.Cli.Tests.csproj"

# The parts of .github that the macOS jobs consist of.
JOB_FILES = {
    ".github/workflows/ci.yml",
    ".github/scripts/cli-affected.py",
    ".github/scripts/cli-package.py",
}

# Directories that no part of the CLI is built from.
UNRELATED = {".github", "deploy", "docs", "sdk"}

# Files of another project that the tests of the CLI contain, and that need no Mac. The tests compare each request of a
# command with the OpenAPI document. This comparison is the same on each operating system, and each pull request makes it
# on Linux and on Windows. A free Mac is rare on GitHub, so a change of the API alone does not ask for one.
SAME_ON_EACH_SYSTEM = {"src/Kyberware.Control/openapi/kyberware-control.json"}


def cli_projects(root: Path) -> set[str]:
    """Returns the directories of the CLI's test project and of every project it references, directly or not."""
    directories: set[str] = set()
    queue = [TEST_PROJECT]
    while queue:
        project = queue.pop()
        directory = posixpath.dirname(project)
        if directory in directories:
            continue
        directories.add(directory)
        text = (root / project).read_text(encoding="utf-8-sig")
        for reference in re.findall(r'<ProjectReference\s[^>]*?Include="([^"]+)"', text):
            queue.append(posixpath.normpath(posixpath.join(directory, reference.replace("\\", "/"))))
    return directories


def affects_cli(path: str, projects: set[str]) -> bool:
    """Tells whether a change of one file can change what the macOS jobs see."""
    if path in SAME_ON_EACH_SYSTEM:
        return False
    parts = path.split("/")
    if len(parts) == 1:
        # Build settings, package versions, the SDK version, the licence in the archives. Not the documents.
        return not path.endswith(".md")
    if parts[0] in ("src", "tests") and len(parts) > 2:
        return "/".join(parts[:2]) in projects
    return path in JOB_FILES or parts[0] not in UNRELATED


def main() -> int:
    paths = [path for path in sys.stdin.buffer.read().decode("utf-8", "replace").split("\0") if path]
    projects = cli_projects(ROOT)
    affecting = [path for path in paths if affects_cli(path, projects)]
    print(f"{len(affecting)} of {len(paths)} changed files can affect the CLI", *affecting[:20], sep="\n  ", file=sys.stderr)
    print("affected=" + ("true" if affecting or not paths else "false"))
    return 0


if __name__ == "__main__":
    sys.exit(main())
