#!/usr/bin/env python3
"""Unit tests for .github/scripts/version-files.sh."""

from __future__ import annotations

import shutil
import subprocess
import tempfile
import unittest
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

SCRIPT_PATH = Path(__file__).resolve().parent / "version-files.sh"
OWNER = "example-owner"
REPO = "Example-Owner/Kyberware"
RELEASE = "1.0.0-a1"
IN_PROGRESS = "1.0.0-a2-dev"

# How a guide of an SDK and the notice of README.md write the stage. A stable version has none.
STAGES = {"a": (", an alpha", "Alpha "), "b": (", a beta", "Beta "), "R": (", an RC", "RC ")}

# Files that say what this tree builds: they carry the source version.
SOURCE_FILES = {
    "Directory.Build.props": "    <VersionPrefix>{core}</VersionPrefix>\n    <VersionSuffix>{pre}</VersionSuffix>\n",
    "deploy/docker/Dockerfile.edge": "ARG VERSION\nARG VERSION={version}\n",
    "deploy/docker/Dockerfile.control": "ARG VERSION\nARG VERSION={version}\n",
    "sdk/web/package.json": '{{"version": "{version}"}}\n',
    "sdk/web/package-lock.json": '{{"version": "{version}", "packages": {{"": {{"version": "{version}"}}}}}}\n',
    "sdk/web/src/index.ts": "export const VERSION = '{version}';\n",
    "sdk/android/gradle.properties": "kyberware.sdk.version={version}\n",
    "sdk/ios/Sources/KyberwareSDK/Kyberware.swift": '    public static let version = "{version}"\n',
}

# Files that say what to download: they carry the published release.
RELEASE_FILES = {
    "deploy/docker-compose.yml": (
        "# KYBERWARE_VERSION defaults to the exact release this file ships with ({version}).\n"
        "image: ghcr.io/example-owner/kyberware-edge:${{KYBERWARE_VERSION:-{version}}}\n"
        "image: ghcr.io/example-owner/kyberware-control:${{KYBERWARE_VERSION:-{version}}}\n"
    ),
    "deploy/.env.example": "KYBERWARE_VERSION={version}\n",
    "deploy/helm/kyberware/Chart.yaml": 'version: {version}\nappVersion: "{version}"\n',
    "deploy/helm/kyberware/values.yaml": (
        "repository: ghcr.io/example-owner/kyberware-edge\nrepository: ghcr.io/example-owner/kyberware-control\n"
    ),
    "deploy/helm/kyberware/values-production.yaml": '    tag: "{version}"\n',
    "sdk/web/README.md": (
        "Version `{version}`{stage}.\n"
        "curl -O https://example.com/releases/download/v{version}/x.tgz\n"
        "npm install ./magors-kyberware-web-{version}.tgz\n"
    ),
    "sdk/android/README.md": (
        "Version `{version}`{stage}.\n"
        "curl -O https://example.com/releases/download/v{version}/x.zip\n"
        "unzip kyberware-sdk-android-{version}-maven.zip\n"
        'implementation("net.kyberware:kyberware-sdk:{version}")\n'
    ),
    "sdk/ios/README.md": 'Version `{version}`{stage}.\n.package(url: "https://example.com", exact: "{version}"),\n',
    "README.md": (
        "> **NOTICE \u2014 {notice}Release (`{version}`):** An early preview.\n"
        "helm install oci://ghcr.io/example-owner/charts/kyberware --version {version}\n"
        "`0.9.0` works with the database of `{version}`.\n"
    ),
    "SECURITY.md": "Kyberware is in its pre-release phase (`{version}`).\n",
    "docs/cli.md": "version={version}\n$version = '{version}'\n",
    "docs/clickhouse-sync.md": "- A running Kyberware deployment (`{version}`) with PostgreSQL 16 or newer.\n",
    "CHANGELOG.md": (
        "## [Unreleased]\n\n## [{version}] - 2026-12-19\n\n## [0.9.0] - 2026-12-01\n\n"
        "[Unreleased]: https://github.com/Example-Owner/Kyberware/compare/v{version}...HEAD\n"
        "[{version}]: https://github.com/Example-Owner/Kyberware/releases/tag/v{version}\n"
    ),
}


def fill(template: str, version: str) -> str:
    core, _, pre = version.partition("-")
    stage, notice = STAGES.get(pre[:1], ("", ""))
    return template.format(version=version, core=core, pre=pre, stage=stage, notice=notice)


def write(root: Path, path: str, version: str) -> None:
    target = root / path
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_text(fill({**SOURCE_FILES, **RELEASE_FILES}[path], version), encoding="utf-8", newline="\n")


