#!/usr/bin/env python3
"""Render docs/RELEASE_NOTES.md with build artifact metrics and sync INSTALL_IOS.md.

Usage:
    GH_TOKEN=xxx python3 tools/refresh_release_notes.py \
        --ipa build/sts2-unsigned.ipa --tag v0.113.1-ios --repo phamphuongnum/sts2-ios \
        --run 123456789 --sha <commit>

    # Verify mode (CI gate; exits 1 if INSTALL_IOS.md is stale):
    python3 tools/refresh_release_notes.py --verify INSTALL_IOS.md \
        --ipa build/sts2-unsigned.ipa --tag v0.113.1-ios --repo phamphuongnum/sts2-ios
"""

from __future__ import annotations

import argparse
import hashlib
import io
import json
import os
import re
import sys
import urllib.error
import urllib.request
import zipfile
from pathlib import Path

API = "https://api.github.com"


def die(message: str) -> "NoReturn":  # noqa: F821
    sys.stderr.write("refresh_release_notes: " + message + "\n")
    raise SystemExit(1)


def digest(path: Path, algorithm: str) -> str:
    h = hashlib.new(algorithm)
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(1 << 22), b""):
            h.update(chunk)
    return h.hexdigest()


def member_sizes(ipa: Path) -> dict[str, int]:
    """Return uncompressed sizes of key files inside the IPA."""
    wanted = {
        "sts2": "Payload/sts2.app/sts2",
        "dylib": "Payload/sts2.app/Frameworks/sts2.dylib",
        "swift": "Payload/sts2.app/Frameworks/libswift_Concurrency.dylib",
        "spine": "Payload/sts2.app/Frameworks/libspine_godot.ios.template_release.framework/"
                 "libspine_godot.ios.template_release",
        "fmod": "Payload/sts2.app/Frameworks/fmod.ios.template_release.framework/"
                "fmod.ios.template_release",
        "appex": "Payload/sts2.app/PlugIns/Sts2Island.appex/Sts2Island",
        "appex_plist": "Payload/sts2.app/PlugIns/Sts2Island.appex/Info.plist",
        "pck": "Payload/sts2.app/sts2.pck",
        "watcher": "Payload/sts2.app/Watcher.pck",
        "regent_art": "Payload/sts2.app/RegentArt.pck",
        "regent_fem": "Payload/sts2.app/RegentFemArt.pck",
        "release_info": "Payload/sts2.app/release_info.json",
        "plist": "Payload/sts2.app/Info.plist",
    }
    sizes: dict[str, int] = {}
    try:
        with zipfile.ZipFile(ipa) as archive:
            lookup = {info.filename: info.file_size for info in archive.infolist()}
    except zipfile.BadZipFile as error:
        die("IPA is not a zip file: %s" % error)
    for key, name in wanted.items():
        if name in lookup:
            sizes[key] = lookup[name]
    return sizes


INSTALL_HEADER = [
    (r"^(\|\s*Size\s*\|\s*)([^|\n]+?)(\s*\|\s*)$", "SIZE"),
    (r"^(\|\s*SHA256\s*\|\s*`)([0-9a-fA-F]{64})(`\s*\|\s*)$", "SHA256"),
    (r"^(\|\s*MD5\s*\|\s*`)([0-9a-fA-F]{32})(`\s*\|\s*)$", "MD5"),
    (r"^(\|\s*Source commit\s*\|\s*`)([0-9a-fA-F]{7,40})(`\s*\|\s*)$", "COMMIT"),
    (r"^(\|\s*Build\s*\|[^`\n]*`)(\d+)(`[^|\n]*\|\s*)$", "RUN"),
]

