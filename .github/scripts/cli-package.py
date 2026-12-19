#!/usr/bin/env python3
"""Builds, starts and collects the release archives of the Kyberware CLI.

    python .github/scripts/cli-package.py package --rid <rid> [--version <v>] [--out <dir>] [--smoke always|auto|never]
    python .github/scripts/cli-package.py smoke --archive <file> --rid <rid> [--smoke always|auto]
    python .github/scripts/cli-package.py collect --dir <dir> --version <v> [--require-smoke <rid>[,<rid>...]]

package  Publishes src/Kyberware.Cli for one runtime identifier as one self-contained, single-file, ReadyToRun
         program (the "Release binaries" properties of Kyberware.Cli.csproj). The restore is locked against a release
         lock derived from src/Kyberware.Cli/packages.lock.json, so every NuGet package of the program is pinned by
         content hash and no second lock file has to be kept in step. The program is checked, archived with LICENSE,
         NOTICE and a generated THIRD-PARTY-NOTICES.txt, and described in <archive>.manifest.json; unless --smoke never,
         the archive is then started as the smoke subcommand does. --out (default artifacts/cli) ends up holding the
         archive, its manifest and its smoke record.
smoke    Unpacks an archive with the operating system's own tool and starts the program in it, with an empty
         configuration directory and no network: --version, --help, the four completion scripts, one completion,
         profile list and whoami. Writes <archive>.smoke.json. Needs no .NET.
collect  Checks the six archives of a release, their manifests and smoke records (release job), writes
         kyberware-cli-<v>-sha256sums.txt and the runtime and Gates line for the release notes.

release.yml and ci.yml call it with the same runtime identifiers on the same hosts, so a packaging break shows on the
pull request, not on the tag. Archives are deterministic: sorted entries, mtime SOURCE_DATE_EPOCH (else the time of the
last commit), owner 0, gzip without a name or time. Python 3.12, standard library only.

Exit codes: 0 success, 1 failure, 2 usage error.
"""

from __future__ import annotations

import argparse
import gzip
import hashlib
import io
import json
import os
import platform
import re
import shutil
import struct
import subprocess
import sys
import tarfile
import tempfile
import time
import zipfile
from collections.abc import Callable
from dataclasses import dataclass
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
PROJECT = Path("src/Kyberware.Cli/Kyberware.Cli.csproj")
LOCK = Path("src/Kyberware.Cli/packages.lock.json")
FRAMEWORK = "net11.0"

# The release regex of release.yml (job "Version from tag").
RELEASE_PATTERN = re.compile(r"[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?")
ARCHIVE_PATTERN = re.compile(r"kyberware-cli-(?P<version>.+)-(?P<os>windows|linux|macos)-(?P<arch>x64|arm64)\.(?P<ext>zip|tar\.gz)")

SMOKE_TIMEOUT_SECONDS = 60
MINIMUM_PROGRAM_BYTES = 20 * 1024 * 1024

# The 19 root commands of `kyberware --help`, in help order.
ROOT_COMMANDS = (
    "login", "logout", "whoami", "profile", "status", "setup", "links", "domains", "apps", "webhooks", "stats",
    "watch", "abuse", "keys", "workspace", "workspaces", "privacy", "export", "completion",
)
COMPLETION_SHELLS = ("powershell", "bash", "zsh", "fish")


@dataclass(frozen=True)
class Target:
    """One runtime identifier: its words in asset names, its archive and the header its program must have."""

    rid: str
    os: str
    arch: str
    system: str
    header: str
    machine: int

    @property
    def windows(self) -> bool:
        return self.os == "windows"

    @property
    def extension(self) -> str:
        return "zip" if self.windows else "tar.gz"

    @property
    def program(self) -> str:
        return "kyberware.exe" if self.windows else "kyberware"

    def archive(self, release: str) -> str:
        return f"kyberware-cli-{release}-{self.os}-{self.arch}.{self.extension}"

    def folder(self, release: str) -> str:
        return f"kyberware-cli-{release}-{self.os}-{self.arch}"


# In the order of the release notes table. machine: PE machine, ELF e_machine or Mach-O cputype.
TARGETS = (
    Target("win-x64", "windows", "x64", "Windows x64", "PE", 0x8664),
    Target("win-arm64", "windows", "arm64", "Windows Arm64", "PE", 0xAA64),
    Target("linux-x64", "linux", "x64", "Linux x64", "ELF", 0x3E),
    Target("linux-arm64", "linux", "arm64", "Linux Arm64", "ELF", 0xB7),
    Target("osx-x64", "macos", "x64", "macOS Intel", "Mach-O", 0x01000007),
    Target("osx-arm64", "macos", "arm64", "macOS Apple silicon", "Mach-O", 0x0100000C),
)
BY_RID = {t.rid: t for t in TARGETS}


@dataclass(frozen=True)
class Notice:
    """A bundled component: its name, licence, copyright line and project address."""

    name: str
    licence: str
    copyright: str
    project: str
    # Where the copyright line was copied from, verbatim, at the version the lock pinned when it was written.
    source: str