# The contract of the interfaces that a release keeps.
CONTRACT_FILE = "tests/Kyberware.ContractTests/Contracts/released/version.txt"


def run_script(
    arguments: tuple[str, ...],
    source: str,
    release: str,
    override: tuple[str, str] | None = None,
    edit: tuple[str, str, str] | None = None,
    contract: str | None = None,
) -> subprocess.CompletedProcess[str]:
    """Runs the script in a tree of its own.

    override is one (path, version) that differs from the rest, and edit is one (path, line, replacement) in a file. contract is
    the release that the contract belongs to.
    """
    bash = shutil.which("bash")
    assert bash is not None
    with tempfile.TemporaryDirectory() as directory:
        root = Path(directory)
        script = root / ".github" / "scripts" / SCRIPT_PATH.name
        script.parent.mkdir(parents=True)
        shutil.copyfile(SCRIPT_PATH, script)
        for path in SOURCE_FILES:
            write(root, path, source)
        for path in RELEASE_FILES:
            write(root, path, release)
        (root / CONTRACT_FILE).parent.mkdir(parents=True)
        (root / CONTRACT_FILE).write_text(f"{contract or release}\n", encoding="utf-8", newline="\n")
        if override is not None:
            write(root, *override)
        if edit is not None:
            path, line, replacement = edit
            text = (root / path).read_text(encoding="utf-8")
            assert text.count(line) == 1, line
            (root / path).write_text(text.replace(line, replacement), encoding="utf-8", newline="\n")
        return subprocess.run(
            [bash, ".github/scripts/version-files.sh", *arguments],
            cwd=root,
            capture_output=True,
            text=True,
            encoding="utf-8",
            check=False,
        )