INSTALL_STRUCT = [
    (r"^(Payload/sts2\.app/sts2\s+)([\d,]+)(\s)", "SIZE_STS2"),
    (r"^(Payload/sts2\.app/Frameworks/sts2\.dylib\s+)([\d,]+)(\s)", "SIZE_DYLIB"),
    (r"^(Payload/sts2\.app/Frameworks/libswift_Concurrency\.dylib\s+)([\d,]+)(\s)", "SIZE_SWIFT"),
    (r"^(  libspine_godot\.ios\.template_release\s+)([\d,]+)(\s)", "SIZE_SPINE"),
    (r"^(  fmod\.ios\.template_release\s+)([\d,]+)(\s)", "SIZE_FMOD"),
    (r"^(Payload/sts2\.app/PlugIns/Sts2Island\.appex/Sts2Island\s+)([\d,]+)(\s)", "SIZE_APPEX"),
    (r"^(Payload/sts2\.app/PlugIns/Sts2Island\.appex/Info\.plist\s+)([\d,]+)(\s)", "SIZE_APPEX_PLIST"),
    (r"^(Payload/sts2\.app/sts2\.pck\s+)([\d,]+)(\s)", "SIZE_PCK"),
    (r"^(Payload/sts2\.app/Watcher\.pck\s+)([\d,]+)(\s)", "SIZE_WATCHER"),
    (r"^(Payload/sts2\.app/RegentArt\.pck\s+)([\d,]+)(\s)", "SIZE_REGENT_ART"),
    (r"^(Payload/sts2\.app/RegentFemArt\.pck\s+)([\d,]+)(\s)", "SIZE_REGENT_FEM"),
    (r"^(Payload/sts2\.app/release_info\.json\s+)([\d,]+)(\s)", "SIZE_RELEASE_INFO"),
    (r"^(Payload/sts2\.app/Info\.plist\s+)([\d,]+)(\s*)$", "SIZE_PLIST"),
]


def rewrite_install(text: str, values: dict[str, str]) -> tuple[str, list[str]]:
    """Update dynamic metrics in INSTALL_IOS.md from build values."""
    changes: list[str] = []

    def apply(pattern: str, key: str, body: str) -> str:
        if key not in values:
            changes.append("%s: skipped (not in ipa)" % key)
            return body
        new = values[key]

        def repl(match: re.Match[str]) -> str:
            old = match.group(2)
            if old != new:
                changes.append("%s: %s -> %s" % (key, old, new))
            padded = new.rjust(len(old)) if len(new) < len(old) else new
            return match.group(1) + padded + match.group(3)

        return re.sub(pattern, repl, body, flags=re.MULTILINE)

    for pattern, key in INSTALL_HEADER + INSTALL_STRUCT:
        text = apply(pattern, key, text)
    return text, changes


def verify_install(text: str, values: dict[str, str]) -> list[str]:
    """Verify INSTALL_IOS.md values match the built IPA."""
    bad: list[str] = []

    def check(pattern: str, key: str) -> None:
        if key not in values:
            return

        def repl(match: re.Match[str]) -> str:
            if match.group(2) != values[key]:
                bad.append("%s: file has %s, ipa has %s" % (key, match.group(2), values[key]))
            return match.group(0)

        re.sub(pattern, repl, text, flags=re.MULTILINE)

    for pattern, key in INSTALL_HEADER + INSTALL_STRUCT:
        check(pattern, key)
    return bad


def render(template: str, values: dict[str, str]) -> str:
    def substitute(match: re.Match[str]) -> str:
        key = match.group(1)
        if key not in values:
            die("template uses {{%s}} but nothing supplies it" % key)
        return values[key]

    return re.sub(r"\{\{(\w+)\}\}", substitute, template)


def call(url: str, token: str, method: str = "GET", payload: dict | None = None) -> dict:
    data = None if payload is None else json.dumps(payload).encode("utf-8")
    request = urllib.request.Request(url, data=data, method=method)
    request.add_header("Accept", "application/vnd.github+json")
    request.add_header("Authorization", "Bearer " + token)
    request.add_header("X-GitHub-Api-Version", "2022-11-28")
    if data is not None:
        request.add_header("Content-Type", "application/json")
    try:
        with urllib.request.urlopen(request, timeout=30) as response:
            return json.loads(response.read())
    except urllib.error.HTTPError as error:
        detail = error.read().decode("utf-8", "replace")[:400]
        die("%s %s failed: %s %s" % (method, url, error.code, detail))
    except urllib.error.URLError as error:
        die("%s %s failed: %s" % (method, url, error))
    return {}