# Every package of the release lock needs an entry; project entries (kyberware.domain) are skipped.
NOTICES = {
    "system.commandline": Notice(
        "System.CommandLine", "MIT", "Copyright © .NET Foundation and Contributors",
        "https://github.com/dotnet/command-line-api",
        "https://github.com/dotnet/dotnet/blob/v10.0.15/src/command-line-api/LICENSE.md"),
    "spectre.console": Notice(
        "Spectre.Console", "MIT", "Copyright (c) 2020 Patrik Svensson, Phil Scott, Nils Andresen",
        "https://github.com/spectreconsole/spectre.console",
        "https://github.com/spectreconsole/spectre.console/blob/0.57.2/LICENSE.md"),
    "spectre.console.ansi": Notice(
        "Spectre.Console.Ansi", "MIT", "Copyright (c) 2020 Patrik Svensson, Phil Scott, Nils Andresen",
        "https://github.com/spectreconsole/spectre.console",
        "https://github.com/spectreconsole/spectre.console/blob/0.57.2/LICENSE.md"),
    "yamldotnet": Notice(
        "YamlDotNet", "MIT", "Copyright (c) 2008, 2009, 2010, 2011, 2012, 2013, 2014 Antoine Aubry and contributors",
        "https://github.com/aaubry/YamlDotNet",
        "https://github.com/aaubry/YamlDotNet/blob/v18.1.0/LICENSE.txt"),
    "microsoft.netcore.app": Notice(
        "Microsoft.NETCore.App", "MIT", "Copyright (c) .NET Foundation and Contributors",
        "https://github.com/dotnet/runtime",
        "https://github.com/dotnet/dotnet/blob/v11.0.0/src/runtime/LICENSE.TXT"),
}

LICENCE_TEXTS = {
    "MIT": """\
MIT License

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
""",
}

NU1004_HINT = (
    "The release lock derived from src/Kyberware.Cli/packages.lock.json no longer matches the release build: a package "
    "now has runtime-specific assets. Run dotnet restore src/Kyberware.Cli/Kyberware.Cli.csproj --force-evaluate in a "
    "shell where CI is not set; if the lock does not change, the derivation in .github/scripts/cli-package.py needs "
    "those assets."
)


class Failure(Exception):
    """A check failed: exit code 1."""


class UsageError(Exception):
    """The command line is wrong: exit code 2."""


# ---- helpers -------------------------------------------------------------------------------------------------------


def info(text: str) -> None:
    print(text, flush=True)


def summary(markdown: str) -> None:
    path = os.environ.get("GITHUB_STEP_SUMMARY")
    if path:
        with open(path, "a", encoding="utf-8", newline="\n") as handle:
            handle.write(markdown)


