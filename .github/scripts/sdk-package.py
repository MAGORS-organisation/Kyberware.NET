#!/usr/bin/env python3
"""Checks the packages of the SDKs, and gives them to npm and Maven Central.

Nobody can change a version that is published, so everything that can be wrong with a package is checked before it leaves
the repository. sdk-web.yml and sdk-android.yml check the packages on each pull request and for a release, and
publish-sdks.yml checks the files of the GitHub release again before it publishes them.

  web PACKAGE.tgz --version V                  checks the npm package
  android FOLDER --version V --out FILE.zip    checks the version in the Maven repository that Gradle wrote, and packs it
  android FILE.zip --version V                 checks such an archive again

  npm-tag VERSION                              prints the dist-tag of npm for this version
  npm-state PACKAGE.tgz --version V            prints "absent" or "published". Fails when npm has other bytes, or when the
                                               publication would give a dist-tag to an older version
  npm-verify PACKAGE.tgz --version V           waits for npm, then checks the bytes, the dist-tags and the provenance

  central-state FILE.zip --version V           prints "absent", "incomplete" or "published". Fails when Maven Central has
                                               other bytes
  central-bundle FILE.zip --version V --out BUNDLE.zip
                                               signs the files with the key in MAVEN_GPG_KEY, whose passphrase is in
                                               MAVEN_GPG_PASSPHRASE
  central-publish BUNDLE.zip --version V       uploads the bundle and waits until it is published. The token is in
                                               MAVEN_CENTRAL_USERNAME and MAVEN_CENTRAL_PASSWORD
  central-verify FILE.zip --version V          waits for the files on Maven Central and compares them

A problem is one ::error:: line on standard error, because a workflow reads the answer from standard output. The exit code
is then 1. Python 3.12, standard library only.
"""

from __future__ import annotations

import argparse
import base64
import gzip
import hashlib
import http.client
import io
import json
import os
import re
import subprocess
import sys
import tarfile
import tempfile
import time
import urllib.error
import urllib.request
import uuid
import xml.etree.ElementTree as ET
import zipfile
import zlib
from collections import Counter
from collections.abc import Callable, Iterable
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]

# The versioning rule of CHANGELOG.md, in the order of the stages. An in-progress version (-dev) is never released.
VERSION = re.compile(r"([0-9]+)\.([0-9]+)\.([0-9]+)(?:-(a|b|RC)([1-9]))?")
STAGES = ("a", "b", "RC", None)
# Only a stable version gets latest, because `npm install <name>` installs it.
DIST_TAGS = {"a": "alpha", "b": "beta", "RC": "next", None: "latest"}

NPM_NAME = "@kyberware/web"
NPM_FILES = {
    "LICENSE", "README.md", "package.json",
    "dist/index.js", "dist/index.js.map", "dist/index.d.ts",
    "dist/index.cjs", "dist/index.cjs.map", "dist/index.d.cts",
    "dist/kyberware.global.js", "dist/kyberware.global.js.map", "dist/kyberware.global.d.ts",
}
NPM_MAX_BYTES = 200_000
# npm compares the address with the repository of the workflow, letter by letter.
NPM_REPOSITORY = {"type": "git", "url": "git+https://github.com/MAGORS-organisation/Kyberware.NET.git", "directory": "sdk/web"}

GROUP, ARTIFACT = "net.kyberware", "kyberware-sdk"
MAVEN_FILES = (".aar", ".pom", ".module", "-sources.jar", "-javadoc.jar")
MAVEN_LICENCE = "META-INF/net/kyberware/kyberware-sdk/LICENSE.txt"
AAR_MAX_BYTES = 400_000
CHECKSUMS = ("md5", "sha1", "sha256", "sha512")
DEPLOYMENTS = "https://central.sonatype.com/publishing/deployments"


class PackageError(Exception):
    """Something is wrong with a package or with a registry. The message is for the log of the workflow."""


class Unavailable(PackageError):
    """A registry does not answer, or has a problem of its own. The same request can work later."""


