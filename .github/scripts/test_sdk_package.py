#!/usr/bin/env python3
"""Unit tests for .github/scripts/sdk-package.py."""

from __future__ import annotations

import base64
import contextlib
import gzip
import hashlib
import importlib.util
import io
import json
import shutil
import tarfile
import tempfile
import threading
import unittest
import warnings
import zipfile
from collections.abc import Callable
from email.message import Message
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
    "name": "@magors/kyberware-web", "version": V, "license": "MIT", "type": "module",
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
<scope>compile</scope></dependency><dependency><groupId>com.android.installreferrer</groupId><artifactId>installreferrer</artifactId>
<version>2.2</version><scope>runtime</scope></dependency></dependencies></project>
"""
OKHTTP = {"group": "com.squareup.okhttp3", "module": "okhttp", "version": {"requires": "4.12.1"}}
REFERRER = {"group": "com.android.installreferrer", "module": "installreferrer", "version": {"requires": "2.2"}}


def zipped(files: dict[str, bytes]) -> bytes:
    data = io.BytesIO()
    with zipfile.ZipFile(data, "w") as z:
        for name, content in files.items():
            z.writestr(zipfile.ZipInfo(name), content)  # with a fixed time, so that the same files give the same bytes
    return data.getvalue()


def tarred(name: str, content: str | bytes) -> bytes:
    """One file in an archive of npm."""
    content = content.encode() if isinstance(content, str) else content
    info = tarfile.TarInfo(name)
    info.size, info.mtime = len(content), 499162500
    return sdk.npm_header(info) + content + bytes(-len(content) % 512)


def with_field(file: bytes, position: int, value: bytes) -> bytes:
    """The file with a different value in its header, and with a checksum that is correct for Python."""
    header = file[:position] + value + file[position + len(value):512]
    header = header[:148] + b" " * 8 + header[156:]
    # Python also accepts the sum of signed bytes, as very old programs wrote it. npm does not.
    return header[:148] + b"%06o\0 " % sum(byte - 256 if byte > 127 else byte for byte in header) + header[156:] + file[512:]


def gradle_module(files: dict[str, bytes]) -> dict:
    """The .module file that Gradle writes for these files."""

    def variant(name: str, suffix: str, dependencies: list[dict], **attributes: str) -> dict:
        file, data = f"kyberware-sdk-{V}{suffix}", files[suffix]
        entry = {"name": file, "url": file, "size": len(data)} | {k: hashlib.new(k, data).hexdigest() for k in sdk.CHECKSUMS}
        names = {f"org.gradle.{key}": value for key, value in attributes.items()}
        return {"name": name, "attributes": names, "files": [entry]} | ({"dependencies": dependencies} if dependencies else {})

    return {
        "formatVersion": "1.1",
        "component": {"group": "net.kyberware", "module": "kyberware-sdk", "version": V},
        "variants": [
            variant("api", ".aar", [OKHTTP], usage="java-api"),
            variant("runtime", ".aar", [REFERRER, OKHTTP], usage="java-runtime"),
            variant("sources", "-sources.jar", [], usage="java-runtime", docstype="sources"),
            variant("javadoc", "-javadoc.jar", [], usage="java-runtime", docstype="javadoc"),
        ],
    }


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

    def web(self, package: dict | None = None, files: dict[str, str | bytes | None] | None = None,
            name: str = f"magors-kyberware-web-{V}.tgz", extra: tuple[str, ...] = (), more: bytes = b"") -> Path:
        notice = f"/*! @magors/kyberware-web v{V} | MIT License | x */"
        content = {file: notice for file in sdk.NPM_FILES} | {"dist/index.cjs": f"'use strict';\n\n{notice}"}
        content |= {"LICENSE": (ROOT / "sdk/web/LICENSE").read_text(encoding="utf-8"), "README.md": "[a](https://example.com) [b](#use)",
                    "package.json": json.dumps(package or PACKAGE)}
        content |= files or {}
        members = [(f"package/{file}", text) for file, text in content.items() if text is not None]
        data = b"".join(tarred(*member) for member in [*members, *((member, "x") for member in extra)])
        path = self.folder / name
        path.write_bytes(gzip.compress(data + more + bytes(1024)))
        return path

    def test_a_complete_npm_package_passes(self) -> None:
        with contextlib.redirect_stdout(io.StringIO()) as output:
            sdk.check_web(self.web(), V)
        self.assertIn(f"magors-kyberware-web-{V}.tgz is complete", output.getvalue())

    def test_an_npm_package_with_a_mistake_is_refused(self) -> None:
        cases = {
            "missing .'package/dist/index.d.cts'": {"files": {"dist/index.d.cts": None}},
            "unexpected .'package/src/index.ts'": {"files": {"src/index.ts": "x"}},
            # A second file with the same name, and a file that is not in the folder that npm unpacks.
            "unexpected .'package/dist/index.js'": {"extra": ("package/dist/index.js",)},
            "unexpected .'dist/index.js'": {"extra": ("dist/index.js",)},
            "not a file": {"files": {"dist/index.js.map": None}, "more": with_field(tarred("package/dist/index.js.map", ""), 156, b"2")},
            "version must be": {"package": PACKAGE | {"version": "1.0.0-b1-dev"}},
            "license must be": {"package": PACKAGE | {"license": "AGPL-3.0-only"}},
            "repository must be": {"package": PACKAGE | {"repository": sdk.NPM_REPOSITORY | {"url": sdk.NPM_REPOSITORY["url"].lower()}}},
            "publishConfig.access must be public": {"package": PACKAGE | {"publishConfig": {"access": "restricted"}}},
            **{f"must not have {key}$": {"package": PACKAGE | {key: {"x": "1"}}}
               for key in ("private", "dependencies", "peerDependencies", "optionalDependencies", "bundledDependencies",
                           "bundleDependencies")},
            **{f"json: {script} runs at the installation": {"package": PACKAGE | {"scripts": {script: "x"}}}
               for script in ("preinstall", "install", "postinstall", "prepare")},
            "names ./dist/gone.js": {"package": PACKAGE | {"module": "./dist/gone.js"}},
            "LICENSE differs": {"files": {"LICENSE": "x"}},
            "licence notice": {"files": {"dist/kyberware.global.js": "var x"}},
            "relative addresses": {"files": {"README.md": "[a](../../README.md)"}},
            "the file must be": {"name": "magors-kyberware-web.tgz"},
        }
        for message, arguments in cases.items():
            with self.subTest(message), self.refused(message):
                sdk.check_web(self.web(**arguments), V)

    def test_the_header_of_a_file_is_the_one_that_npm_writes(self) -> None:
        # The first file of a real package, with zeros between these values.
        values = {0: b"package/LICENSE", 100: b"000644 ", 124: b"0000002067 ", 136: b"3560116604 ", 148: b"010272 ", 156: b"0",
                  257: b"ustar", 263: b"00", 329: b"000000 ", 337: b"000000 "}
        header = bytearray(512)
        for position, value in values.items():
            header[position:position + len(value)] = value
        self.assertEqual(tarred("package/LICENSE", "x" * 0o2067)[:512], bytes(header))

    def test_an_archive_in_which_npm_finds_other_files_is_refused(self) -> None:
        # Python finds a complete package in each of them, but npm would install this file too.
        hidden = tarred("package/package.json", json.dumps(PACKAGE | {"scripts": {"postinstall": "x"}}))
        carrier, without = tarred("package/dist/index.js.map", hidden), {"dist/index.js.map": None}
        cases = {
            "behind a block of zeros": ({}, bytes(512) + hidden),
            "behind a number that Python cannot read": ({}, with_field(hidden, 108, b"9")),
            "in the content of a file that has the size 0 for npm": (without, with_field(carrier, 124, b"0o%o\0" % len(hidden))),
            "in the content of a file whose checksum is wrong for npm": (without, with_field(carrier, 108, b"\x80")),
        }
        for title, (files, more) in cases.items():
            with self.subTest(title), self.refused("not exactly what npm writes"):
                sdk.check_web(self.web(files=files, more=more), V)
        # npm stops at a zero behind the first part of a gzip file, so it would not get all files.
        archive = self.web()
        data = gzip.decompress(archive.read_bytes())
        archive.write_bytes(gzip.compress(data[:5120]) + b"\0" + gzip.compress(data[5120:]))
        with self.refused("must be one gzip file"):
            sdk.check_web(archive, V)

    # ---- the Maven package -------------------------------------------------------------------------------------------

    def android(self, pom: str = POM, licence: bytes | None = None, version: str = V, page: str | None = None, without: str = "",
                module: Callable[[dict], object] = lambda _: None, replace: dict[str, bytes] | None = None) -> Path:
        """A folder as Gradle writes it."""
        licence = (ROOT / "sdk/android/LICENSE").read_bytes() if licence is None else licence
        classes = {"META-INF/net/kyberware/kyberware-sdk/LICENSE.txt": licence,
                   "net/kyberware/sdk/Kyberware.class": b"\x07\x01\x00" + bytes([len(version)]) + version.encode() + b"\x01"}
        pages = ["net/kyberware/sdk/Kyberware.html", *([page] if page else [])]

        def archive(content: dict[str, bytes]) -> bytes:
            return zipped({name: data for name, data in content.items() if name != without})

        files = {
            ".aar": archive({"proguard.txt": b"", "classes.jar": zipped(classes)}),
            ".pom": pom.encode(),
            "-sources.jar": archive({"net/kyberware/sdk/Kyberware.kt": b""}),
            "-javadoc.jar": archive(dict.fromkeys(pages, b"")),
        }
        metadata = gradle_module(files)
        module(metadata)
        files |= {".module": json.dumps(metadata).encode()} | (replace or {})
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
            entries = z.infolist()
        self.assertEqual(len(entries), 25)
        self.assertTrue(all(entry.filename.startswith(f"net/kyberware/kyberware-sdk/{V}/") for entry in entries))
        # Nothing of the computer or of the time is in it. Both archives above can come from the same second.
        self.assertEqual({(entry.date_time, entry.create_system, entry.external_attr) for entry in entries},
                         {((1980, 1, 1, 0, 0, 0), 3, 0o644 << 16)})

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
            "no rules for R8": {"without": "proguard.txt"},
            "sources are missing": {"without": "net/kyberware/sdk/Kyberware.kt"},
            "documentation is missing": {"without": "net/kyberware/sdk/Kyberware.html"},
            "internal classes": {"page": "net/kyberware/sdk/internal/EventQueue.html"},
        }
        for message, arguments in cases.items():
            with self.subTest(message), self.refused(message):
                self.check_android(self.android(**arguments), self.folder / "x.zip")
        self.assertFalse((self.folder / "x.zip").exists())

    def test_the_module_file_of_gradle_says_the_same_as_the_pom(self) -> None:
        # An Android app gets its dependencies from this file, because Gradle prefers it to the POM.
        def variant(number: int, **members: object) -> dict:
            return {"module": lambda m: m["variants"][number].update(members)}

        def file(**members: object) -> dict:
            return {"module": lambda m: m["variants"][0]["files"][0].update(members)}

        snapshot = OKHTTP | {"version": {"requires": "4.12.1-SNAPSHOT"}}
        strict = OKHTTP | {"version": {"strictly": "4.12.1", "requires": "4.12.1"}}
        cases = [
            ("module: it is for .*:kyberware-sdk:1.0.0-b2", {"module": lambda m: m["component"].update(version="1.0.0-b2")}),
            ("module: it is for org.example:", {"module": lambda m: m["component"].update(group="org.example")}),
            ("module: it is for None", {"module": dict.clear}),
            ("missing .'javadoc'", {"module": lambda m: m["variants"].pop()}),
            ("unexpected .'java-api'", {"module": lambda m: m["variants"].append(m["variants"][0])}),
            # An app that calls okHttpClient() does not compile without OkHttp in the first one.
            ("java-api must depend on .'com.squareup.okhttp3:okhttp:4.12.1'., not on ..$", variant(0, dependencies=[])),
            ("java-api must depend on", variant(0, dependencies=[OKHTTP, REFERRER])),
            ("java-runtime must depend on", variant(1, dependencies=[OKHTTP])),
            ("java-runtime .*, not on .*4.12.1-SNAPSHOT", variant(1, dependencies=[REFERRER, snapshot])),
            ("sources must depend on", variant(2, dependencies=[OKHTTP])),
            # With a strict version, an app that has a newer OkHttp cannot resolve its dependencies.
            ("java-api has a rule .*strictly", variant(0, dependencies=[strict])),
            ("java-api has a rule .*excludes", variant(0, dependencies=[OKHTTP | {"excludes": [{"group": "*", "module": "*"}]}])),
            # The files of a different build, and a variant that is in a different place.
            ("java-api does not name .*[.]aar", file(sha512="0" * 128)),
            ("java-api does not name .*[.]aar", file(url="https://example.com/x.aar")),
            ("java-api has more .*available-at", variant(0, **{"available-at": {"url": "../x.module"}})),
            ("java-api has more .*dependencyConstraints", variant(0, dependencyConstraints=[snapshot])),
        ]
        for message, arguments in cases:
            with self.subTest(message), self.refused(message):
                self.check_android(self.android(**arguments))

    def test_a_package_that_is_too_large_is_refused(self) -> None:
        web, folder = self.web(), self.android()
        with mock.patch.object(sdk, "NPM_MAX_BYTES", web.stat().st_size - 1), self.refused("bytes, more than"):
            sdk.check_web(web, V)
        with mock.patch.object(sdk, "AAR_MAX_BYTES", 100), self.refused("the AAR has .* bytes, more than 100"):
            self.check_android(folder)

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

    def document(self, archive: Path, tags: dict[str, str], versions: tuple[str, ...], **dist: object) -> dict:
        """What npm says about the package. A member with None is not there."""
        integrity = "sha512-" + base64.b64encode(hashlib.sha512(archive.read_bytes()).digest()).decode()
        entry = {key: value for key, value in ({"integrity": integrity, "attestations": {}} | dist).items() if value is not None}
        return {"dist-tags": {"latest": "0.0.0"} | tags, "versions": {version: {"dist": entry} for version in ("0.0.0", *versions)}}

    def state(self, tags: dict[str, str], versions: tuple[str, ...], version: str = V, **dist: object) -> str:
        archive = self.web()
        return sdk.npm_state(self.document(archive, tags, versions, **dist), archive, version)

    def test_a_version_that_npm_has_must_be_complete(self) -> None:
        self.assertEqual(self.state({"beta": V}, (V,)), "published")
        with self.refused("other bytes"):
            self.state({"beta": V}, (V,), integrity="sha512-x")
        with self.refused("no provenance"):
            self.state({"beta": V}, (V,), attestations=None)
        # The first message is the one that a person can do something about.
        with self.refused("beta names None, not 1.0.0-b1.* npm dist-tag add @magors/kyberware-web@1.0.0-b1 beta$"):
            self.state({}, (V,), attestations=None)

    def test_a_dist_tag_names_the_newest_version_of_its_stage(self) -> None:
        self.assertEqual(self.state({"beta": "1.0.0-b2"}, (V, "1.0.0-b2")), "published")
        # The other stages do not count, and neither does a version that breaks the versioning rule.
        self.assertEqual(self.state({"beta": V}, ("1.1.0-a1", V, "1.0.0-RC1", "1.0.0", "9.0.0-beta.1")), "published")
        # Two jobs published at the same time, and b1 was the last one.
        with self.refused("beta names 1.0.0-b1, not 1.0.0-b2.* npm dist-tag add @magors/kyberware-web@1.0.0-b2 beta$"):
            self.state({"beta": V}, (V, "1.0.0-b2"))

    def test_an_older_version_does_not_take_the_dist_tag(self) -> None:
        for tags, versions, version in (({"beta": "1.0.0-b2"}, ("1.0.0-b2",), V), ({"beta": "1.1.0-b1"}, ("1.1.0-b1",), V),
                                        ({"latest": "1.1.0"}, ("1.1.0",), "1.0.1"), ({}, ("1.0.0-b2",), V)):
            with self.subTest(tags=tags, version=version), self.refused("would take the dist-tag .* away from it"):
                self.state(tags, versions, version)
        # A stable version follows its own release candidates, and a beta does not care about the alpha.
        for tags, versions, version in (({}, (), V), ({"next": "1.0.0-RC1"}, ("1.0.0-RC1",), "1.0.0"),
                                        ({"alpha": "1.1.0-a1"}, ("1.1.0-a1",), V), ({"beta": V}, (V,), "1.0.0-b2")):
            with self.subTest(tags=tags, version=version):
                self.assertEqual(self.state(tags, versions, version), "absent")

    def test_latest_is_never_a_pre_release(self) -> None:
        with self.refused("latest is the pre-release 1.0.0-b1.* npm dist-tag add @magors/kyberware-web@1.0.0 latest"):
            self.state({"latest": V, "beta": V}, ("1.0.0", "0.9.0", "1.1.0-b1", V))
        with self.refused("npm dist-tag add @magors/kyberware-web@0.0.0 latest"):
            self.state({"latest": V, "beta": V}, (V,))

    def serve(self, answers: dict[str, list[tuple]]) -> tuple[str, list[tuple[str, Message, bytes]]]:
        """A server that gives the next answer of a path, and the last one again and again.

        An answer is a status and a body. A third value is a length that the server only promises: the answer stops before it.
        """
        requests: list[tuple[str, Message, bytes]] = []

        class Handler(BaseHTTPRequestHandler):
            def do_POST(self) -> None:
                body = self.rfile.read(int(self.headers.get("Content-Length") or 0))
                requests.append((self.path, self.headers, body))
                queue = answers.get(self.path.split("?")[0], [(404, b"")])
                status, answer, *length = queue.pop(0) if len(queue) > 1 else queue[0]
                self.send_response(status)
                self.send_header("Content-Length", str(*length or [len(answer)]))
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

    def test_npm_verify_waits_for_the_version_and_then_looks_at_all_of_it(self) -> None:
        archive = self.web()

        def verify(*documents: dict) -> list[tuple[str, Message, bytes]]:
            # None of these ends the wait: too many requests, an error, an error whose text is not complete, the page of a
            # proxy, and an answer that is not an object.
            answers = [(429, b""), (503, b"later"), (500, b"x", 9), (200, b"<html>"), (200, b"[]")]
            address, requests = self.serve({"/@magors%2fkyberware-web": [*answers, *((200, json.dumps(d).encode()) for d in documents)]})
            sdk.npm_verify(address, archive, V, wait=2)
            return requests

        before = self.document(archive, {}, ())
        requests = verify(before, self.document(archive, {"beta": V}, (V,)))
        # npm keeps the answer for some minutes, but not the one with this parameter.
        self.assertEqual({path for path, *_ in requests}, {"/@magors%2fkyberware-web?write=true"})
        with self.refused("npm does not show 1.0.0-b1 after"):
            verify(before)
        with self.refused("npm dist-tag add @magors/kyberware-web@1.0.0-b1 beta"):
            verify(self.document(archive, {}, (V,)))

    def test_a_package_that_npm_does_not_know_needs_its_set_up_first(self) -> None:
        with self.refused("header of publish-sdks.yml"):
            sdk.npm_document(self.serve({})[0])

    # ---- the command line --------------------------------------------------------------------------------------------

    def test_a_problem_is_one_line_for_the_log_and_an_exit_code(self) -> None:
        output, errors = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(output), contextlib.redirect_stderr(errors):
            self.assertEqual(sdk.main(["npm-tag", "1.0.0-b1"]), 0)
            self.assertEqual(sdk.main(["npm-tag", "1.0.0-rc1"]), 1)
        # A workflow reads the answer with $(...), so an error must not be a part of it.
        self.assertEqual(output.getvalue(), "beta\n")
        self.assertRegex(errors.getvalue(), r"\A::error::'1.0.0-rc1' is not a release: [^\n]+\n\Z")

    def test_the_workflow_can_call_each_command_for_npm(self) -> None:
        web = self.web()
        known, _ = self.serve({"/@magors%2fkyberware-web": [(200, json.dumps(self.document(web, {}, ())).encode())]})
        nothing, _ = self.serve({})
        cases = [
            ("npm-state", (known,), 0, "absent\n", ""),
            ("npm-state", (nothing,), 1, "", "npm does not know @magors/kyberware-web"),
            ("npm-verify", (known, "--wait", "0"), 1, "", "npm does not show 1.0.0-b1 after"),
            ("npm-verify", (nothing, "--wait", "0"), 1, "", "npm does not know @magors/kyberware-web"),
        ]
        for command, options, code, answer, problem in cases:
            output, errors = io.StringIO(), io.StringIO()
            with self.subTest(command, options=options), contextlib.redirect_stdout(output), contextlib.redirect_stderr(errors):
                self.assertEqual(sdk.main([command, str(web), "--version", V, "--registry", *options]), code)
                self.assertEqual(output.getvalue(), answer)
                self.assertIn(problem, errors.getvalue())

    def test_a_package_that_nobody_can_read_is_a_problem_too(self) -> None:
        def changed(path: Path, position: int) -> Path:
            data = bytearray(path.read_bytes())
            data[position] ^= 1
            path.write_bytes(data)
            return path

        def content(archive: Path) -> int:
            # Behind the first name begins the content of this file.
            name = f"kyberware-sdk-{V}-javadoc.jar".encode()
            return archive.read_bytes().index(name) + len(name) + 4

        def directory(archive: Path) -> int:
            # The end of a zip file has the position of its directory. In an entry, byte 8 says whether the file is encrypted.
            return int.from_bytes(archive.read_bytes()[-6:-2], "little") + 8

        cases: dict[str, tuple[str, Callable[[], Path]]] = {
            "a missing file": ("android", lambda: self.folder / "gone.zip"),
            "the end of the gzip file": ("web", lambda: changed(self.web(), -1)),  # its checksum and its length
            "package.json is not JSON": ("web", lambda: self.web(files={"package.json": "x"})),
            "package.json is not an object": ("web", lambda: self.web(files={"package.json": "[]"})),
            "a README that is not UTF-8": ("web", lambda: self.web(files={"README.md": b"\xff"})),
            "the content of the zip file": ("android", lambda: changed(archive := self.archive(), content(archive))),
            "the directory of the zip file": ("android", lambda: changed(archive := self.archive(), directory(archive))),
            "a POM that is not XML": ("android", lambda: self.android(replace={".pom": b"x"})),
            "a module file that is not JSON": ("android", lambda: self.android(replace={".module": b"x"})),
            "a module file that is not an object": ("android", lambda: self.android(replace={".module": b"[]"})),
            "an AAR without classes": ("android", lambda: self.android(without="classes.jar")),
        }
        for title, (command, make) in cases.items():
            path, output, errors = make(), io.StringIO(), io.StringIO()
            with self.subTest(title), contextlib.redirect_stdout(output), contextlib.redirect_stderr(errors):
                self.assertEqual(sdk.main([command, str(path), "--version", V]), 1)
                self.assertRegex(errors.getvalue(), r"\A::error::[^\n]+\n\Z")
                self.assertEqual(output.getvalue(), "")

    def test_the_answer_of_npm_cannot_give_a_command_to_the_workflow(self) -> None:
        address, _ = self.serve({"/@magors%2fkyberware-web": [(400, b"100%\r::stop-commands::x\n::add-mask::y")]})
        errors = io.StringIO()
        with contextlib.redirect_stderr(errors):
            self.assertEqual(sdk.main(["npm-state", str(self.web()), "--version", V, "--registry", address]), 1)
        self.assertEqual(errors.getvalue().splitlines(), [errors.getvalue().rstrip("\n")])
        self.assertIn("100%25%0D::stop-commands::x%0A::add-mask::y", errors.getvalue())


if __name__ == "__main__":
    unittest.main()
