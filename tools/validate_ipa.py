"""Validate a packaged sts2 IPA against tools/build_manifest.json.

Usage:
    python3 tools/validate_ipa.py build/sts2-unsigned.ipa \
        --manifest tools/build_manifest.json --bundle-id app.example.id

Exit codes: 0 = PASS, 1 = FAIL, 2 = UNVERIFIED (not enough data to
verify, e.g. no manifest). A FAIL lists every problem found; nothing
is deleted or repaired to make validation pass.
"""

from __future__ import annotations

import argparse
import json
import plistlib
import struct
import sys
import zipfile
from pathlib import Path

# Mach-O 64-bit magic (little-endian) and CPU_TYPE_ARM64.
MH_MAGIC_64 = 0xFEEDFACF
CPU_TYPE_ARM64 = 0x0100000C
# Fat binary magic (big-endian header).
FAT_MAGIC = 0xCAFEBABE


def macho_architectures(data: bytes) -> list[int]:
    """CPU types in a Mach-O or fat binary; empty if not Mach-O."""
    if len(data) < 8:
        return []
    magic_le = struct.unpack_from("<I", data, 0)[0]
    if magic_le == MH_MAGIC_64:
        return [struct.unpack_from("<I", data, 4)[0]]
    magic_be = struct.unpack_from(">I", data, 0)[0]
    if magic_be == FAT_MAGIC and len(data) >= 8:
        count = struct.unpack_from(">I", data, 4)[0]
        cpus = []
        offset = 8
        for _ in range(count):
            if offset + 4 > len(data):
                break
            cpus.append(struct.unpack_from(">I", data, offset)[0])
            offset += 20  # fat_arch entry size
        return cpus
    return []


def validate(ipa: Path, manifest: dict | None, bundle_id: str | None) -> tuple[str, list[str]]:
    problems: list[str] = []
    if manifest is None:
        return "UNVERIFIED", ["no build manifest supplied; expected contents unknown"]
    if not ipa.is_file() or ipa.stat().st_size == 0:
        return "FAIL", [f"{ipa} missing or empty"]
    try:
        archive = zipfile.ZipFile(ipa)
    except zipfile.BadZipFile:
        return "FAIL", [f"{ipa} is not a zip/IPA"]
    names = set(archive.namelist())
    expected = manifest["expected_ipa"]
    app = expected["app"]

    for required in expected["required_files"]:
        if required not in names:
            problems.append(f"missing {required}")
        elif archive.getinfo(required).file_size == 0:
            problems.append(f"empty {required}")

    executable = expected["executable"]
    if executable not in names:
        problems.append(f"missing executable {executable}")
    else:
        head = archive.read(executable)[:4096]
        cpus = macho_architectures(head)
        if not cpus:
            problems.append(f"{executable} is not a Mach-O binary")
        elif CPU_TYPE_ARM64 not in cpus:
            problems.append(f"{executable} has no arm64 slice (cpu types: {[hex(c) for c in cpus]})")

    frameworks_dir = f"{app}/Frameworks/"
    present_frameworks = {
        name[len(frameworks_dir):].split("/")[0]
        for name in names
        if name.startswith(frameworks_dir) and "/" in name[len(frameworks_dir):]
    }
    for framework in expected["required_frameworks"]:
        if framework not in present_frameworks:
            problems.append(f"missing framework {framework} in {frameworks_dir}")

    plugins_dir = f"{app}/PlugIns/"
    present_plugins = {
        name[len(plugins_dir):].split("/")[0]
        for name in names
        if name.startswith(plugins_dir) and "/" in name[len(plugins_dir):]
    }
    for plugin in sorted(present_plugins - set(expected.get("allowed_plugins", []))):
        problems.append(f"unexpected plugin {plugin} in {plugins_dir}")

    info_name = f"{app}/Info.plist"
    if info_name in names:
        try:
            info = plistlib.loads(archive.read(info_name))
        except Exception as error:  # plistlib raises several types
            problems.append(f"Info.plist unreadable: {error}")
            info = {}
        if bundle_id and info.get("CFBundleIdentifier") != bundle_id:
            problems.append(
                f"bundle id mismatch: expected {bundle_id}, got {info.get('CFBundleIdentifier')}"
            )
        if not info.get("MinimumOSVersion"):
            problems.append("Info.plist has no MinimumOSVersion (deployment target unverified)")

    release_name = f"{app}/release_info.json"
    if release_name in names:
        try:
            release = json.loads(archive.read(release_name))
        except json.JSONDecodeError as error:
            problems.append(f"release_info.json unreadable: {error}")
            release = {}
        if release.get("version") != manifest["game_version"]:
            problems.append(
                f"release_info.json version {release.get('version')!r} != manifest game_version {manifest['game_version']!r}"
            )

    return ("FAIL" if problems else "PASS"), problems


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("ipa", type=Path)
    parser.add_argument("--manifest", type=Path, default=Path("tools/build_manifest.json"))
    parser.add_argument("--bundle-id")
    options = parser.parse_args()

    manifest = None
    if options.manifest.is_file():
        manifest = json.loads(options.manifest.read_text(encoding="utf-8"))
    status, problems = validate(options.ipa, manifest, options.bundle_id)
    for problem in problems:
        print(f"  - {problem}")
    print(f"{status}: {options.ipa}")
    return {"PASS": 0, "FAIL": 1, "UNVERIFIED": 2}[status]


if __name__ == "__main__":
    sys.exit(main())