# What the command line reports in one line: also a file that is missing or that nobody can unpack.
PROBLEMS = (PackageError, OSError, EOFError, tarfile.TarError, zipfile.BadZipFile, zlib.error)


def require(condition: object, message: str) -> None:
    if not condition:
        raise PackageError(message)


def require_names(actual: Iterable[str], expected: Iterable[str]) -> None:
    """Exactly these names, and each only once: when an archive has two files with one name, each program can take another."""
    has, needs = Counter(actual), Counter(expected)
    wrong = {"unexpected": sorted((has - needs).elements()), "missing": sorted((needs - has).elements())}
    require(has == needs, "the content is wrong: " + ", ".join(f"{word} {names}" for word, names in wrong.items() if names))


def parse(version: str) -> re.Match[str]:
    match = VERSION.fullmatch(version)
    require(match, f"'{version}' is not a release: it breaks the versioning rule of CHANGELOG.md")
    return match


def npm_tag(version: str) -> str:
    return DIST_TAGS[parse(version).group(4)]


def order(version: str) -> tuple[int, ...]:
    """The order of the releases. npm has a different one: it sorts RC1 before a1."""
    major, minor, patch, stage, number = parse(version).groups()
    return int(major), int(minor), int(patch), STAGES.index(stage), int(number or 0)


# ==== The npm package =================================================================================================


def check_web(archive: Path, version: str) -> None:
    require(archive.name == f"kyberware-web-{version}.tgz", f"the file must be kyberware-web-{version}.tgz, not {archive.name}")
    size = archive.stat().st_size
    require(size <= NPM_MAX_BYTES, f"{archive.name} has {size} bytes, more than {NPM_MAX_BYTES}")
    # Unpacked completely first, because the checksum of a gzip file is at its end, where tarfile does not look.
    with tarfile.open(fileobj=io.BytesIO(gzip.decompress(archive.read_bytes()))) as tar:
        members = tar.getmembers()
        require_names((m.name for m in members), (f"package/{name}" for name in NPM_FILES))
        require(all(m.isfile() for m in members), "the package has something that is not a file")
        text = {m.name.removeprefix("package/"): tar.extractfile(m).read().decode("utf-8") for m in members}

    package = json.loads(text["package.json"])
    expected = {"name": NPM_NAME, "version": version, "license": "MIT", "type": "module", "repository": NPM_REPOSITORY}
    for key, value in expected.items():
        require(package.get(key) == value, f"package.json: {key} must be {value}, not {package.get(key)}")
    require(package.get("publishConfig", {}).get("access") == "public", "package.json: publishConfig.access must be public")
    for key in ("private", "dependencies", "peerDependencies", "optionalDependencies", "bundledDependencies",
                "bundleDependencies"):
        require(not package.get(key), f"package.json: the package must not have {key}")
    for script in ("preinstall", "install", "postinstall", "prepare"):
        require(script not in package.get("scripts", {}), f"package.json: {script} runs at the installation of the package")
    for entry in [package.get("main"), package.get("module"), package.get("types"), *targets(package.get("exports"))]:
        require(str(entry).removeprefix("./") in NPM_FILES, f"package.json names {entry}, which is not in the package")

    require(text["LICENSE"] == (ROOT / "sdk/web/LICENSE").read_text(encoding="utf-8"), "LICENSE differs from sdk/web/LICENSE")
    for name in ("dist/index.js", "dist/index.cjs", "dist/kyberware.global.js"):
        notice = f"/*! {NPM_NAME} v{version} | MIT License | "
        begin = text[name].removeprefix("'use strict';").lstrip()
        require(begin.startswith(notice), f"{name} does not start with the licence notice")
    # npm shows the README on a page of its own, where a relative address leads nowhere.
    relative = re.findall(r"\]\((?!https://|#)([^)]*)\)", text["README.md"])
    require(not relative, f"README.md has relative addresses: {relative}")
    print(f"{archive.name} is complete ({size:,} of {NPM_MAX_BYTES:,} bytes)")


def targets(value: object) -> list[object]:
    """Each file that the member `exports` of package.json names."""
    return [t for v in value.values() for t in targets(v)] if isinstance(value, dict) else [value]


