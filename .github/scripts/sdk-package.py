#!/usr/bin/env python3
"""Checks the packages of the SDKs, and gives them to npm and Maven Central.

Nobody can change a version that is published, so everything that can be wrong with a package is checked before it leaves
the repository. sdk-web.yml and sdk-android.yml check the packages on each pull request and for a release, and
publish-sdks.yml checks the files of the GitHub release again before it publishes them.

  web PACKAGE.tgz --version V                  checks the npm package
  android FOLDER --version V --out FILE.zip    checks the version in the Maven repository that Gradle wrote, and packs it
  android FILE.zip --version V                 checks such an archive again

  npm-tag VERSION                              prints the dist-tag of npm for this version
  npm-state PACKAGE.tgz --version V            prints "absent", or "published" when the version is complete: the same
                                               bytes, the dist-tags and the provenance. Fails when it is not complete, or
                                               when the publication would give a dist-tag to an older version
  npm-verify PACKAGE.tgz --version V           waits until npm has the version, then checks that it is complete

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


def require(condition: object, message: str) -> None:
    if not condition:
        raise PackageError(message)


def require_names(actual: Iterable[str], expected: Iterable[str], what: str = "the content") -> None:
    """Exactly these names, and each only once: when an archive has two files with one name, each program can take another."""
    has, needs = Counter(actual), Counter(expected)
    wrong = {"unexpected": sorted((has - needs).elements()), "missing": sorted((needs - has).elements())}
    require(has == needs, f"{what} is wrong: " + ", ".join(f"{word} {names}" for word, names in wrong.items() if names))


def json_object(name: str, data: str | bytes) -> dict:
    try:
        value = json.loads(data)
    except ValueError:
        value = None
    require(isinstance(value, dict), f"{name} is not a JSON object, but {data[:200]!r}")
    return value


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


def npm_header(file: tarfile.TarInfo) -> bytes:
    """The header of a file as npm 8 to 12 write it: no owner, no link, and a space behind each number."""

    def number(value: int, length: int) -> bytes:
        return f"{value:0{length - 2}o} \0".encode()

    begin = file.name.encode().ljust(100, b"\0") + number(file.mode, 8) + bytes(16) + number(file.size, 12) + number(file.mtime, 12)
    end = (b"0".ljust(101, b"\0") + b"ustar\x0000".ljust(72, b"\0") + number(0, 8) * 2).ljust(356, b"\0")
    # The checksum counts its own eight bytes as spaces.
    return begin + number(sum(begin + end) + 8 * ord(" "), 8) + end


def check_web(archive: Path, version: str) -> None:
    require(archive.name == f"kyberware-web-{version}.tgz", f"the file must be kyberware-web-{version}.tgz, not {archive.name}")
    size = archive.stat().st_size
    require(size <= NPM_MAX_BYTES, f"{archive.name} has {size} bytes, more than {NPM_MAX_BYTES}")
    unpacker = zlib.decompressobj(wbits=31)  # 31: a gzip file, with its checksum
    data = unpacker.decompress(archive.read_bytes())
    require(unpacker.eof and not unpacker.unused_data, f"{archive.name} must be one gzip file, with nothing behind it")
    with tarfile.open(fileobj=io.BytesIO(data)) as tar:
        members = tar.getmembers()
        require_names((m.name for m in members), (f"package/{name}" for name in NPM_FILES))
        require(all(m.isfile() for m in members), "the package has something that is not a file")
        content = {m.name: tar.extractfile(m).read() for m in members}
    # Python and npm do not read each unusual archive in the same way, so npm could install a file that Python does not see.
    # Therefore the archive must have exactly the bytes that npm writes for the files that Python found.
    usual = b"".join(npm_header(m) + content[m.name] + bytes(-m.size % 512) for m in members)
    require(data.rstrip(b"\0") == usual.rstrip(b"\0"), f"{archive.name} is not exactly what npm writes for these files")
    text = {name.removeprefix("package/"): file.decode("utf-8") for name, file in content.items()}

    package = json_object("package.json", text["package.json"])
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


def check_pom(pom: str, version: str) -> dict[str, str]:
    """Returns the scope of each dependency."""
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
        group, name, number, scope = (dependency.findtext(f"m:{key}", default="", namespaces=space)
                                      for key in ("groupId", "artifactId", "version", "scope"))
        require(re.fullmatch(r"[0-9]+(\.[0-9]+)+", number), f"POM: {name} needs a stable version, not '{number}'")
        scopes[f"{group}:{name}:{number}"] = scope
    # KyberwareConfig.Builder.okHttpClient has a type of OkHttp.
    require(any(name.startswith("com.squareup.okhttp3:okhttp:") and scope == "compile" for name, scope in scopes.items()),
            "POM: okhttp must have the scope compile, because the public API needs it")
    return scopes


def check_module(module: dict, version: str, files: dict[str, bytes], scopes: dict[str, str]) -> None:
    """Gradle reads this file and not the POM, so an Android app gets what stands here. Both must say the same."""

    def coordinates(entry: dict, number: object) -> str:
        return f"{entry.get('group')}:{entry.get('module')}:{number}"

    def usage(variant: dict) -> str:
        attributes = variant.get("attributes", {})
        return str(attributes.get("org.gradle.docstype") or attributes.get("org.gradle.usage"))

    component = module.get("component", {})
    own = coordinates(component, component.get("version"))
    require(own == f"{GROUP}:{ARTIFACT}:{version}", f".module: it is for {own}")
    public = {name for name, scope in scopes.items() if scope == "compile"}
    expected = {"java-api": (".aar", public), "java-runtime": (".aar", set(scopes)),
                "sources": ("-sources.jar", set()), "javadoc": ("-javadoc.jar", set())}
    variants = module.get("variants", [])
    require_names(map(usage, variants), list(expected), ".module: the list of the variants")
    for variant in variants:
        label = f".module: the variant {usage(variant)}"
        suffix, needs = expected[usage(variant)]
        # For example the address of a different module, or a version that wins over the one of a dependency.
        more = sorted(variant.keys() - {"name", "attributes", "dependencies", "files"})
        require(not more, f"{label} has more than its dependencies and its file: {more}")
        dependencies = variant.get("dependencies", [])
        has = {coordinates(entry, entry.get("version", {}).get("requires")) for entry in dependencies}
        require(has == needs, f"{label} must depend on {sorted(needs)}, not on {sorted(has)}")
        # A rule for a dependency applies to the whole app. For example, a strict version permits no newer one.
        rules = [entry for entry in dependencies
                 if entry.keys() != {"group", "module", "version"} or entry["version"].keys() != {"requires"}]
        require(not rules, f"{label} has a rule for a dependency: {rules}")
        name = f"{ARTIFACT}-{version}{suffix}"
        digests = {kind: hashlib.new(kind, files[name]).hexdigest() for kind in CHECKSUMS}
        require(variant.get("files") == [{"name": name, "url": name, "size": len(files[name])} | digests],
                f"{label} does not name the {name} of this package")


def check_android(source: Path, version: str, out: Path | None) -> None:
    files = read_maven(source, version)
    aar, pom, module, sources, javadoc = files.values()
    require(len(aar) <= AAR_MAX_BYTES, f"the AAR has {len(aar)} bytes, more than {AAR_MAX_BYTES}")
    check_module(json_object("the file .module", module), version, files, check_pom(pom.decode("utf-8"), version))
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


def address_of(request: str | urllib.request.Request) -> str:
    return request if isinstance(request, str) else request.full_url


def fetch(request: str | urllib.request.Request) -> bytes | None:
    """The body of an answer, or None for 404."""
    try:
        try:
            answer = urllib.request.urlopen(request, timeout=60)
        except urllib.error.HTTPError as error:
            answer = error  # an answer too, and its body can also stop in the middle
        with answer:
            status, body = answer.status, answer.read()
    except (OSError, http.client.HTTPException) as error:
        raise Unavailable(f"no answer from {address_of(request)}: {error}") from error
    if status == 404:
        return None
    if not 200 <= status < 300:
        kind = Unavailable if status == 429 or status >= 500 else PackageError
        raise kind(f"HTTP {status} from {address_of(request)}: {body.decode('utf-8', 'replace')[:2000]}")
    return body


def fetch_json(request: str | urllib.request.Request) -> dict | None:
    """The JSON object of an answer, or None for 404. Something else, such as the page of a proxy, is no answer."""
    body = fetch(request)
    try:
        return None if body is None else json_object(address_of(request), body)
    except PackageError as error:
        raise Unavailable(str(error)) from error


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
    # The answer can be five minutes old, but not with this parameter. The npm client also sends it before a change.
    document = fetch_json(f"{registry}/{NPM_NAME.replace('/', '%2f')}?write=true")
    require(document is not None, f"npm does not know {NPM_NAME}. A person must publish its first version, which is empty: "
            "the header of publish-sdks.yml has the set-up")
    return document


def npm_state(document: dict, archive: Path, version: str) -> str:
    versions, tags, tag = document.get("versions", {}), document.get("dist-tags", {}), npm_tag(version)

    def newest(name: str) -> str | None:
        """The version that this dist-tag must name. npm has another order, and it does not compare the versions."""
        return max((v for v in versions if VERSION.fullmatch(v) and npm_tag(v) == name), key=order, default=None)

    def correction(name: str, wanted: str) -> str:
        return f"Correct it with your npm account: npm dist-tag add {NPM_NAME}@{wanted} {name}"

    # npm can give latest to the first version of a package, whatever --tag says.
    latest = tags.get("latest", "")
    require("-" not in latest, f"latest is the pre-release {latest}, and `npm install {NPM_NAME}` installs it. "
            + correction("latest", newest("latest") or "0.0.0"))
    last = newest(tag)
    if version not in versions:
        # A version cannot come without a dist-tag, and `npm install <name>@<tag>` must not go back to an older one.
        require(last is None or order(last) < order(version),
                f"npm has {last} already, and the older {version} would take the dist-tag {tag} away from it")
        return "absent"
    dist = versions[version]["dist"]
    own = "sha512-" + base64.b64encode(hashlib.sha512(archive.read_bytes()).digest()).decode()
    require(dist.get("integrity") == own, f"npm has {NPM_NAME}@{version} with other bytes than {archive.name}")
    # A person can correct the dist-tag, but not a missing provenance. So the dist-tag comes first.
    require(tags.get(tag) == last, f"the dist-tag {tag} names {tags.get(tag)}, not {last}. {correction(tag, last)}")
    require("attestations" in dist, f"npm has no provenance for {version}, and nobody can add it to a published version")
    return "published"


def npm_verify(registry: str, archive: Path, version: str, wait: float) -> None:
    document: dict = {}

    def ready() -> bool:
        nonlocal document
        document = npm_document(registry)
        return version in document.get("versions", {})

    wait_until(ready, wait, f"npm does not show {version}")
    npm_state(document, archive, version)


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


def central_request(
    central: str, path: str, data: bytes = b"", content_type: str | None = None
) -> urllib.request.Request:
    user, password = os.environ["MAVEN_CENTRAL_USERNAME"], os.environ["MAVEN_CENTRAL_PASSWORD"]
    request = urllib.request.Request(f"{central}/api/v1/publisher/{path}", data=data, method="POST")
    request.add_header("Authorization", "Bearer " + base64.b64encode(f"{user}:{password}".encode()).decode())
    if content_type is not None:
        request.add_header("Content-Type", content_type)
    return request


def central_publish(central: str, bundle: Path, version: str, wait: float) -> None:
    boundary = uuid.uuid4().hex
    head = (f'--{boundary}\r\nContent-Disposition: form-data; name="bundle"; filename="{bundle.name}"\r\n'
            "Content-Type: application/octet-stream\r\n\r\n").encode()
    body = head + bundle.read_bytes() + f"\r\n--{boundary}--\r\n".encode()
    # AUTOMATIC: a person has approved the job already.
    path = f"upload?name={GROUP}:{ARTIFACT}:{version}&publishingType=AUTOMATIC"
    try:
        answer = fetch(central_request(central, path, body, f"multipart/form-data; boundary={boundary}"))
    except Unavailable as error:
        raise PackageError(f"{error}. The bundle can be there in spite of this: look at {DEPLOYMENTS}") from error
    require(answer is not None, f"{central} does not know {path}")
    deployment = answer.decode("utf-8", "replace").strip()
    require(re.fullmatch(r"[0-9A-Za-z-]+", deployment), f"unexpected answer of the upload: {deployment[:200]}")
    print(f"deployment {deployment}", flush=True)

    seen = ""

    def published() -> bool:
        nonlocal seen
        # The bundle is there, so an answer that does not say its state is only a reason to ask again.
        status = fetch_json(central_request(central, f"status?id={deployment}")) or {}
        state = str(status.get("deploymentState"))
        require(state != "FAILED", f"Maven Central refused the bundle: {json.dumps(status.get('errors'), indent=2)}")
        if state != seen and re.fullmatch(r"[A-Z_]+", state):
            print(state, flush=True)
            seen = state
        return state == "PUBLISHED"

    wait_until(published, wait, f"the deployment {deployment} is not published (see {DEPLOYMENTS})")


def central_verify(repository: str, archive: Path, version: str, wait: float) -> None:
    wait_until(lambda: central_state(repository, archive, version) == "published", wait,
               f"{repository} does not have the complete {version}")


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
    except Exception as error:  # all of them: a damaged package can raise many types, and a traceback is not one line
        message = str(error) if isinstance(error, PackageError) else f"{type(error).__name__}: {error}"
        # A command for the workflow is one line, so the line breaks are encoded as the runner expects them.
        message = message.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")
        print(f"::error::{message}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