def sha256_of(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for block in iter(lambda: handle.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def write_json(path: Path, value: dict[str, object]) -> None:
    path.write_text(json.dumps(value, indent=2, ensure_ascii=False) + "\n", encoding="utf-8", newline="\n")


def read_json(path: Path) -> object:
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError) as error:
        raise Failure(f"{path}: cannot read it as JSON: {error}") from error


def release_of(version: str) -> str:
    """The release without build metadata (${VERSION%%+*}): the version in file names and in --version."""
    return version.split("+", 1)[0]


def check_version(version: str) -> str:
    if not RELEASE_PATTERN.fullmatch(version):
        raise UsageError(f"'{version}' is not MAJOR.MINOR.PATCH[-prerelease][+build], the release form of release.yml.")
    return version


def dotnet_environment() -> dict[str, str]:
    """The environment for dotnet: never VERSION, which MSBuild would read as $(Version)."""
    dropped = {"VERSION", "VERSIONPREFIX", "VERSIONSUFFIX"}
    environment = {k: v for k, v in os.environ.items() if k.upper() not in dropped}
    environment.setdefault("DOTNET_NOLOGO", "1")
    environment.setdefault("DOTNET_CLI_TELEMETRY_OPTOUT", "1")
    environment.setdefault("DOTNET_SKIP_FIRST_TIME_EXPERIENCE", "1")
    return environment


def dotnet(arguments: list[str], *, echo: bool = False) -> tuple[int, str]:
    """Runs dotnet in the repository root; returns the exit code and the combined output."""
    command = ["dotnet", *arguments]
    if echo:
        info("$ " + " ".join(command))
    try:
        process = subprocess.Popen(
            command, cwd=ROOT, env=dotnet_environment(), stdin=subprocess.DEVNULL,
            stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    except OSError as error:
        raise Failure(f"cannot start dotnet: {error}") from error
    assert process.stdout is not None
    lines: list[str] = []
    for raw in process.stdout:
        line = raw.decode("utf-8", errors="replace")
        lines.append(line)
        if echo:
            sys.stdout.write(line)
            sys.stdout.flush()
    return process.wait(), "".join(lines)


def dotnet_value(arguments: list[str], what: str) -> str:
    code, output = dotnet(arguments)
    lines = [line.strip() for line in output.splitlines() if line.strip()]
    if code != 0 or not lines:
        raise Failure(f"cannot read {what} (dotnet {' '.join(arguments)}, exit {code}):\n{output.strip()}")
    return lines[-1]


def source_date_epoch() -> int:
    value = os.environ.get("SOURCE_DATE_EPOCH", "").strip()
    if not value:
        try:
            result = subprocess.run(
                ["git", "log", "-1", "--format=%ct"], cwd=ROOT, capture_output=True, text=True, check=False)
            value = result.stdout.strip() if result.returncode == 0 else ""
        except OSError:
            value = ""
        if not value:
            raise Failure("Set SOURCE_DATE_EPOCH (seconds since 1970) to build outside a git checkout.")
    if not value.isdigit():
        raise Failure(f"SOURCE_DATE_EPOCH must be seconds since 1970, not '{value}'.")
    return int(value)


def host_platform() -> tuple[str, str]:
    """The operating system and the native architecture of this machine, in asset words."""
    system = platform.system()
    words = {"Windows": "windows", "Linux": "linux", "Darwin": "macos"}
    if system not in words:
        raise Failure(f"unsupported host system '{system}'")
    machine = platform.machine().lower()
    if system == "Windows":
        machine = windows_native_machine() or machine
    elif system == "Darwin" and machine in ("x86_64", "amd64"):
        # An x64 Python under Rosetta on an Apple silicon Mac still runs on an arm64 host.
        result = subprocess.run(["sysctl", "-n", "hw.optional.arm64"], capture_output=True, text=True, check=False)
        if result.returncode == 0 and result.stdout.strip() == "1":
            machine = "arm64"
    architectures = {"amd64": "x64", "x86_64": "x64", "x64": "x64", "arm64": "arm64", "aarch64": "arm64"}
    if machine not in architectures:
        raise Failure(f"unsupported host architecture '{machine}'")
    return words[system], architectures[machine]


def windows_native_machine() -> str | None:
    """The machine of Windows itself, also when this Python runs emulated (x64 Python on Windows Arm64)."""
    try:
        import ctypes
        from ctypes import wintypes

        kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
        is_wow64_process2 = kernel32.IsWow64Process2
    except (ImportError, OSError, AttributeError):
        return None
    kernel32.GetCurrentProcess.restype = wintypes.HANDLE
    is_wow64_process2.argtypes = [wintypes.HANDLE, ctypes.POINTER(wintypes.USHORT), ctypes.POINTER(wintypes.USHORT)]
    is_wow64_process2.restype = wintypes.BOOL
    process_machine = wintypes.USHORT()
    native_machine = wintypes.USHORT()
    if not is_wow64_process2(kernel32.GetCurrentProcess(), ctypes.byref(process_machine), ctypes.byref(native_machine)):
        return None
    return {0x8664: "amd64", 0xAA64: "arm64"}.get(native_machine.value)


def remove(path: Path) -> None:
    if path.is_dir():
        shutil.rmtree(path)
    elif path.exists():
        path.unlink()


# ---- package -------------------------------------------------------------------------------------------------------


def derive_release_lock(destination: Path) -> bytes:
    """packages.lock.json plus an empty net11.0/<rid> section for each of the six runtime identifiers."""
    source = ROOT / LOCK
    data = read_json(source)
    if not isinstance(data, dict) or not isinstance(data.get("dependencies"), dict):
        raise Failure(f"{LOCK} has no dependencies object")
    dependencies: dict[str, object] = data["dependencies"]
    if FRAMEWORK not in dependencies:
        raise Failure(f"{LOCK} has no {FRAMEWORK} section")
    unexpected = [key for key in dependencies if key != FRAMEWORK]
    if unexpected:
        raise Failure(f"{LOCK} already has sections {', '.join(unexpected)}; the release lock adds the runtime ones")
    for rid in sorted(BY_RID):
        dependencies[f"{FRAMEWORK}/{rid}"] = {}
    content = json.dumps(data, indent=2, ensure_ascii=False).encode("utf-8")
    destination.parent.mkdir(parents=True, exist_ok=True)
    destination.write_bytes(content)
    return content


def check_publish_folder(folder: Path, target: Target) -> Path:
    """The program and nothing but *.pdb files beside it; the program large enough and built for the target."""
    if not folder.is_dir():
        raise Failure(f"dotnet publish wrote no folder {folder}")
    entries = sorted(folder.rglob("*"))
    program = folder / target.program
    other = [p.relative_to(folder).as_posix() for p in entries
             if p != program and not (p.is_file() and p.suffix == ".pdb" and p.parent == folder)]
    if not program.is_file():
        raise Failure(f"the publish folder has no {target.program}: {', '.join(e.name for e in entries) or 'empty'}")
    if other:
        raise Failure(
            f"the publish folder holds files outside the single-file program: {', '.join(other)} "
            "(a native library from a package would not be inside the bundle)")
    size = program.stat().st_size
    if size < MINIMUM_PROGRAM_BYTES:
        raise Failure(f"{target.program} has {size} bytes, less than the 20 MB of a self-contained program")
    found = header_machine(program)
    if found != (target.header, target.machine):
        described = "unknown" if found is None else f"{found[0]} 0x{found[1]:X}"
        raise Failure(f"{target.program} is not a {target.header} 0x{target.machine:X} program for {target.rid}: {described}")
    return program


def header_machine(program: Path) -> tuple[str, int] | None:
    """(format, machine) from the program's header: PE machine, ELF e_machine or Mach-O cputype."""
    with program.open("rb") as handle:
        head = handle.read(4096)
    if head[:2] == b"MZ" and len(head) >= 0x40:
        offset = struct.unpack_from("<I", head, 0x3C)[0]
        if offset + 6 <= len(head) and head[offset:offset + 4] == b"PE\0\0":
            return "PE", struct.unpack_from("<H", head, offset + 4)[0]
    if head[:4] == b"\x7fELF" and len(head) >= 20:
        endian = "<" if head[5] == 1 else ">"
        return "ELF", struct.unpack_from(endian + "H", head, 18)[0]
    if head[:4] == b"\xcf\xfa\xed\xfe" and len(head) >= 8:
        return "Mach-O", struct.unpack_from("<I", head, 4)[0]
    return None


def runtime_pack(build: Path, target: Target) -> str:
    """The runtime pack version from the generated kyberware.deps.json of the publish."""
    candidates = sorted((build / "obj" / "Kyberware.Cli").glob("*/kyberware.deps.json"))
    if len(candidates) != 1:
        raise Failure(f"expected one kyberware.deps.json under {build / 'obj' / 'Kyberware.Cli'}, found {len(candidates)}")
    deps = read_json(candidates[0])
    libraries = deps.get("libraries", {}) if isinstance(deps, dict) else {}
    prefix = f"runtimepack.Microsoft.NETCore.App.Runtime.{target.rid}/"
    versions = [key[len(prefix):] for key in libraries if key.startswith(prefix)]
    if len(versions) != 1:
        raise Failure(f"{candidates[0]} names {len(versions)} runtime packs {prefix}<version>, not one")
    return versions[0]


def global_packages() -> Path:
    output = dotnet_value(["nuget", "locals", "global-packages", "--list"], "the NuGet global packages folder")
    match = re.search(r"global-packages:\s*(.+)$", output)
    if not match:
        raise Failure(f"cannot read the NuGet global packages folder from '{output}'")
    return Path(match.group(1).strip())


def third_party_notices(release: str, section: dict[str, object], runtime: str, pack: Path, rid: str) -> bytes:
    """One block per bundled component, the licence text once, then the runtime pack's own notices verbatim."""
    blocks: list[tuple[Notice, str]] = []
    for package_id, entry in section.items():
        if isinstance(entry, dict) and entry.get("type") == "Project":
            continue
        notice = NOTICES.get(package_id.lower())
        if notice is None:
            raise Failure(
                f"{package_id} is in the release lock but has no entry in NOTICES of .github/scripts/cli-package.py: "
                "add its licence, the copyright line of its LICENSE at the locked version, and its project address")
        blocks.append((notice, str(entry.get("resolved", "")) if isinstance(entry, dict) else ""))
    blocks.sort(key=lambda block: block[0].name.lower())
    blocks.append((NOTICES["microsoft.netcore.app"], runtime))

    notices_file = pack / "THIRD-PARTY-NOTICES.TXT"
    if not notices_file.is_file():
        raise Failure(f"the runtime pack has no THIRD-PARTY-NOTICES.TXT: {notices_file}")

    title = f"Kyberware CLI {release}: third-party notices"
    lines = [
        title,
        "=" * len(title),
        "",
        "The kyberware program (kyberware.exe on Windows) is part of Kyberware, licensed under the GNU Affero General",
        "Public License, version 3 only (LICENSE and NOTICE beside this file). It bundles the components below, each",
        "under the licence named; the licence texts follow the list.",
        "",
    ]
    for notice, version in blocks:
        label = f"{notice.name} {version}"
        if notice.name == "Microsoft.NETCore.App":
            label += f" (the .NET runtime, from the runtime pack Microsoft.NETCore.App.Runtime.{rid})"
        lines += [label, f"  Licence:   {notice.licence}", f"  Copyright: {notice.copyright}", f"  Project:   {notice.project}", ""]
    for licence in sorted({notice.licence for notice, _ in blocks}):
        heading = f"{licence} licence text"
        lines += ["", heading, "-" * len(heading), "", LICENCE_TEXTS[licence].rstrip("\n"), ""]
    heading = f"Third-party notices of the .NET runtime {runtime}"
    lines += [
        "",
        heading,
        "-" * len(heading),
        "",
        f"THIRD-PARTY-NOTICES.TXT of microsoft.netcore.app.runtime.{rid} {runtime}, verbatim:",
        "",
        "",
    ]
    return "\n".join(lines).encode("utf-8") + notices_file.read_bytes()


def write_zip(path: Path, entries: list[tuple[str, bytes, int]], epoch: int) -> None:
    stamp = time.gmtime(max(epoch, 315532800))[:6]  # ZIP times start in 1980
    with zipfile.ZipFile(path, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for name, data, mode in sorted(entries):
            entry = zipfile.ZipInfo(name, date_time=stamp)
            entry.compress_type = zipfile.ZIP_DEFLATED
            entry.create_system = 3
            entry.external_attr = (0o100000 | mode) << 16
            archive.writestr(entry, data, compresslevel=9)


def write_tar_gz(path: Path, folder: str, entries: list[tuple[str, bytes, int]], epoch: int) -> None:
    def info_for(name: str, kind: bytes, mode: int, size: int) -> tarfile.TarInfo:
        member = tarfile.TarInfo(name)
        member.type = kind
        member.mode = mode
        member.size = size
        member.mtime = epoch
        member.uid = member.gid = 0
        member.uname = member.gname = ""
        return member

    buffer = io.BytesIO()
    with tarfile.open(fileobj=buffer, mode="w", format=tarfile.PAX_FORMAT) as archive:
        archive.addfile(info_for(folder + "/", tarfile.DIRTYPE, 0o755, 0))
        for name, data, mode in sorted(entries):
            archive.addfile(info_for(f"{folder}/{name}", tarfile.REGTYPE, mode, len(data)), io.BytesIO(data))
    with path.open("wb") as raw, gzip.GzipFile(filename="", mode="wb", fileobj=raw, compresslevel=9, mtime=0) as packed:
        packed.write(buffer.getvalue())


def package(args: argparse.Namespace) -> int:
    target = BY_RID[args.rid]
    version = check_version(args.version or dotnet_value(
        ["msbuild", PROJECT.as_posix(), "-getProperty:Version"], "the version of Directory.Build.props"))
    release = release_of(version)
    out = Path(args.out).resolve() if args.out else ROOT / "artifacts" / "cli"
    build_root, publish_root = out / "build", out / "publish"
    build, publish = build_root / target.rid, publish_root / target.rid
    lock_path = build_root / f"{target.rid}.release.lock.json"
    archive_name = target.archive(release)
    archive = out / archive_name
    epoch = source_date_epoch()

    out.mkdir(parents=True, exist_ok=True)
    for stale in (build, publish, lock_path, archive, out / f"{archive_name}.manifest.json", out / f"{archive_name}.smoke.json"):
        remove(stale)

    info(f"Kyberware CLI {version} for {target.rid}: release lock {lock_path}")
    written = derive_release_lock(lock_path)

    code, output = dotnet([
        "publish", PROJECT.as_posix(), "-c", "Release",
        f"-p:KyberwareCliRuntime={target.rid}",
        f"-p:KyberwareCliReleaseLock={lock_path}",
        f"-p:Version={version}",
        "-p:RestoreLockedMode=true",
        "-p:ContinuousIntegrationBuild=true",
        "--artifacts-path", str(build),
        "-o", str(publish),
    ], echo=True)
    if code != 0:
        if "NU1004" in output:
            raise Failure(NU1004_HINT)
        raise Failure(f"dotnet publish failed for {target.rid} (exit {code})")
    if not lock_path.is_file() or lock_path.read_bytes() != written:
        raise Failure(f"the restore changed the release lock {lock_path}; it must stay as derived from {LOCK}")

    program = check_publish_folder(publish, target)
    runtime = runtime_pack(build, target)
    pack = global_packages() / f"microsoft.netcore.app.runtime.{target.rid}" / runtime
    sha512_file = pack / f"microsoft.netcore.app.runtime.{target.rid}.{runtime}.nupkg.sha512"
    if not sha512_file.is_file():
        raise Failure(f"the runtime pack has no {sha512_file.name}: {sha512_file}")
    sdk = dotnet_value(["--version"], "the .NET SDK version")

    notices = third_party_notices(release, json.loads(written)["dependencies"][FRAMEWORK], runtime, pack, target.rid)
    entries = [
        (target.program, program.read_bytes(), 0o755),
        ("LICENSE", (ROOT / "LICENSE").read_bytes(), 0o644),
        ("NOTICE", (ROOT / "NOTICE").read_bytes(), 0o644),
        ("THIRD-PARTY-NOTICES.txt", notices, 0o644),
    ]
    if target.windows:
        write_zip(archive, entries, epoch)
    else:
        write_tar_gz(archive, target.folder(release), entries, epoch)

    host_os, host_arch = host_platform()
    manifest = {
        "rid": target.rid,
        "archive": archive_name,
        "size": archive.stat().st_size,
        "sha256": sha256_of(archive),
        "host": f"{host_os} {host_arch}",
        "sdk": sdk,
        "runtime": runtime,
        "runtime_sha512": sha512_file.read_text(encoding="ascii").strip(),
    }
    write_json(out / f"{archive_name}.manifest.json", manifest)

    if args.smoke == "never":
        smoke_result = "not started (--smoke never)"
    else:
        record = smoke_archive(archive, target, args.smoke)
        smoke_result = "ran" if record["smoke"] == "ran" else f"skipped: {record['reason']}"

    remove(build_root)
    remove(publish_root)

    info("")
    info(f"{archive_name}")
    info(f"  size     {manifest['size']} bytes")
    info(f"  sha256   {manifest['sha256']}")
    info(f"  sdk      {sdk}")
    info(f"  runtime  {runtime}")
    info(f"  smoke    {smoke_result}")
    summary(
        f"### {archive_name}\n\n| Size | SHA-256 | SDK | Runtime | Smoke |\n|---|---|---|---|---|\n"
        f"| {manifest['size']} bytes | `{manifest['sha256']}` | {sdk} | {runtime} | {smoke_result} |\n\n")
    return 0


# ---- smoke ---------------------------------------------------------------------------------------------------------


def parse_archive_name(archive: Path, target: Target) -> str:
    match = ARCHIVE_PATTERN.fullmatch(archive.name)
    if not match:
        raise UsageError(f"'{archive.name}' is not named kyberware-cli-<version>-<os>-<arch>.zip|tar.gz")
    if (match["os"], match["arch"], match["ext"]) != (target.os, target.arch, target.extension):
        raise UsageError(f"'{archive.name}' is not the archive of {target.rid} ({target.archive(match['version'])})")
    return match["version"]


def can_run(target: Target) -> tuple[bool, str, str]:
    """Whether this host can start the target's program: (yes, reason when not, runner words)."""
    host_os, host_arch = host_platform()
    runner = f"{host_os} {host_arch}"
    if (host_os, host_arch) == (target.os, target.arch):
        return True, "", runner
    if target.rid == "osx-x64" and (host_os, host_arch) == ("macos", "arm64"):
        rosetta = subprocess.run(["arch", "-x86_64", "/usr/bin/true"], capture_output=True, check=False)
        if rosetta.returncode == 0:
            return True, "", runner
        return False, f"the {runner} runner has no Rosetta 2 (arch -x86_64 /usr/bin/true failed)", runner
    return False, f"a {runner} runner cannot start a {target.os} {target.arch} program", runner


def powershell() -> str:
    """PowerShell 7 (pwsh), else Windows PowerShell 5.1, which every Windows has; both have Expand-Archive."""
    for name in ("pwsh", "powershell"):
        found = shutil.which(name)
        if found:
            return found
    raise Failure("cannot unpack a zip archive: neither pwsh (PowerShell 7) nor powershell (Windows PowerShell) "
                  "is on PATH")


def extract(archive: Path, destination: Path, target: Target) -> Path:
    if target.windows:
        environment = dict(os.environ, CLI_PACKAGE_ARCHIVE=str(archive), CLI_PACKAGE_DESTINATION=str(destination))
        command = [
            powershell(), "-NoProfile", "-NonInteractive", "-Command",
            "$ProgressPreference = 'SilentlyContinue'; "
            "Expand-Archive -LiteralPath $env:CLI_PACKAGE_ARCHIVE -DestinationPath $env:CLI_PACKAGE_DESTINATION",
        ]
    else:
        environment = dict(os.environ)
        command = ["tar", "-xzf", str(archive), "-C", str(destination)]
    try:
        result = subprocess.run(command, env=environment, capture_output=True, text=True, check=False)
    except OSError as error:
        raise Failure(f"cannot unpack {archive.name}: {command[0]} did not start ({error})") from error
    if result.returncode != 0:
        raise Failure(f"cannot unpack {archive.name} with {command[0]} (exit {result.returncode}): {result.stderr.strip()}")
    root = destination if target.windows else destination / target.folder(parse_archive_name(archive, target))
    expected = sorted([target.program, "LICENSE", "NOTICE", "THIRD-PARTY-NOTICES.txt"])
    found = sorted(p.relative_to(root).as_posix() for p in root.rglob("*")) if root.is_dir() else []
    unpacked = sorted(p.relative_to(destination).as_posix() for p in destination.rglob("*"))
    if found != expected or (not target.windows and unpacked != sorted([root.name, *(f"{root.name}/{n}" for n in expected)])):
        raise Failure(f"{archive.name} must hold {', '.join(expected)}" + ("" if target.windows else f" in {root.name}/")
                      + f", not: {', '.join(unpacked) or 'nothing'}")
    program = root / target.program
    if not target.windows:
        for path, mode in ((root, 0o755), (program, 0o755)):
            actual = path.stat().st_mode & 0o777
            if actual != mode:
                raise Failure(f"{path.relative_to(destination).as_posix()} has mode {actual:04o}, not {mode:04o}")
    return program


def run_program(program: Path, arguments: list[str], config: Path, cwd: Path) -> tuple[int, str, str]:
    environment = {k: v for k, v in os.environ.items() if not k.upper().startswith("KYBERWARE_")}
    environment["KYBERWARE_CONFIG_DIR"] = str(config)
    environment["NO_COLOR"] = "1"
    try:
        result = subprocess.run(
            [str(program), *arguments], cwd=cwd, env=environment, stdin=subprocess.DEVNULL,
            capture_output=True, timeout=SMOKE_TIMEOUT_SECONDS, check=False)
    except subprocess.TimeoutExpired as error:
        raise Failure(f"kyberware {' '.join(arguments)} did not finish within {SMOKE_TIMEOUT_SECONDS} seconds") from error
    except OSError as error:
        raise Failure(f"kyberware {' '.join(arguments)} did not start: {error}") from error

    def text(data: bytes) -> str:
        return data.decode("utf-8", errors="replace").replace("\r\n", "\n")

    return result.returncode, text(result.stdout), text(result.stderr)


def help_commands(text: str) -> list[str]:
    lines = text.splitlines()
    if "Commands:" not in lines:
        return []
    names: list[str] = []
    for line in lines[lines.index("Commands:") + 1:]:
        if not line.strip():
            break
        match = re.match(r"  (\S+)", line)
        if match:
            names.append(match.group(1))
    return names


def smoke_runs(program: Path, release: str, config: Path, cwd: Path) -> list[str]:
    """Starts the program; returns one line per failed expectation."""
    failures: list[str] = []

    def run(arguments: list[str], expectation: str, check: Callable[[int, str], bool]) -> None:
        code, out, err = run_program(program, arguments, config, cwd)
        if not check(code, out):
            shown = " ".join(f"'{a}'" if " " in a or "[" in a else a for a in arguments)
            excerpt = "\n".join(f"    | {line}" for line in (out.strip() + "\n" + err.strip()).strip().splitlines()[:6])
            failures.append(f"kyberware {shown}: expected {expectation}; exit {code}\n{excerpt}")

    run(["--version"], f"'{release}' and exit 0", lambda code, out: code == 0 and out.strip() == release)
    run(["--help"], "exit 0, Usage: and the 19 root commands in help order",
        lambda code, out: code == 0 and "Usage:" in out and help_commands(out) == list(ROOT_COMMANDS))
    for shell in COMPLETION_SHELLS:
        header = f"# Kyberware CLI {release}: shell completion for "
        run(["completion", shell], f"exit 0, one [complete:v1] and the line '{header}…'",
            lambda code, out, header=header: code == 0 and out.count("[complete:v1]") == 1
            and any(line.startswith(header) for line in out.splitlines()))
    run(["[complete:v1]", "kyberware li"], "exit 0 and a line starting 'links<TAB>'",
        lambda code, out: code == 0 and any(line.startswith("links\t") for line in out.splitlines()))
    run(["profile", "list", "--json"], "'[]' and exit 0", lambda code, out: code == 0 and out.strip() == "[]")
    run(["whoami"], "exit 4 (not signed in)", lambda code, out: code == 4)
    return failures


def smoke_archive(archive: Path, target: Target, mode: str) -> dict[str, str]:
    """Unpacks and starts the archive's program when the host can; writes and returns the smoke record."""
    release = release_of(parse_archive_name(archive, target))
    if not archive.is_file():
        raise Failure(f"no archive {archive}")
    record_path = archive.with_name(archive.name + ".smoke.json")
    remove(record_path)
    runnable, reason, runner = can_run(target)
    record = {"rid": target.rid, "archive": archive.name}
    if not runnable:
        if mode == "always":
            raise Failure(f"cannot start {archive.name} here: {reason}")
        record.update(smoke="skipped", reason=reason, runner=runner)
        write_json(record_path, record)
        info(f"{archive.name}: not started, {reason}")
        return record

    work = Path(tempfile.mkdtemp(prefix="kyberware-cli-smoke-"))
    try:
        unpacked, config = work / "unpacked", work / "config"
        unpacked.mkdir()
        config.mkdir()
        program = extract(archive.resolve(), unpacked, target)
        failures = smoke_runs(program, release, config, work)
    finally:
        shutil.rmtree(work, ignore_errors=True)
    if failures:
        raise Failure(f"{archive.name} failed its smoke on {runner}:\n" + "\n".join(failures))
    record.update(smoke="ran", runner=runner)
    write_json(record_path, record)
    info(f"{archive.name}: unpacked and started on {runner}: --version, --help, completion (4 shells), "
         "[complete:v1], profile list, whoami")
    return record


def smoke(args: argparse.Namespace) -> int:
    smoke_archive(Path(args.archive), BY_RID[args.rid], args.smoke)
    return 0


# ---- collect -------------------------------------------------------------------------------------------------------


def listing(folder: Path) -> str:
    rows = []
    for path in sorted(folder.iterdir()):
        size = "<dir>" if path.is_dir() else f"{path.stat().st_size} bytes"
        rows.append(f"  {path.name}  {size}")
    return "\n".join(rows) or "  (empty)"


def collect(args: argparse.Namespace) -> int:
    folder = Path(args.dir)
    release = release_of(check_version(args.version))
    required = args.require_smoke
    if not folder.is_dir():
        raise Failure(f"no folder {folder}")

    archives = {target.archive(release): target for target in TARGETS}
    allowed = set(archives) | {f"{name}.manifest.json" for name in archives} | {f"{name}.smoke.json" for name in archives}
    present = {path.name for path in folder.iterdir() if path.is_file()}
    unexpected = sorted(path.name for path in folder.iterdir() if path.is_dir() or path.name not in allowed)
    missing = sorted(name for name in archives if name not in present) + sorted(
        f"{name}.manifest.json" for name in archives if f"{name}.manifest.json" not in present)
    if unexpected or missing:
        problems = []
        if missing:
            problems.append("missing: " + ", ".join(missing))
        if unexpected:
            problems.append("not expected: " + ", ".join(unexpected))
        raise Failure(f"{folder} must hold the six archives of {release}, one manifest each and smoke records only "
                      f"for them; {'; '.join(problems)}. The folder holds:\n{listing(folder)}")

    sdks: dict[str, str] = {}
    runtimes: dict[str, str] = {}
    records: dict[str, dict[str, object]] = {}
    sums: list[str] = []
    for name, target in sorted(archives.items()):
        archive = folder / name
        manifest = read_json(folder / f"{name}.manifest.json")
        if not isinstance(manifest, dict):
            raise Failure(f"{name}.manifest.json is not a JSON object")
        digest = sha256_of(archive)
        for key, expected in (("archive", name), ("rid", target.rid), ("sha256", digest), ("size", archive.stat().st_size)):
            if manifest.get(key) != expected:
                raise Failure(f"{name}.manifest.json: {key} is {manifest.get(key)!r}, expected {expected!r}")
        for key in ("sdk", "runtime", "runtime_sha512", "host"):
            if not isinstance(manifest.get(key), str) or not manifest[key]:
                raise Failure(f"{name}.manifest.json has no {key}")
        sdks[target.rid] = str(manifest["sdk"])
        runtimes[target.rid] = str(manifest["runtime"])
        sums.append(f"{digest}  {name}\n")

        record_path = folder / f"{name}.smoke.json"
        if record_path.is_file():
            record = read_json(record_path)
            if not isinstance(record, dict) or record.get("archive") != name or record.get("rid") != target.rid:
                raise Failure(f"{record_path.name} does not describe {name} ({target.rid})")
            if record.get("smoke") not in ("ran", "skipped") or (record.get("smoke") == "skipped" and not record.get("reason")):
                raise Failure(f"{record_path.name}: smoke must be 'ran' or 'skipped' with a reason")
            records[target.rid] = record

    if len(set(sdks.values())) != 1 or len(set(runtimes.values())) != 1:
        detail = ", ".join(f"{rid}: SDK {sdks[rid]}, runtime {runtimes[rid]}" for rid in sdks)
        raise Failure(f"the six builds must use one SDK and one runtime: {detail}")
    for rid in required:
        state = records.get(rid, {}).get("smoke", "no smoke record")
        if state != "ran":
            raise Failure(f"{rid} must have been started, but its smoke is: {state}")

    sums_name = f"kyberware-cli-{release}-sha256sums.txt"
    (folder / sums_name).write_bytes("".join(sums).encode("ascii"))

    sdk, runtime = next(iter(sdks.values())), next(iter(runtimes.values()))
    ran = [t.system for t in TARGETS if records.get(t.rid, {}).get("smoke") == "ran"]
    skipped = [f"{t.system} skipped: {one_line(str(records[t.rid]['reason']))}"
               for t in TARGETS if records.get(t.rid, {}).get("smoke") == "skipped"]
    unstarted = [t.system for t in TARGETS if t.rid not in records]
    parts = [
        f"- CLI: six self-contained ReadyToRun builds (.NET SDK {sdk}, runtime {runtime})",
        f"unpacked and started (--version, --help, completion, profile list, whoami) for {', '.join(ran) or 'none'}",
        *skipped,
        f"built and checked for format only: {', '.join(unstarted) or 'none'}",
    ]
    gates = "; ".join(parts)

    info(f"{sums_name}:")
    info("".join(sums).rstrip("\n"))
    info(f"runtime={runtime}")
    info(f"gates={gates}")
    output = os.environ.get("GITHUB_OUTPUT")
    if output:
        with open(output, "a", encoding="utf-8", newline="\n") as handle:
            handle.write(f"runtime={runtime}\ngates={gates}\n")
    return 0


def one_line(text: str) -> str:
    return " ".join(text.split())


# ---- command line --------------------------------------------------------------------------------------------------


def rid_list(value: str) -> list[str]:
    rids = [rid.strip() for rid in value.split(",") if rid.strip()]
    unknown = [rid for rid in rids if rid not in BY_RID]
    if unknown:
        raise argparse.ArgumentTypeError(f"unknown runtime identifier {', '.join(unknown)}; one of {', '.join(BY_RID)}")
    return rids


def parser() -> argparse.ArgumentParser:
    root = argparse.ArgumentParser(prog="cli-package.py", description="Release archives of the Kyberware CLI.")
    commands = root.add_subparsers(dest="command", required=True)

    package_command = commands.add_parser("package", help="build, check, archive and start one program")
    package_command.add_argument("--rid", required=True, choices=list(BY_RID))
    package_command.add_argument("--version", help="the version (default: Directory.Build.props); build metadata allowed")
    package_command.add_argument("--out", help="the output folder (default: artifacts/cli)")
    package_command.add_argument("--smoke", choices=["always", "auto", "never"], default="auto")
    package_command.set_defaults(handler=package)

    smoke_command = commands.add_parser("smoke", help="unpack an archive and start its program")
    smoke_command.add_argument("--archive", required=True)
    smoke_command.add_argument("--rid", required=True, choices=list(BY_RID))
    smoke_command.add_argument("--smoke", choices=["always", "auto"], default="always")
    smoke_command.set_defaults(handler=smoke)

    collect_command = commands.add_parser("collect", help="check the six archives and write the checksum list")
    collect_command.add_argument("--dir", required=True)
    collect_command.add_argument("--version", required=True)
    collect_command.add_argument("--require-smoke", type=rid_list, default=[])
    collect_command.set_defaults(handler=collect)
    return root


def main() -> int:
    for stream in (sys.stdout, sys.stderr):
        if hasattr(stream, "reconfigure"):
            stream.reconfigure(encoding="utf-8", errors="replace")
    args = parser().parse_args()
    try:
        return args.handler(args)
    except (Failure, UsageError) as error:
        message = str(error)
        print(f"cli-package.py {args.command}: {message}", file=sys.stderr, flush=True)
        if os.environ.get("GITHUB_ACTIONS"):
            # Workflow commands are one line: encode the line breaks as the runner expects.
            encoded = message.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A")
            print(f"::error::{encoded}", flush=True)
        return 2 if isinstance(error, UsageError) else 1


if __name__ == "__main__":
    sys.exit(main())