# ==== The Maven package ===============================================================================================


def maven_names(version: str) -> list[str]:
    return [f"{ARTIFACT}-{version}{suffix}" for suffix in MAVEN_FILES]


def maven_path(version: str) -> str:
    return f"{GROUP.replace('.', '/')}/{ARTIFACT}/{version}"


def with_checksums(files: dict[str, bytes]) -> dict[str, bytes]:
    """The files with their checksums. A signature needs none."""
    checksums = {f"{name}.{kind}": hashlib.new(kind, data).hexdigest().encode()
                 for name, data in files.items() if not name.endswith(".asc") for kind in CHECKSUMS}
    return files | checksums


def read_maven(source: Path, version: str) -> dict[str, bytes]:
    """The five files of the version, compared with their checksums: from a Maven repository or from an archive of one."""
    folder = maven_path(version)
    if source.is_dir():
        require((source / folder).is_dir(), f"{source} does not have {folder}")
        content = {f"{folder}/{path.name}": path.read_bytes() for path in (source / folder).iterdir()}
        names = list(content)
    else:
        with zipfile.ZipFile(source) as z:
            names = z.namelist()
            content = {name: z.read(name) for name in names}
    files = [f"{folder}/{name}" for name in maven_names(version)]
    require_names(names, [*files, *(f"{file}.{kind}" for file in files for kind in CHECKSUMS)])
    for file in files:
        for kind in CHECKSUMS:
            own = hashlib.new(kind, content[file]).hexdigest().encode()
            require(content[f"{file}.{kind}"].strip() == own, f"{file}.{kind} does not match")
    return {Path(file).name: content[file] for file in files}


def check_pom(pom: str, version: str) -> None:
    # Gradle writes no document type. Without one, the parser has no entities to expand.
    require("<!DOCTYPE" not in pom, "POM: a document type is not permitted")
    root = ET.fromstring(pom)
    space = {"m": "http://maven.apache.org/POM/4.0.0"}

    def value(path: str) -> str:
        return (root.findtext("m:" + path.replace("/", "/m:"), default="", namespaces=space) or "").strip()

    expected = {"groupId": GROUP, "artifactId": ARTIFACT, "version": version, "packaging": "aar", "scm/tag": f"v{version}",
                "licenses/license/name": "MIT License", "licenses/license/url": "https://opensource.org/licenses/MIT"}
    for path, text in expected.items():
        require(value(path) == text, f"POM: {path} must be {text}, not '{value(path)}'")
    # Maven Central demands these too: https://central.sonatype.org/publish/requirements/
    for path in ("name", "description", "url", "developers/developer/name", "developers/developer/email", "scm/connection",
                 "scm/developerConnection", "scm/url"):
        require(value(path), f"POM: {path} is missing")
    scopes = {}
    for dependency in root.findall("m:dependencies/m:dependency", space):
        name = dependency.findtext("m:artifactId", namespaces=space)
        number = dependency.findtext("m:version", default="", namespaces=space)
        require(re.fullmatch(r"[0-9]+(\.[0-9]+)+", number), f"POM: {name} needs a stable version, not '{number}'")
        scopes[name] = dependency.findtext("m:scope", namespaces=space)
    # KyberwareConfig.Builder.okHttpClient has a type of OkHttp.
    require(scopes.get("okhttp") == "compile", "POM: okhttp must have the scope compile, because the public API needs it")


