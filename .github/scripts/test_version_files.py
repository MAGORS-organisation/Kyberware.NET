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

# Files that say what this tree builds: they carry the source version.
SOURCE_FILES = {
    "Directory.Build.props": "    <VersionPrefix>{core}</VersionPrefix>\n    <VersionSuffix>{pre}</VersionSuffix>\n",
    "deploy/docker/Dockerfile.edge": "ARG VERSION\nARG VERSION={version}\n",
    "deploy/docker/Dockerfile.control": "ARG VERSION\nARG VERSION={version}\n",
    "sdk/web/package.json": '{{"version": "{version}"}}\n',
    "sdk/web/package-lock.json": '{{"version": "{version}", "packages": {{"": {{"version": "{version}"}}}}}}\n',
    "sdk/web/src/index.ts": "export const VERSION = '{version}';\n",
    "sdk/web/README.md": "Version `{version}`, an alpha.\nnpm install kyberware-web-{version}.tgz\n",
    "sdk/android/gradle.properties": "kyberware.sdk.version={version}\n",
    "sdk/android/README.md": (
        "Version `{version}`, an alpha.\n"
        "gradle publishToMavenLocal -Pkyberware.sdk.version={version}\n"
        'implementation("net.kyberware:kyberware-sdk:{version}")\n'
    ),
    "sdk/ios/Sources/KyberwareSDK/Kyberware.swift": '    public static let version = "{version}"\n',
}

# Files that say what to download: they carry the published release.
RELEASE_FILES = {
    "deploy/docker-compose.yml": (
        "image: ghcr.io/example-owner/kyberware-edge:${{KYBERWARE_VERSION:-{version}}}\n"
        "image: ghcr.io/example-owner/kyberware-control:${{KYBERWARE_VERSION:-{version}}}\n"
    ),
    "deploy/.env.example": "KYBERWARE_VERSION={version}\n",
    "deploy/helm/kyberware/Chart.yaml": 'version: {version}\nappVersion: "{version}"\n',
    "deploy/helm/kyberware/values.yaml": (
        "repository: ghcr.io/example-owner/kyberware-edge\nrepository: ghcr.io/example-owner/kyberware-control\n"
    ),
    "deploy/helm/kyberware/values-production.yaml": '    tag: "{version}"\n',
    "sdk/ios/README.md": 'Version `{version}`, an alpha.\n.package(url: "https://example.com", exact: "{version}"),\n',
    "README.md": "helm install oci://ghcr.io/example-owner/charts/kyberware --version {version}\n",
    "docs/cli.md": "version={version}\n$version = '{version}'\n",
    "CHANGELOG.md": (
        "## [Unreleased]\n\n## [{version}] - 2026-12-19\n\n"
        "[{version}]: https://github.com/Example-Owner/Kyberware/releases/tag/v{version}\n"
    ),
}


def write(root: Path, path: str, version: str) -> None:
    core, _, pre = version.partition("-")
    target = root / path
    target.parent.mkdir(parents=True, exist_ok=True)
    template = {**SOURCE_FILES, **RELEASE_FILES}[path]
    target.write_text(template.format(version=version, core=core, pre=pre), encoding="utf-8", newline="\n")


def run_script(
    arguments: tuple[str, ...], source: str, release: str, override: tuple[str, str] | None = None
) -> subprocess.CompletedProcess[str]:
    """Runs the script in a tree of its own; override is one (path, version) that differs from the rest."""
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
        if override is not None:
            write(root, *override)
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