class VersionFilesTests(unittest.TestCase):
    def assert_exit(self, expected: int, result: subprocess.CompletedProcess[str]) -> None:
        self.assertEqual(result.returncode, expected, result.stdout + result.stderr)

    def assert_each_fails(
        self, paths: list[str], version: str, arguments: tuple[str, ...], source: str, release: str
    ) -> None:
        """With version in one of the paths at a time, the script fails and names that file."""
        with ThreadPoolExecutor(max_workers=8) as pool:
            results = pool.map(lambda path: run_script(arguments, source, release, (path, version)), paths)
            for path, result in zip(paths, results, strict=True):
                with self.subTest(path=path):
                    self.assert_exit(1, result)
                    self.assertIn(f"::error file={path}::", result.stdout)

    def test_release_with_every_file_at_the_release_passes(self) -> None:
        self.assert_exit(0, run_script((RELEASE, OWNER, REPO), RELEASE, RELEASE))

    def test_release_with_one_source_file_behind_fails(self) -> None:
        self.assert_each_fails(list(SOURCE_FILES), "1.0.0-a9", (RELEASE, OWNER, REPO), RELEASE, RELEASE)

    def test_in_progress_sources_with_download_files_at_the_release_pass(self) -> None:
        self.assert_exit(0, run_script((RELEASE, OWNER, REPO, IN_PROGRESS), IN_PROGRESS, RELEASE))

    def test_in_progress_source_file_left_at_the_release_fails(self) -> None:
        self.assert_each_fails(
            list(SOURCE_FILES), RELEASE, (RELEASE, OWNER, REPO, IN_PROGRESS), IN_PROGRESS, RELEASE
        )

    def test_in_progress_version_in_a_download_file_fails(self) -> None:
        # values.yaml names the images, not a version.
        paths = [path for path in RELEASE_FILES if path != "deploy/helm/kyberware/values.yaml"]
        self.assert_each_fails(paths, IN_PROGRESS, (RELEASE, OWNER, REPO, IN_PROGRESS), IN_PROGRESS, RELEASE)

    def test_each_line_of_a_download_file_is_checked_on_its_own(self) -> None:
        # One line at a time, behind and then absent: with the whole file behind, nobody notices a line without a rule.
        edits = []
        for path, template in RELEASE_FILES.items():
            for line in template.splitlines(keepends=True):
                if "{version}" in line:
                    correct = fill(line, RELEASE)
                    edits += [(path, correct, fill(line, "1.0.0-a9")), (path, correct, "")]
        with ThreadPoolExecutor(max_workers=8) as pool:
            results = pool.map(lambda edit: run_script((RELEASE, OWNER, REPO), RELEASE, RELEASE, edit=edit), edits)
            for (path, line, replacement), result in zip(edits, results, strict=True):
                with self.subTest(path=path, line=line, replacement=replacement):
                    self.assert_exit(1, result)
                    self.assertIn(f"::error file={path}::", result.stdout)

    def test_the_stage_in_words_is_the_one_of_the_version(self) -> None:
        # The guide of the Web SDK is a part of the npm package, and nobody can correct a published version.
        guides = [(f"sdk/{sdk}/README.md", ", an alpha.", ", a beta.") for sdk in ("web", "android", "ios")]
        for edit in [*guides, ("README.md", "Alpha Release", "Beta Release")]:
            with self.subTest(path=edit[0]):
                result = run_script((RELEASE, OWNER, REPO), RELEASE, RELEASE, edit=edit)
                self.assert_exit(1, result)
                self.assertIn(f"::error file={edit[0]}::", result.stdout)

    def test_the_sentence_about_the_way_back_names_the_two_newest_releases(self) -> None:
        for sentence, expected in (("`0.9.0` does not work", 0), ("`0.8.0` works", 1)):
            with self.subTest(sentence=sentence):
                edit = ("README.md", "`0.9.0` works", sentence)
                self.assert_exit(expected, run_script((RELEASE, OWNER, REPO), RELEASE, RELEASE, edit=edit))

    def test_a_release_has_the_contract_of_its_own_interfaces(self) -> None:
        result = run_script((RELEASE, OWNER, REPO), RELEASE, RELEASE, contract="0.9.0")
        self.assert_exit(1, result)
        self.assertIn(f"::error file={CONTRACT_FILE}::", result.stdout)

    def test_the_sources_of_the_first_stable_release_can_prepare_its_contract(self) -> None:
        arguments = (RELEASE, OWNER, REPO, IN_PROGRESS)
        self.assert_exit(0, run_script(arguments, IN_PROGRESS, RELEASE, contract=IN_PROGRESS.removesuffix("-dev")))

    def test_every_stage_of_the_versioning_rule_is_accepted(self) -> None:
        stages = [
            ("1.0.0-a9", "1.0.0-b1-dev"),
            ("1.0.0-b9", "1.0.0-RC1-dev"),
            ("1.0.0-RC9", "1.0.0-dev"),
            ("1.0.0", "1.0.1-a1-dev"),
        ]
        for release, source in stages:
            with self.subTest(release=release, source=source):
                self.assert_exit(0, run_script((release, OWNER, REPO, source), source, release))

    def test_a_stable_release_does_not_say_that_it_is_a_pre_release(self) -> None:
        release, source = "1.0.0", "1.0.1-a1-dev"
        for path, text in (("README.md", "NOTICE"), ("SECURITY.md", "pre-release phase")):
            line = next(line for line in RELEASE_FILES[path].splitlines(keepends=True) if text in line)
            with self.subTest(path=path):
                edit = (path, fill(line, release), "")
                self.assert_exit(0, run_script((release, OWNER, REPO, source), source, release, edit=edit))

    def test_version_that_breaks_the_versioning_rule_is_a_usage_error(self) -> None:
        # The header of CHANGELOG.md has the rule. Every file carries the version, so nothing but its spelling is wrong.
        wrong = ("1.0.0-rc1", "1.0.0-A1", "1.0.0-B1", "1.0.0-a10", "1.0.0-a11", "1.0.0-a0", "1.0.0-RC.1", "1.0")
        cases = [((version, OWNER, REPO), version, version) for version in wrong]
        cases.append(((RELEASE, OWNER, REPO, "1.0.0-a10-dev"), "1.0.0-a10-dev", RELEASE))
        for arguments, source, release in cases:
            with self.subTest(arguments=arguments):
                result = run_script(arguments, source, release)
                self.assert_exit(2, result)
                self.assertIn("versioning rule", result.stderr)

    def test_in_progress_version_is_never_a_release(self) -> None:
        # release.yml passes the tag as the release: v1.0.0-a2-dev must not get past this script.
        result = run_script((IN_PROGRESS, OWNER, REPO), IN_PROGRESS, IN_PROGRESS)
        self.assert_exit(2, result)
        self.assertIn("never released", result.stderr)

    def test_in_progress_version_of_the_published_release_fails(self) -> None:
        source = f"{RELEASE}-dev"
        result = run_script((RELEASE, OWNER, REPO, source), source, RELEASE)
        self.assert_exit(1, result)
        self.assertIn("is already released", result.stdout)

    def test_source_version_without_dev_is_a_usage_error(self) -> None:
        result = run_script((RELEASE, OWNER, REPO, "1.0.0-a2"), "1.0.0-a2", RELEASE)
        self.assert_exit(2, result)
        self.assertIn("must end in -dev", result.stderr)


if __name__ == "__main__":
    unittest.main()