def check_android(source: Path, version: str, out: Path | None) -> None:
    files = read_maven(source, version)
    aar, pom, _, sources, javadoc = files.values()
    require(len(aar) <= AAR_MAX_BYTES, f"the AAR has {len(aar)} bytes, more than {AAR_MAX_BYTES}")
    check_pom(pom.decode("utf-8"), version)
    with zipfile.ZipFile(io.BytesIO(aar)) as z, zipfile.ZipFile(io.BytesIO(z.read("classes.jar"))) as classes:
        require("proguard.txt" in z.namelist(), "the AAR has no rules for R8")
        licence = classes.read(MAVEN_LICENCE) if MAVEN_LICENCE in classes.namelist() else b""
        require(licence == (ROOT / "sdk/android/LICENSE").read_bytes(), "the AAR does not have sdk/android/LICENSE")
        # A class file stores a text as the byte 1, the length in two bytes, and the text.
        constant = b"\x01" + len(version).to_bytes(2) + version.encode()
        require(constant in classes.read("net/kyberware/sdk/Kyberware.class"), f"Kyberware.VERSION in the AAR is not {version}")
    with zipfile.ZipFile(io.BytesIO(sources)) as z:
        require("net/kyberware/sdk/Kyberware.kt" in z.namelist(), "the sources are missing")
    with zipfile.ZipFile(io.BytesIO(javadoc)) as z:
        pages = z.namelist()
        require("net/kyberware/sdk/Kyberware.html" in pages, "the documentation is missing")
        require(not any("/internal/" in page for page in pages), "the documentation shows internal classes")
    if out is not None:
        write_maven(out, files, version)
    print(f"{ARTIFACT} {version} is complete (AAR: {len(aar):,} of {AAR_MAX_BYTES:,} bytes)")


def write_maven(path: Path, files: dict[str, bytes], version: str) -> None:
    """Writes an archive in the layout of a Maven repository. The same files give the same bytes."""
    with zipfile.ZipFile(path, "w") as z:
        for name, data in sorted(with_checksums(files).items()):
            entry = zipfile.ZipInfo(f"{maven_path(version)}/{name}", date_time=(1980, 1, 1, 0, 0, 0))
            entry.compress_type = zipfile.ZIP_DEFLATED
            entry.create_system = 3  # Unix, also on Windows
            entry.external_attr = 0o644 << 16
            z.writestr(entry, data)


# ==== Requests ========================================================================================================


def fetch(request: str | urllib.request.Request) -> bytes | None:
    """The body of an answer, or None for 404."""
    address = request if isinstance(request, str) else request.full_url
    try:
        with urllib.request.urlopen(request, timeout=60) as answer:
            return answer.read()
    except urllib.error.HTTPError as error:
        if error.code == 404:
            return None
        body = error.read().decode("utf-8", "replace")[:2000]
        kind = Unavailable if error.code == 429 or error.code >= 500 else PackageError
        raise kind(f"HTTP {error.code} from {address}: {body}") from error
    except (OSError, http.client.HTTPException) as error:
        raise Unavailable(f"no answer from {address}: {error}") from error


def wait_until(ready: Callable[[], bool], seconds: float, failure: str) -> None:
    """Asks again and again. A registry that does not answer for a moment does not end a publication."""
    end = time.monotonic() + seconds
    while True:
        problem = ""
        try:
            if ready():
                return
        except Unavailable as error:
            problem = f" ({error})"
        require(time.monotonic() < end, f"{failure} after {seconds:.0f} s{problem}")
        time.sleep(min(15, max(0.01, seconds / 20)))


# ==== npm =============================================================================================================


def npm_document(registry: str) -> dict:
    body = fetch(f"{registry}/{NPM_NAME.replace('/', '%2f')}")
    require(body is not None, f"npm does not know {NPM_NAME}. A person must publish its first version, which is empty: "
            "the header of publish-sdks.yml has the set-up")
    return json.loads(body)


def npm_state(document: dict, archive: Path, version: str) -> str:
    versions, tags, tag = document.get("versions", {}), document.get("dist-tags", {}), npm_tag(version)
    # npm can give latest to the first version of a package, whatever --tag says.
    latest = tags.get("latest", "")
    stable = max((v for v in versions if "-" not in v), key=order, default="0.0.0")
    require("-" not in latest, f"latest is the pre-release {latest}, and `npm install {NPM_NAME}` installs it. Correct it with "
            f"your npm account: npm dist-tag add {NPM_NAME}@{stable} latest")
    if version not in versions:
        # A version cannot come without a dist-tag, and `npm install <name>@<tag>` must not go back to an older one.
        newer = tags.get(tag)
        require(newer is None or order(newer) < order(version), f"npm has {newer} with the dist-tag {tag}, and the older "
                f"{version} would take the tag away from it")
        return "absent"
    own = "sha512-" + base64.b64encode(hashlib.sha512(archive.read_bytes()).digest()).decode()
    require(versions[version]["dist"].get("integrity") == own,
            f"npm has {NPM_NAME}@{version} with other bytes than {archive.name}")
    return "published"


