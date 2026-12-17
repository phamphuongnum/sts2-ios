#!/usr/bin/env python3
"""Verify iOS port helper conventions and summarize // [PORT] hooks in src/.

Checks enforced (exits 1 on violation):
  1. port/**/*.cs exists and is included in sts2.csproj.
  2. Every port/**/*.cs file uses LF line endings (no CRLF) and has no UTF-8 BOM.
  3. No class in port/**/*.cs inherits from Godot.Node, Control, or GodotObject
     (required because DisableImplicitGodotGeneratorReferences=true).
  4. Every src/**/*.cs file containing a // [PORT] hook has LF line endings and no UTF-8 BOM.
"""

from __future__ import annotations

import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
PORT_DIR = ROOT / "port"
SRC_DIR = ROOT / "src"
CSPROJ = ROOT / "sts2.csproj"

FORBIDDEN_GODOT_BASE_RE = re.compile(
    r"\bclass\s+([A-Za-z_]\w*)\s*:\s*[^{]*\b(?:Godot\.)?(?:Node|Control|GodotObject)\b"
)


def strip_comments_and_strings(source: str) -> str:
    """Remove C# comments and string literals so inheritance regex avoids false positives."""
    pattern = re.compile(
        r'//[^\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"',
        re.DOTALL,
    )
    return pattern.sub(" ", source)


def check_encoding_and_eol(path: pathlib.Path, errors: list[str]) -> str | None:
    raw = path.read_bytes()
    rel = path.relative_to(ROOT).as_posix()
    if raw.startswith(b"\xef\xbb\xbf"):
        errors.append(f"UTF-8 BOM found in {rel}")
    if b"\r\n" in raw:
        errors.append(f"CRLF line endings found in {rel}")
    try:
        return raw.decode("utf-8")
    except UnicodeDecodeError as exc:
        errors.append(f"Invalid UTF-8 in {rel}: {exc}")
        return None


def main() -> int:
    errors: list[str] = []

    csproj_text = CSPROJ.read_text(encoding="utf-8")
    if 'Include="port/**/*.cs"' not in csproj_text:
        errors.append('sts2.csproj is missing <Compile Include="port/**/*.cs" />')

    port_files = sorted(PORT_DIR.rglob("*.cs")) if PORT_DIR.is_dir() else []
    if not port_files:
        errors.append("port/ directory has no .cs files")

    for path in port_files:
        text = check_encoding_and_eol(path, errors)
        if text is None:
            continue
        cleaned = strip_comments_and_strings(text)
        for match in FORBIDDEN_GODOT_BASE_RE.finditer(cleaned):
            rel = path.relative_to(ROOT).as_posix()
            errors.append(
                f"{rel}: class '{match.group(1)}' inherits from a forbidden GodotObject/Node/Control base "
                f"(DisableImplicitGodotGeneratorReferences=true)"
            )

    hook_summary: list[tuple[str, int]] = []
    total_hooks = 0
    for path in sorted(SRC_DIR.rglob("*.cs")):
        raw = path.read_bytes()
        if b"// [PORT]" not in raw:
            continue
        text = check_encoding_and_eol(path, errors)
        if text is None:
            continue
        count = sum(1 for line in text.splitlines() if "// [PORT]" in line)
        if count > 0:
            hook_summary.append((path.relative_to(ROOT).as_posix(), count))
            total_hooks += count

    print(f"port/ helpers checked: {len(port_files)} file(s)")
    for path in port_files:
        print(f"  - {path.relative_to(ROOT).as_posix()}")

    print(f"src/ // [PORT] hooks: {total_hooks} line(s) across {len(hook_summary)} file(s)")
    for rel, count in hook_summary:
        print(f"  - {rel}: {count}")

    if errors:
        for err in errors:
            sys.stderr.write(f"check_port_hooks: ERROR: {err}\n")
        return 1

    print("check_port_hooks: OK")
    return 0


if __name__ == "__main__":
    sys.exit(main())