def patch_release(repo: str, tag: str, token: str, body: str) -> None:
    release = call("%s/repos/%s/releases/tags/%s" % (API, repo, tag), token)
    release_id = release.get("id")
    if not release_id:
        die("release %s not found in %s" % (tag, repo))
    data = call("%s/repos/%s/releases/%d" % (API, repo, release_id), token, "PATCH", {"body": body})
    print("release notes updated: %s (%d bytes of markdown)" % (data.get("html_url"), len(body)))


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--ipa", required=True, help="Path to the built IPA")
    parser.add_argument("--template", default="docs/RELEASE_NOTES.md")
    parser.add_argument("--tag", required=True)
    parser.add_argument("--repo", required=True, help="owner/name")
    parser.add_argument("--run", default="", help="GitHub Actions run ID")
    parser.add_argument("--sha", default="", help="Git commit SHA")
    parser.add_argument("--token", default=os.environ.get("GH_TOKEN") or os.environ.get("GITHUB_TOKEN") or "")
    parser.add_argument("--out", default="", help="Write rendered markdown to file instead of patching release")
    parser.add_argument("--install", default="INSTALL_IOS.md",
                        help="Path to INSTALL_IOS.md to sync")
    parser.add_argument("--no-install", action="store_true", help="Do not update INSTALL_IOS.md")
    parser.add_argument("--verify", default="", metavar="INSTALL_PATH",
                        help="Verify INSTALL_IOS.md matches the IPA (CI gate)")
    args = parser.parse_args()

    ipa = Path(args.ipa)
    if not ipa.is_file():
        die("ipa not found: %s" % ipa)

    sizes = member_sizes(ipa)
    total = ipa.stat().st_size
    values = {
        "SIZE": "{:,} bytes (~{:.0f} MiB)".format(total, total / 1048576),
        "MD5": digest(ipa, "md5"),
        "SHA256": digest(ipa, "sha256"),
        "COMMIT": args.sha or "(unknown)",
        "RUN": args.run or "(unknown)",
        "DOWNLOAD_URL": "https://github.com/%s/releases/download/%s/sts2-unsigned.ipa" % (args.repo, args.tag),
        "SIZE_STS2": "{:,}".format(sizes.get("sts2", 0)),
        "SIZE_DYLIB": "{:,}".format(sizes.get("dylib", 0)),
        "SIZE_SWIFT": "{:,}".format(sizes.get("swift", 0)),
        "SIZE_SPINE": "{:,}".format(sizes.get("spine", 0)),
        "SIZE_FMOD": "{:,}".format(sizes.get("fmod", 0)),
        "SIZE_APPEX": "{:,}".format(sizes.get("appex", 0)),
        "SIZE_APPEX_PLIST": "{:,}".format(sizes.get("appex_plist", 0)),
        "SIZE_PCK": "{:,}".format(sizes.get("pck", 0)),
        "SIZE_WATCHER": "{:,}".format(sizes.get("watcher", 0)),
        "SIZE_REGENT_ART": "{:,}".format(sizes.get("regent_art", 0)),
        "SIZE_REGENT_FEM": "{:,}".format(sizes.get("regent_fem", 0)),
        "SIZE_RELEASE_INFO": "{:,}".format(sizes.get("release_info", 0)),
        "SIZE_PLIST": "{:,}".format(sizes.get("plist", 0)),
    }

    if args.verify:
        target = Path(args.verify)
        if not target.is_file():
            die("install doc not found: %s" % target)
        text = io.open(target, encoding="utf-8").read()
        expected = dict(values)
        if not args.sha:
            expected.pop("COMMIT", None)
        if not args.run:
            expected.pop("RUN", None)
        bad = verify_install(text, expected)
        if bad:
            for line in bad:
                sys.stderr.write("refresh_release_notes: stale %s\n" % line)
            sys.stderr.write("refresh_release_notes: %s has %d stale value(s); "
                             "rerun without --verify to refresh it\n" % (target, len(bad)))
            return 1
        print("install doc verified: %s" % target)
        return 0

    template = io.open(args.template, encoding="utf-8").read()
    body = render(template, values)

    if args.install and not args.no_install:
        target = Path(args.install)
        if target.is_file():
            text = io.open(target, encoding="utf-8").read()
            updated, changes = rewrite_install(text, values)
            if updated != text:
                io.open(target, "w", encoding="utf-8", newline="\n").write(updated)
                print("install doc refreshed: %s" % target)
                for line in changes:
                    print("  " + line)
            else:
                print("install doc already current: %s" % target)
        else:
            print("install doc absent, skipped: %s" % target)

    if args.out:
        io.open(args.out, "w", encoding="utf-8", newline="\n").write(body)
        print("rendered to %s (%d bytes)" % (args.out, len(body)))
    if not args.token:
        if not args.out:
            sys.stdout.write(body)
        return 0
    patch_release(args.repo, args.tag, args.token, body)
    return 0


if __name__ == "__main__":
    sys.exit(main())