def npm_verify(registry: str, archive: Path, version: str, wait: float) -> None:
    document: dict = {}

    def ready() -> bool:
        nonlocal document
        document = npm_document(registry)
        return version in document.get("versions", {})

    wait_until(ready, wait, f"npm does not show {version}")
    npm_state(document, archive, version)
    tag, tags = npm_tag(version), document["dist-tags"]
    require(tags.get(tag) == version, f"the dist-tag {tag} must be {version}, not {tags.get(tag)}")
    require("attestations" in document["versions"][version]["dist"], "npm has no provenance for this version")


# ==== Maven Central ===================================================================================================


def central_state(repository: str, archive: Path, version: str) -> str:
    parse(version)
    files = read_maven(archive, version)
    present = {name: fetch(f"{repository}/{maven_path(version)}/{name}") for name in files}
    wrong = [name for name, data in files.items() if present[name] not in (None, data)]
    require(not wrong, f"Maven Central has {version} with other files: {wrong}")
    missing = [name for name in files if present[name] is None]
    return "published" if not missing else "absent" if len(missing) == len(files) else "incomplete"


def central_bundle(archive: Path, version: str, out: Path) -> None:
    """Adds a signature to each file, with a key ring that exists only for this call."""
    files = read_maven(archive, version)
    signed = dict(files)
    with tempfile.TemporaryDirectory() as folder:
        environment = {**os.environ, "GNUPGHOME": folder}

        def gpg(purpose: str, *arguments: str, stdin: str = "") -> str:
            result = subprocess.run(["gpg", "--batch", "--status-fd", "1", *arguments], input=stdin, env=environment,
                                    capture_output=True, encoding="utf-8", errors="replace", check=False)
            require(result.returncode == 0, f"gpg cannot {purpose}: {result.stderr.strip()}")
            return result.stdout

        gpg("import MAVEN_GPG_KEY", "--import", stdin=os.environ["MAVEN_GPG_KEY"])
        listing = gpg("list the key", "--list-secret-keys", "--with-colons").splitlines()
        keys = [listing[i + 1].split(":")[9] for i, line in enumerate(listing) if line.startswith("sec:")]
        require(len(keys) == 1, f"MAVEN_GPG_KEY must have one secret key, not {len(keys)}")
        for name, data in files.items():
            path = Path(folder) / name
            path.write_bytes(data)
            # The "!" is for the primary key: Maven Central does not know the subkeys.
            gpg(f"sign {name}", "--pinentry-mode", "loopback", "--passphrase-fd", "0", "--local-user", f"{keys[0]}!", "--armor",
                "--detach-sign", str(path), stdin=os.environ.get("MAVEN_GPG_PASSPHRASE", ""))
            status = gpg(f"verify the signature of {name}", "--verify", f"{path}.asc", str(path))
            require(re.search(rf"VALIDSIG {keys[0]} ", status), f"the signature of {name} is not from the key {keys[0]}")
            signed[f"{name}.asc"] = Path(f"{path}.asc").read_bytes()
    write_maven(out, signed, version)


def central_request(central: str, path: str, data: bytes = b"", content_type: str | None = None) -> bytes:
    user, password = os.environ["MAVEN_CENTRAL_USERNAME"], os.environ["MAVEN_CENTRAL_PASSWORD"]
    request = urllib.request.Request(f"{central}/api/v1/publisher/{path}", data=data, method="POST")
    request.add_header("Authorization", "Bearer " + base64.b64encode(f"{user}:{password}".encode()).decode())
    if content_type is not None:
        request.add_header("Content-Type", content_type)
    body = fetch(request)
    require(body is not None, f"Maven Central does not know {path}")
    return body


