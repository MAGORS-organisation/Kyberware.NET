#!/usr/bin/env python3
"""Unit tests for .github/scripts/sdk-package.py."""

from __future__ import annotations

import base64
import contextlib
import hashlib
import importlib.util
import io
import json
import os
import shutil
import subprocess
import tarfile
import tempfile
import threading
import unittest
import warnings
import zipfile
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path
from unittest import mock

SCRIPT_PATH = Path(__file__).resolve().parent / "sdk-package.py"
SPEC = importlib.util.spec_from_file_location("sdk_package", SCRIPT_PATH)
assert SPEC is not None and SPEC.loader is not None
sdk = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(sdk)

ROOT = SCRIPT_PATH.parents[2]
V = "1.0.0-b1"

PACKAGE = {
    "name": "@kyberware/web", "version": V, "license": "MIT", "type": "module",
    "main": "./dist/index.cjs", "module": "./dist/index.js", "types": "./dist/index.d.ts",
    "exports": {".": {"import": {"types": "./dist/index.d.ts", "default": "./dist/index.js"}}, "./package.json": "./package.json"},
    "repository": {"type": "git", "url": "git+https://github.com/MAGORS-organisation/Kyberware.NET.git", "directory": "sdk/web"},
    "publishConfig": {"access": "public"}, "scripts": {"build": "tsup"},
}

POM = """<?xml version="1.0" encoding="UTF-8"?>
<project xmlns="http://maven.apache.org/POM/4.0.0"><modelVersion>4.0.0</modelVersion>
<groupId>net.kyberware</groupId><artifactId>kyberware-sdk</artifactId><version>1.0.0-b1</version><packaging>aar</packaging>
<name>n</name><description>d</description><url>https://example.com</url>
<licenses><license><name>MIT License</name><url>https://opensource.org/licenses/MIT</url></license></licenses>
<developers><developer><name>Kyberware</name><email>dev@kyberware.net</email></developer></developers>
<scm><connection>c</connection><developerConnection>c</developerConnection><tag>v1.0.0-b1</tag><url>u</url></scm>
<dependencies><dependency><groupId>com.squareup.okhttp3</groupId><artifactId>okhttp</artifactId><version>4.12.1</version>
<scope>compile</scope></dependency></dependencies></project>
"""


def zipped(files: dict[str, bytes]) -> bytes:
    data = io.BytesIO()
    with zipfile.ZipFile(data, "w") as z:
        for name, content in files.items():
            z.writestr(name, content)
    return data.getvalue()


class SdkPackageTests(unittest.TestCase):
    def setUp(self) -> None:
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.folder = Path(folder.name)

    def refused(self, text: str):
        return self.assertRaisesRegex(sdk.PackageError, text)

    # ---- versions ----------------------------------------------------------------------------------------------------

    def test_only_a_stable_version_gets_latest(self) -> None:
        tags = {"1.0.0-a1": "alpha", "1.0.0-b1": "beta", "1.0.0-RC1": "next", "1.0.0": "latest", "1.2.3": "latest"}
        for version, tag in tags.items():
            self.assertEqual(sdk.npm_tag(version), tag, version)
        # An in-progress version is never published.
        for version in ("1.0.0-b2-dev", "1.0.0-dev", "1.0.0-rc1", "1.0.0-beta.1", "1.0", "1.0.0-b10", "1.0.0+x", ""):
            with self.subTest(version), self.refused("versioning rule"):
                sdk.npm_tag(version)

    def test_the_order_of_the_releases_is_not_the_one_of_npm(self) -> None:
        releases = ["0.0.0", "1.0.0-a1", "1.0.0-a9", "1.0.0-b1", "1.0.0-b2", "1.0.0-RC1", "1.0.0", "1.0.1-a1", "1.0.1", "1.10.0"]
        self.assertEqual(sorted(reversed(releases), key=sdk.order), releases)

    # ---- the npm package ---------------------------------------------------------------------------------------------

    def web(self, package: dict | None = None, files: dict[str, str | None] | None = None,
            name: str = f"kyberware-web-{V}.tgz", extra: tuple[str, ...] = ()) -> Path:
        notice = f"/*! @kyberware/web v{V} | MIT License | x */"
        content = {file: notice for file in sdk.NPM_FILES} | {"dist/index.cjs": f"'use strict';\n\n{notice}"}
        content |= {"LICENSE": (ROOT / "sdk/web/LICENSE").read_text(encoding="utf-8"), "README.md": "[a](https://example.com) [b](#use)",
                    "package.json": json.dumps(package or PACKAGE)}
        content |= files or {}
        path = self.folder / name
        members = [(f"package/{file}", text) for file, text in content.items() if text is not None]
        with tarfile.open(path, "w:gz") as tar:
            for member, text in [*members, *((member, "x") for member in extra)]:
                info = tarfile.TarInfo(member)
                info.size = len(text.encode())
                tar.addfile(info, io.BytesIO(text.encode()))
        return path

    def test_a_complete_npm_package_passes(self) -> None:
        with contextlib.redirect_stdout(io.StringIO()) as output:
            sdk.check_web(self.web(), V)
        self.assertIn(f"kyberware-web-{V}.tgz is complete", output.getvalue())

    def test_an_npm_package_with_a_mistake_is_refused(self) -> None:
        cases = {
            "missing .'package/dist/index.d.cts'": {"files": {"dist/index.d.cts": None}},
            "unexpected .'package/src/index.ts'": {"files": {"src/index.ts": "x"}},
            # A second file with the same name, and a file that is not in the folder that npm unpacks.
            "unexpected .'package/dist/index.js'": {"extra": ("package/dist/index.js",)},
            "unexpected .'dist/index.js'": {"extra": ("dist/index.js",)},
            "version must be": {"package": PACKAGE | {"version": "1.0.0-b1-dev"}},
            "license must be": {"package": PACKAGE | {"license": "AGPL-3.0-only"}},
            "repository must be": {"package": PACKAGE | {"repository": sdk.NPM_REPOSITORY | {"url": sdk.NPM_REPOSITORY["url"].lower()}}},
            "must not have dependencies": {"package": PACKAGE | {"dependencies": {"x": "1"}}},
            "postinstall runs at the installation": {"package": PACKAGE | {"scripts": {"postinstall": "x"}}},
            "names ./dist/gone.js": {"package": PACKAGE | {"module": "./dist/gone.js"}},
            "LICENSE differs": {"files": {"LICENSE": "x"}},
            "licence notice": {"files": {"dist/kyberware.global.js": "var x"}},
            "relative addresses": {"files": {"README.md": "[a](../../README.md)"}},
            "the file must be": {"name": "kyberware-web.tgz"},
        }
        for message, arguments in cases.items():
            with self.subTest(message), self.refused(message):
                sdk.check_web(self.web(**arguments), V)

    # ---- the Maven package -------------------------------------------------------------------------------------------

    def android(self, pom: str = POM, licence: bytes | None = None, version: str = V, page: str | None = None) -> Path:
        """A folder as Gradle writes it."""
        licence = (ROOT / "sdk/android/LICENSE").read_bytes() if licence is None else licence
        classes = {sdk.MAVEN_LICENCE: licence,
                   "net/kyberware/sdk/Kyberware.class": b"\x07\x01\x00" + bytes([len(version)]) + version.encode() + b"\x01"}
        pages = ["net/kyberware/sdk/Kyberware.html", *([page] if page else [])]
        files = {
            ".aar": zipped({"proguard.txt": b"", "classes.jar": zipped(classes)}),
            ".pom": pom.encode(), ".module": b"{}",
            "-sources.jar": zipped({"net/kyberware/sdk/Kyberware.kt": b""}),
            "-javadoc.jar": zipped(dict.fromkeys(pages, b"")),
        }
        target = self.folder / "maven" / sdk.maven_path(V)
        shutil.rmtree(target, ignore_errors=True)
        target.mkdir(parents=True)
        (target.parent / "maven-metadata.xml").write_text("with a time in it", encoding="ascii")
        for suffix, data in files.items():
            name = f"kyberware-sdk-{V}{suffix}"
            (target / name).write_bytes(data)
            for kind in sdk.CHECKSUMS:
                (target / f"{name}.{kind}").write_text(hashlib.new(kind, data).hexdigest(), encoding="ascii")
        return self.folder / "maven"

    def check_android(self, source: Path, out: Path | None = None) -> None:
        with contextlib.redirect_stdout(io.StringIO()):
            sdk.check_android(source, V, out)

    def archive(self) -> Path:
        out = self.folder / "archive.zip"
        self.check_android(self.android(), out)
        return out

    def test_a_complete_maven_folder_gives_the_same_archive_each_time(self) -> None:
        first = self.archive().read_bytes()
        self.assertEqual(first, self.archive().read_bytes())
        with zipfile.ZipFile(io.BytesIO(first)) as z:
            self.assertEqual(len(z.namelist()), 25)
            self.assertTrue(all(name.startswith(f"net/kyberware/kyberware-sdk/{V}/") for name in z.namelist()))

    def test_a_maven_folder_with_a_mistake_is_refused(self) -> None:
        cases = {
            "developers/developer/name is missing": {"pom": POM.replace("<name>Kyberware</name>", "")},
            "scm/developerConnection is missing": {"pom": POM.replace("<developerConnection>c</developerConnection>", "")},
            "version must be": {"pom": POM.replace("<version>1.0.0-b1</version>", "<version>1.0.0-b1-dev</version>")},
            "scm/tag must be v1.0.0-b1": {"pom": POM.replace("<tag>v1.0.0-b1</tag>", "<tag>v1.0.0-b2</tag>")},
            "licenses/license/name must be": {"pom": POM.replace("MIT License", "GNU Affero General Public License v3.0")},
            "scope compile": {"pom": POM.replace("compile", "runtime")},
            "stable version": {"pom": POM.replace("4.12.1", "4.12.1-SNAPSHOT")},
            "document type": {"pom": POM.replace("<project", "<!DOCTYPE x [<!ENTITY a 'b'>]><project", 1)},
            "does not have sdk/android/LICENSE": {"licence": b"x"},
            "Kyberware.VERSION in the AAR is not 1.0.0-b1": {"version": "1.0.0-b1-dev"},
            "internal classes": {"page": "net/kyberware/sdk/internal/EventQueue.html"},
        }
        for message, arguments in cases.items():
            with self.subTest(message), self.refused(message):
                self.check_android(self.android(**arguments), self.folder / "x.zip")
        self.assertFalse((self.folder / "x.zip").exists())

    def test_an_archive_is_checked_again(self) -> None:
        # publish-sdks.yml does this with the file of the release.
        archive = self.archive()
        self.check_android(archive)
        name = f"{sdk.maven_path(V)}/kyberware-sdk-{V}.module"
        with zipfile.ZipFile(archive) as z:
            files = {entry: z.read(entry) for entry in z.namelist()}
        archive.write_bytes(zipped(files | {name: b"{ }"}))
        with self.refused(f"{name}.md5 does not match"):
            self.check_android(archive)
        # The same file without its folder.
        files[f"kyberware-sdk-{V}.module"] = files.pop(name)
        archive.write_bytes(zipped(files))
        with self.refused(f"unexpected .'kyberware-sdk-{V}.module'., missing .'{name}'"):
            self.check_android(archive)

    def test_a_name_that_is_in_an_archive_two_times_is_refused(self) -> None:
        archive = self.archive()
        name = f"{sdk.maven_path(V)}/kyberware-sdk-{V}.aar"
        with warnings.catch_warnings(), zipfile.ZipFile(archive, "a") as z:
            warnings.simplefilter("ignore")  # zipfile warns about the second name, and writes it
            z.writestr(name, z.read(name))
        with self.refused(f"unexpected .'{name}'"):
            self.check_android(archive)

    def test_a_changed_or_an_extra_file_is_refused(self) -> None:
        folder = self.android()
        (folder / sdk.maven_path(V) / f"kyberware-sdk-{V}.module").write_bytes(b"{ }")
        with self.refused("does not match"):
            self.check_android(folder)
        folder = self.android()
        (folder / sdk.maven_path(V) / "extra.jar").write_bytes(b"")
        with self.refused("unexpected .*extra.jar"):
            self.check_android(folder)
        folder = self.android()
        (folder / sdk.maven_path(V) / f"kyberware-sdk-{V}-javadoc.jar.sha512").unlink()
        with self.refused("missing .*javadoc.jar.sha512"):
            self.check_android(folder)
        with self.refused("does not have net/kyberware/kyberware-sdk"):
            self.check_android(self.folder)

    # ---- npm ---------------------------------------------------------------------------------------------------------

    def document(self, archive: Path, tags: dict[str, str], versions: tuple[str, ...] = ("0.0.0", V), **dist: object) -> dict:
        integrity = "sha512-" + base64.b64encode(hashlib.sha512(archive.read_bytes()).digest()).decode()
        entry = {"dist": {"integrity": integrity, "attestations": {}} | dist}
        return {"dist-tags": tags, "versions": {version: entry for version in versions}}

    def test_npm_state_compares_the_bytes(self) -> None:
        archive, tags = self.web(), {"latest": "0.0.0"}
        self.assertEqual(sdk.npm_state(self.document(archive, tags, versions=("0.0.0",)), archive, V), "absent")
        self.assertEqual(sdk.npm_state(self.document(archive, tags), archive, V), "published")
        with self.refused("other bytes"):
            sdk.npm_state(self.document(archive, tags, integrity="sha512-x"), archive, V)

    def test_an_older_version_does_not_take_the_dist_tag(self) -> None:
        archive = self.web()
        for tags, version in (({"beta": "1.0.0-b2"}, V), ({"beta": "1.1.0-b1"}, V), ({"latest": "1.1.0"}, "1.0.1")):
            with self.subTest(tags=tags, version=version), self.refused("would take the tag away from it"):
                sdk.npm_state(self.document(archive, {"latest": "0.0.0"} | tags, versions=("0.0.0",)), archive, version)
        # A stable version follows its own release candidates, and a beta does not care about the alpha.
        for tags, version in (({"next": "1.0.0-RC1"}, "1.0.0"), ({"alpha": "1.1.0-a1"}, V), ({"beta": "1.0.0-b1"}, "1.0.0-b2")):
            with self.subTest(tags=tags, version=version):
                document = self.document(archive, {"latest": "0.0.0"} | tags, versions=("0.0.0",))
                self.assertEqual(sdk.npm_state(document, archive, version), "absent")

    def test_latest_is_never_a_pre_release(self) -> None:
        archive = self.web()
        versions = ("0.0.0", "1.0.0", "0.9.0", "1.1.0-b1", V)
        with self.refused("latest is the pre-release 1.0.0-b1.* npm dist-tag add @kyberware/web@1.0.0 latest"):
            sdk.npm_state(self.document(archive, {"latest": V, "beta": V}, versions=versions), archive, V)

    def test_npm_verify_waits_and_looks_at_the_dist_tags_and_the_provenance(self) -> None:
        archive = self.web()
        path = "/@kyberware%2fweb"

        def verify(*documents: dict) -> None:
            answers = [(503, b"later"), *((200, json.dumps(document).encode()) for document in documents)]
            address, _ = self.serve({path: answers})
            sdk.npm_verify(address, archive, V, wait=2)

        before = self.document(archive, {"latest": "0.0.0"}, versions=("0.0.0",))
        good = {"latest": "0.0.0", "beta": V}
        verify(before, self.document(archive, good))
        with self.refused("npm does not show 1.0.0-b1 after"):
            verify(before)
        with self.refused("dist-tag beta must be 1.0.0-b1, not None"):
            verify(self.document(archive, {"latest": "0.0.0"}))
        with self.refused("latest is the pre-release"):
            verify(self.document(archive, {"latest": V, "beta": V}))
        document = self.document(archive, good)
        del document["versions"][V]["dist"]["attestations"]
        with self.refused("no provenance"):
            verify(document)

    def test_a_package_that_npm_does_not_know_needs_its_set_up_first(self) -> None:
        with self.refused("header of publish-sdks.yml"):
            sdk.npm_document(self.serve({})[0])

    # ---- Maven Central -----------------------------------------------------------------------------------------------

    def serve(self, answers: dict[str, list[tuple[int, bytes]]]) -> tuple[str, list[tuple[str, str, bytes]]]:
        """A server that gives the next answer of a path, and the last one again and again."""
        requests: list[tuple[str, str, bytes]] = []

        class Handler(BaseHTTPRequestHandler):
            def do_POST(self) -> None:
                body = self.rfile.read(int(self.headers.get("Content-Length") or 0))
                requests.append((self.path, self.headers.get("Authorization", ""), body))
                queue = answers.get(self.path.split("?")[0], [(404, b"")])
                status, answer = queue.pop(0) if len(queue) > 1 else queue[0]
                self.send_response(status)
                self.send_header("Content-Length", str(len(answer)))
                self.end_headers()
                self.wfile.write(answer)

            do_GET = do_POST

            def log_message(self, *_: object) -> None:
                pass

        server = HTTPServer(("127.0.0.1", 0), Handler)
        threading.Thread(target=server.serve_forever, args=(0.01,), daemon=True).start()
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        return f"http://127.0.0.1:{server.server_port}", requests

    def publish(
        self, *states: bytes | int, upload: tuple[int, bytes] = (201, b"28570f16-da32-4c14-bd2e-c1acc0782365")
    ) -> tuple[str, list[tuple[str, str, bytes]]]:
        """Uploads a bundle to a server that answers with these states, or with an HTTP status in place of one."""
        address, requests = self.serve({
            "/api/v1/publisher/upload": [upload],
            "/api/v1/publisher/status": [(state, b"") if isinstance(state, int) else (200, state) for state in states],
        })
        bundle = self.folder / "bundle.zip"
        bundle.write_bytes(b"the bundle")
        output = io.StringIO()
        with mock.patch.dict(os.environ, {"MAVEN_CENTRAL_USERNAME": "user", "MAVEN_CENTRAL_PASSWORD": "secret"}), \
                contextlib.redirect_stdout(output):
            sdk.central_publish(address, bundle, V, wait=2)
        return output.getvalue(), requests

    def test_central_publish_waits_until_the_version_is_public(self) -> None:
        # A server that does not answer for a moment does not end the wait.
        names = ("PENDING", "VALIDATING", "VALIDATING", "PUBLISHING", "PUBLISHED")
        pending, *states = [json.dumps({"deploymentState": name}).encode() for name in names]
        output, requests = self.publish(pending, 502, *states)
        path, authorization, body = requests[0]
        self.assertIn("publishingType=AUTOMATIC", path)
        self.assertEqual(authorization, "Bearer " + base64.b64encode(b"user:secret").decode())
        self.assertIn(b'name="bundle"', body)
        self.assertIn(b"the bundle", body)
        self.assertEqual(output.split()[2:], ["PENDING", "VALIDATING", "PUBLISHING", "PUBLISHED"])
        self.assertNotIn("secret", output)

    def test_central_publish_shows_why_the_bundle_was_refused(self) -> None:
        with self.refused("Missing signature"):
            self.publish(json.dumps({"deploymentState": "FAILED", "errors": {"x": ["Missing signature"]}}).encode())

    def test_central_publish_gives_up_after_the_time(self) -> None:
        with self.refused("is not published"):
            self.publish(b'{"deploymentState":"VALIDATING"}')

    def test_central_publish_does_not_send_the_bundle_again(self) -> None:
        for upload, message in (((401, b"Invalid auth"), "HTTP 401 .*Invalid auth$"), ((502, b""), "The bundle can be there"),
                                ((200, b"<html>"), "unexpected answer")):
            with self.subTest(upload=upload), self.refused(message):
                self.publish(upload=upload)

    def test_central_state_compares_the_files(self) -> None:
        archive = self.archive()
        files = sdk.read_maven(archive, V)
        paths = {f"/{sdk.maven_path(V)}/{name}": [(200, data)] for name, data in files.items()}
        self.assertEqual(sdk.central_state(self.serve(paths)[0], archive, V), "published")
        self.assertEqual(sdk.central_state(self.serve({})[0], archive, V), "absent")
        aar = f"/{sdk.maven_path(V)}/kyberware-sdk-{V}.aar"
        self.assertEqual(sdk.central_state(self.serve(paths | {aar: [(404, b"")]})[0], archive, V), "incomplete")
        with self.refused("other files"):
            sdk.central_state(self.serve(paths | {aar: [(200, b"x")]})[0], archive, V)
        # Maven Central shows the files one after the other.
        later = [(404, b""), (503, b""), (200, files[f"kyberware-sdk-{V}.aar"])]
        sdk.central_verify(self.serve(paths | {aar: later})[0], archive, V, wait=2)
        with self.refused("versioning rule"):
            sdk.central_state("http://127.0.0.1:9", archive, "1.0.0-b1-dev")

    def key(self, *subkey: str) -> str:
        """A secret key with a passphrase, as the owner of the namespace stores it. With a subkey, gpg prefers that one for signing."""
        home = self.folder / "home"
        home.mkdir(mode=0o700)
        common = ["gpg", "--homedir", str(home), "--batch", "--pinentry-mode", "loopback", "--passphrase", "a passphrase"]

        def gpg(*arguments: str) -> str:
            return subprocess.run([*common, *arguments], check=True, capture_output=True, text=True).stdout

        gpg("--quick-generate-key", "Test <test@example.com>", "rsa3072", "sign", "1d")
        fingerprint = next(line.split(":")[9] for line in gpg("--list-keys", "--with-colons").splitlines() if line.startswith("fpr"))
        for usage in subkey:
            gpg("--quick-add-key", fingerprint, "rsa3072", usage, "1d")
        return gpg("--armor", "--export-secret-keys")

    @unittest.skipIf(shutil.which("gpg") is None or os.name == "nt", "needs gpg")
    def test_the_primary_key_signs_each_file(self) -> None:
        out = self.folder / "bundle.zip"
        with mock.patch.dict(os.environ, {"MAVEN_GPG_KEY": self.key("sign"), "MAVEN_GPG_PASSPHRASE": "a passphrase"}):
            sdk.central_bundle(self.archive(), V, out)
            with zipfile.ZipFile(out) as z:
                names = z.namelist()
            self.assertEqual(len(names), 30)
            self.assertEqual(sum(name.endswith(".asc") for name in names), 5)
            os.environ["MAVEN_GPG_PASSPHRASE"] = "another one"
            with self.refused("gpg cannot sign kyberware-sdk-1.0.0-b1.aar"):
                sdk.central_bundle(self.archive(), V, out)

    # ---- the command line --------------------------------------------------------------------------------------------

    def test_a_problem_is_one_line_for_the_log_and_an_exit_code(self) -> None:
        output, errors = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(output), contextlib.redirect_stderr(errors):
            self.assertEqual(sdk.main(["npm-tag", "1.0.0-b1"]), 0)
            self.assertEqual(sdk.main(["npm-tag", "1.0.0-rc1"]), 1)
        # A workflow reads the answer with $(...), so an error must not be a part of it.
        self.assertEqual(output.getvalue(), "beta\n")
        self.assertRegex(errors.getvalue(), r"\A::error::[^\n]+\n\Z")

    def test_a_file_that_nobody_can_read_is_a_problem_too(self) -> None:
        web, android = self.web(), self.archive()
        web.write_bytes(web.read_bytes()[:-1] + b"\xff")  # the end of a gzip file is its checksum and its length
        data = bytearray(android.read_bytes())
        data[len(data) // 2] ^= 1
        android.write_bytes(data)
        for command, path in (("web", web), ("android", android), ("android", self.folder / "gone.zip")):
            errors = io.StringIO()
            with self.subTest(path=path.name), contextlib.redirect_stderr(errors):
                self.assertEqual(sdk.main([command, str(path), "--version", V]), 1)
                self.assertRegex(errors.getvalue(), r"\A::error::[^\n]+\n\Z")

    def test_the_answer_of_a_registry_cannot_give_a_command_to_the_workflow(self) -> None:
        address, _ = self.serve({"/@kyberware%2fweb": [(400, b"100%\r::stop-commands::x\n::add-mask::y")]})
        errors = io.StringIO()
        with contextlib.redirect_stderr(errors):
            self.assertEqual(sdk.main(["npm-state", str(self.web()), "--version", V, "--registry", address]), 1)
        self.assertEqual(errors.getvalue().splitlines(), [errors.getvalue().rstrip("\n")])
        self.assertIn("100%25%0D::stop-commands::x%0A::add-mask::y", errors.getvalue())


if __name__ == "__main__":
    unittest.main()