def central_publish(central: str, bundle: Path, version: str, wait: float) -> None:
    boundary = uuid.uuid4().hex
    head = (f'--{boundary}\r\nContent-Disposition: form-data; name="bundle"; filename="{bundle.name}"\r\n'
            "Content-Type: application/octet-stream\r\n\r\n").encode()
    body = head + bundle.read_bytes() + f"\r\n--{boundary}--\r\n".encode()
    # AUTOMATIC: a person has approved the job already.
    path = f"upload?name={GROUP}:{ARTIFACT}:{version}&publishingType=AUTOMATIC"
    try:
        deployment = central_request(central, path, body, f"multipart/form-data; boundary={boundary}").decode().strip()
    except Unavailable as error:
        raise PackageError(f"{error}. The bundle can be there in spite of this: look at {DEPLOYMENTS}") from error
    require(re.fullmatch(r"[0-9A-Za-z-]+", deployment), f"unexpected answer of the upload: {deployment[:200]}")
    print(f"deployment {deployment}", flush=True)

    seen = ""

    def published() -> bool:
        nonlocal seen
        status = json.loads(central_request(central, f"status?id={deployment}"))
        state = status["deploymentState"]
        require(state != "FAILED", f"Maven Central refused the bundle: {json.dumps(status.get('errors'), indent=2)}")
        if state != seen and re.fullmatch(r"[A-Z_]+", state):
            print(state, flush=True)
            seen = state
        return state == "PUBLISHED"

    wait_until(published, wait, f"the deployment {deployment} is not published (see {DEPLOYMENTS})")


def central_verify(repository: str, archive: Path, version: str, wait: float) -> None:
    wait_until(lambda: central_state(repository, archive, version) == "published", wait, f"{repository} does not have {version}")


# ======================================================================================================================


def main(arguments: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Checks the packages of the SDKs, and gives them to npm and Maven Central.")
    commands = parser.add_subparsers(dest="command", required=True)

    def command(name: str, handler: Callable[[argparse.Namespace], object], path: str = "archive") -> argparse.ArgumentParser:
        sub = commands.add_parser(name)
        sub.add_argument(path, type=Path)
        sub.add_argument("--version", required=True)
        sub.set_defaults(handler=handler)
        return sub

    def waits(sub: argparse.ArgumentParser) -> argparse.ArgumentParser:
        sub.add_argument("--wait", type=float, default=1800, help="seconds to wait for the registry (default: 1800)")
        return sub

    tag = commands.add_parser("npm-tag")
    tag.add_argument("version")
    tag.set_defaults(handler=lambda o: print(npm_tag(o.version)))
    command("web", lambda o: check_web(o.archive, o.version))
    command("android", lambda o: check_android(o.source, o.version, o.out), "source").add_argument("--out", type=Path)

    npm = [
        command("npm-state", lambda o: print(npm_state(npm_document(o.registry), o.archive, o.version))),
        waits(command("npm-verify", lambda o: npm_verify(o.registry, o.archive, o.version, o.wait))),
    ]
    for sub in npm:
        sub.add_argument("--registry", default="https://registry.npmjs.org")
    repository = [
        command("central-state", lambda o: print(central_state(o.repository, o.archive, o.version))),
        waits(command("central-verify", lambda o: central_verify(o.repository, o.archive, o.version, o.wait))),
    ]
    for sub in repository:
        sub.add_argument("--repository", default="https://repo1.maven.org/maven2")
    bundle = command("central-bundle", lambda o: central_bundle(o.archive, o.version, o.out))
    bundle.add_argument("--out", type=Path, required=True)
    publish = waits(command("central-publish", lambda o: central_publish(o.central, o.archive, o.version, o.wait)))
    publish.add_argument("--central", default="https://central.sonatype.com")

    options = parser.parse_args(arguments)
    try:
        options.handler(options)
    except PROBLEMS as error:
        # A command for the workflow is one line, so the line breaks are encoded as the runner expects them.
        message = str(error).replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")
        print(f"::error::{message}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
