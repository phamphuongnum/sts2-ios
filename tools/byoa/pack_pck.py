#!/usr/bin/env python3
"""Repack an unpacked Godot 4.x resource tree + recooked mobile textures into an iOS sts2.pck.

Pure Python 3 standard library implementation producing a Godot 4.5.1-compatible GDPC v2
pack (16-byte aligned file base and payloads, PACK_REL_FILEBASE, standard 16-byte MD5 per entry).

Texture recook integration:
  - Rewrites .import files so references to .bptc.ctex -> .astc.ctex and .s3tc.ctex -> .etc2.ctex
    whenever the corresponding recooked texture exists in --tex (handles path=, path.bptc=,
    path.s3tc=, and dest_files=[...] entries).
  - Drops superseded desktop .bptc.ctex / .s3tc.ctex payloads so the iOS pack stays compact.

Usage:
    python3 tools/byoa/pack_pck.py --src /path/to/pck_src --tex /path/to/pck_tex --out sts2.pck
"""

from __future__ import annotations

import argparse
import hashlib
import os
import pathlib
import re
import struct
import sys
from dataclasses import dataclass

PCK_MAGIC = b"GDPC"
PCK_FORMAT_VERSION = 2
GODOT_MAJOR = 4
GODOT_MINOR = 5
GODOT_PATCH = 1
PACK_REL_FILEBASE = 1 << 1
ALIGNMENT = 16
CHUNK_SIZE = 4 * 1024 * 1024

VARIANT_SWAPS = (
    (".bptc.ctex", ".astc.ctex", "bptc", "astc"),
    (".s3tc.ctex", ".etc2.ctex", "s3tc", "etc2"),
)

IMPORT_REF_RE = re.compile(r'"res://([^"]+\.(?:bptc|s3tc)\.ctex)"')
IMPORT_PATH_KEY_RE = re.compile(
    r'^(\s*path\.)(bptc|s3tc)(\s*=\s*"res://([^"]+\.(?:bptc|s3tc)\.ctex)")',
    re.MULTILINE,
)

FMOD_IOS_LIB_RE = re.compile(
    r'^(\s*ios\.(debug|release)\s*=\s*)"res://addons/fmod/libs/ios/libGodotFmod\.ios\.template_(debug|release)\.xcframework"',
    re.MULTILINE,
)

NON_ENGLISH_FONT_LOCALES = frozenset({"jpn", "kor", "rus", "tha", "zhs", "zht"})
FONT_IMPORT_EXTS = (".otf.import", ".ttf.import", ".ttc.import")
FONTDATA_REF_RE = re.compile(r'"res://(\.godot/imported/[^"]+\.fontdata)"')


@dataclass
class PackSource:
    rel_path: str
    disk_path: pathlib.Path | None = None
    memory_bytes: bytes | None = None

    def size(self) -> int:
        if self.memory_bytes is not None:
            return len(self.memory_bytes)
        assert self.disk_path is not None
        return self.disk_path.stat().st_size

    def md5(self) -> bytes:
        h = hashlib.md5()
        if self.memory_bytes is not None:
            h.update(self.memory_bytes)
            return h.digest()
        assert self.disk_path is not None
        with self.disk_path.open("rb") as fh:
            for chunk in iter(lambda: fh.read(CHUNK_SIZE), b""):
                h.update(chunk)
        return h.digest()


def align_up(value: int, alignment: int = ALIGNMENT) -> int:
    rem = value % alignment
    return value if rem == 0 else value + (alignment - rem)


def pad_path_bytes(rel_path: str) -> bytes:
    raw = rel_path.encode("utf-8")
    pad_len = (4 - (len(raw) % 4)) % 4
    return raw + (b"\x00" * pad_len)


def map_desktop_to_mobile(rel_path: str, tex_paths: set[str]) -> str | None:
    """If rel_path is a desktop .bptc.ctex/.s3tc.ctex with a mobile counterpart in tex_paths, return it."""
    for old_ext, new_ext, _, _ in VARIANT_SWAPS:
        if rel_path.endswith(old_ext):
            candidate = rel_path[: -len(old_ext)] + new_ext
            if candidate in tex_paths:
                return candidate
    return None


def rewrite_import_text(text: str, tex_paths: set[str]) -> tuple[str, bool]:
    """Rewrite desktop texture remap paths inside a Godot .import file to mobile variants when present."""
    changed = False

    def replace_keyed(match: re.Match[str]) -> str:
        nonlocal changed
        prefix, old_tag, _rest, rel_target = match.groups()
        new_target = map_desktop_to_mobile(rel_target, tex_paths)
        if new_target is None:
            return match.group(0)
        new_tag = "astc" if old_tag == "bptc" else "etc2"
        changed = True
        return f'{prefix}{new_tag}="res://{new_target}"'

    updated = IMPORT_PATH_KEY_RE.sub(replace_keyed, text)

    def replace_ref(match: re.Match[str]) -> str:
        nonlocal changed
        rel_target = match.group(1)
        new_target = map_desktop_to_mobile(rel_target, tex_paths)
        if new_target is None:
            return match.group(0)
        changed = True
        return f'"res://{new_target}"'

    updated = IMPORT_REF_RE.sub(replace_ref, updated)
    return updated, changed


def rewrite_fmod_gdextension(text: str) -> tuple[str, bool]:
    """Point iOS FMOD GDExtension paths to the bundled .framework layout."""
    changed = False

    def replace_ios_lib(match: re.Match[str]) -> str:
        nonlocal changed
        prefix, _cfg, tmpl = match.groups()
        changed = True
        return f'{prefix}"res://addons/fmod/libs/ios/fmod.ios.template_{tmpl}.framework"'

    updated = FMOD_IOS_LIB_RE.sub(replace_ios_lib, text)
    return updated, changed


def find_english_font_fallbacks(src_root: pathlib.Path) -> tuple[str | None, str | None, set[str]]:
    """Find regular/bold English fallback .fontdata paths and all root English .fontdata paths."""
    fonts_dir = src_root / "fonts"
    english_fontdata: set[str] = set()
    regular_fallback: str | None = None
    bold_fallback: str | None = None

    if not fonts_dir.is_dir():
        return None, None, english_fontdata

    for path in sorted(fonts_dir.iterdir()):
        if not path.is_file():
            continue
        name_lower = path.name.lower()
        if not name_lower.endswith(FONT_IMPORT_EXTS):
            continue
        try:
            text = path.read_text(encoding="utf-8")
        except UnicodeDecodeError:
            continue
        refs = FONTDATA_REF_RE.findall(text)
        english_fontdata.update(refs)
        if not refs:
            continue
        if name_lower == "kreon_regular.ttf.import":
            regular_fallback = refs[0]
        elif name_lower == "kreon_bold.ttf.import":
            bold_fallback = refs[0]
        elif regular_fallback is None:
            regular_fallback = refs[0]

    if bold_fallback is None:
        bold_fallback = regular_fallback
    return regular_fallback, bold_fallback, english_fontdata


def rewrite_font_import_text(text: str, fallback_rel: str) -> tuple[str, bool]:
    """Rewrite .fontdata path/dest_files references inside a localized font .import file."""
    changed = False
    target = f'"res://{fallback_rel}"'

    def replace_ref(match: re.Match[str]) -> str:
        nonlocal changed
        if match.group(1) == fallback_rel:
            return match.group(0)
        changed = True
        return target

    updated = FONTDATA_REF_RE.sub(replace_ref, text)
    return updated, changed


def collect_sources(
    src_dir: pathlib.Path,
    tex_dir: pathlib.Path | None,
    override_cfg: pathlib.Path | None = None,
    english_only_fonts: bool = False,
) -> tuple[list[PackSource], dict[str, int]]:
    """Build deterministic sorted list of entries to write into the PCK."""
    src_root = src_dir.resolve()
    if not src_root.is_dir():
        raise ValueError(f"Source directory not found: {src_root}")

    tex_map: dict[str, pathlib.Path] = {}
    if tex_dir is not None and tex_dir.is_dir():
        tex_root = tex_dir.resolve()
        for path in sorted(tex_root.rglob("*")):
            if path.is_file():
                rel = path.relative_to(tex_root).as_posix()
                tex_map[rel] = path
    tex_paths = set(tex_map.keys())

    regular_font_fallback: str | None = None
    bold_font_fallback: str | None = None
    dropped_fontdata_paths: set[str] = set()
    localized_font_imports: dict[str, str] = {}

    if english_only_fonts:
        regular_font_fallback, bold_font_fallback, english_fontdata = find_english_font_fallbacks(src_root)
        if regular_font_fallback is not None:
            fonts_dir = src_root / "fonts"
            for locale in sorted(NON_ENGLISH_FONT_LOCALES):
                loc_dir = fonts_dir / locale
                if not loc_dir.is_dir():
                    continue
                for path in sorted(loc_dir.rglob("*")):
                    if not path.is_file():
                        continue
                    name_lower = path.name.lower()
                    if not name_lower.endswith(FONT_IMPORT_EXTS):
                        continue
                    rel = path.relative_to(src_root).as_posix()
                    try:
                        text = path.read_text(encoding="utf-8")
                    except UnicodeDecodeError:
                        continue
                    for fontdata_rel in FONTDATA_REF_RE.findall(text):
                        if fontdata_rel not in english_fontdata:
                            dropped_fontdata_paths.add(fontdata_rel)
                    fallback = (
                        bold_font_fallback
                        if ("bold" in name_lower and bold_font_fallback is not None)
                        else regular_font_fallback
                    )
                    localized_font_imports[rel] = fallback

    entries_by_path: dict[str, PackSource] = {}
    dropped_desktop_tex = 0
    rewritten_imports = 0
    patched_fmod_gdextension = 0
    dropped_fontdata = 0
    rewritten_font_imports = 0

    for path in sorted(src_root.rglob("*")):
        if not path.is_file():
            continue
        rel = path.relative_to(src_root).as_posix()

        # Drop superseded desktop GPU texture variants once a recooked mobile counterpart exists.
        if map_desktop_to_mobile(rel, tex_paths) is not None:
            dropped_desktop_tex += 1
            continue

        if rel in dropped_fontdata_paths:
            dropped_fontdata += 1
            continue

        if rel == "addons/fmod/fmod.gdextension":
            raw = path.read_bytes()
            try:
                text = raw.decode("utf-8")
            except UnicodeDecodeError:
                entries_by_path[rel] = PackSource(rel_path=rel, disk_path=path)
            else:
                updated, changed = rewrite_fmod_gdextension(text)
                if changed:
                    patched_fmod_gdextension += 1
                    entries_by_path[rel] = PackSource(rel_path=rel, memory_bytes=updated.encode("utf-8"))
                else:
                    entries_by_path[rel] = PackSource(rel_path=rel, disk_path=path)
        elif rel in localized_font_imports:
            raw = path.read_bytes()
            try:
                text = raw.decode("utf-8")
            except UnicodeDecodeError:
                entries_by_path[rel] = PackSource(rel_path=rel, disk_path=path)
            else:
                updated, changed = rewrite_font_import_text(text, localized_font_imports[rel])
                if changed:
                    rewritten_font_imports += 1
                    entries_by_path[rel] = PackSource(rel_path=rel, memory_bytes=updated.encode("utf-8"))
                else:
                    entries_by_path[rel] = PackSource(rel_path=rel, disk_path=path)
        elif rel.endswith(".import") and tex_paths:
            raw = path.read_bytes()
            try:
                text = raw.decode("utf-8")
            except UnicodeDecodeError:
                entries_by_path[rel] = PackSource(rel_path=rel, disk_path=path)
            else:
                updated, changed = rewrite_import_text(text, tex_paths)
                if changed:
                    rewritten_imports += 1
                    entries_by_path[rel] = PackSource(rel_path=rel, memory_bytes=updated.encode("utf-8"))
                else:
                    entries_by_path[rel] = PackSource(rel_path=rel, disk_path=path)
        else:
            entries_by_path[rel] = PackSource(rel_path=rel, disk_path=path)

    # Merge recooked mobile textures (takes precedence on path collisions).
    for rel, path in sorted(tex_map.items()):
        entries_by_path[rel] = PackSource(rel_path=rel, disk_path=path)

    if override_cfg is not None:
        if not override_cfg.is_file():
            raise ValueError(f"override.cfg not found: {override_cfg}")
        entries_by_path["override.cfg"] = PackSource(rel_path="override.cfg", disk_path=override_cfg.resolve())

    ordered = [entries_by_path[k] for k in sorted(entries_by_path.keys())]
    stats = {
        "total_files": len(ordered),
        "recooked_textures": len(tex_map),
        "dropped_desktop_textures": dropped_desktop_tex,
        "rewritten_imports": rewritten_imports,
        "patched_fmod_gdextension": patched_fmod_gdextension,
        "dropped_fontdata": dropped_fontdata,
        "rewritten_font_imports": rewritten_font_imports,
    }
    return ordered, stats


def pack_pck(
    src_dir: pathlib.Path,
    tex_dir: pathlib.Path | None,
    out_path: pathlib.Path,
    override_cfg: pathlib.Path | None = None,
    english_only_fonts: bool = False,
) -> dict[str, int]:
    """Pack src_dir + tex_dir into a GDPC v2 archive at out_path (atomic via .tmp rename)."""
    sources, stats = collect_sources(
        src_dir,
        tex_dir,
        override_cfg=override_cfg,
        english_only_fonts=english_only_fonts,
    )

    # Precompute padded paths, sizes, MD5 digests, and relative offsets.
    prepared: list[tuple[PackSource, bytes, int, int, bytes]] = []
    header_size = 4 + 28 + 64  # magic + 5*u32 + u64 + 16*u32 reserved = 96
    dir_size = 4  # file_count (u32)
    rel_offset = 0

    for src in sources:
        padded_path = pad_path_bytes(src.rel_path)
        dir_size += 4 + len(padded_path) + 8 + 8 + 16 + 4
        size = src.size()
        rel_offset = align_up(rel_offset, ALIGNMENT)
        prepared.append((src, padded_path, rel_offset, size, src.md5()))
        rel_offset += size

    file_base = align_up(header_size + dir_size, ALIGNMENT)

    out_path = out_path.resolve()
    out_path.parent.mkdir(parents=True, exist_ok=True)
    tmp_path = out_path.with_suffix(out_path.suffix + ".tmp")

    try:
        with tmp_path.open("wb") as dst:
            # 1. Header (96 bytes)
            dst.write(PCK_MAGIC)
            dst.write(
                struct.pack(
                    "<5IQ",
                    PCK_FORMAT_VERSION,
                    GODOT_MAJOR,
                    GODOT_MINOR,
                    GODOT_PATCH,
                    PACK_REL_FILEBASE,
                    file_base,
                )
            )
            dst.write(b"\x00" * 64)

            # 2. Directory table
            dst.write(struct.pack("<I", len(prepared)))
            for _src, padded_path, offset, size, digest in prepared:
                dst.write(struct.pack("<I", len(padded_path)))
                dst.write(padded_path)
                dst.write(struct.pack("<QQ16sI", offset, size, digest, 0))

            # Pad up to file_base
            cur = dst.tell()
            assert cur <= file_base
            if cur < file_base:
                dst.write(b"\x00" * (file_base - cur))

            # 3. File payloads (16-byte aligned relative to file_base)
            for src, _padded_path, offset, size, _digest in prepared:
                target_pos = file_base + offset
                cur = dst.tell()
                if cur < target_pos:
                    dst.write(b"\x00" * (target_pos - cur))
                if src.memory_bytes is not None:
                    dst.write(src.memory_bytes)
                else:
                    assert src.disk_path is not None
                    written = 0
                    with src.disk_path.open("rb") as fh:
                        for chunk in iter(lambda: fh.read(CHUNK_SIZE), b""):
                            dst.write(chunk)
                            written += len(chunk)
                    if written != size:
                        raise IOError(f"File size changed while packing {src.rel_path}: {written} != {size}")

        os.replace(tmp_path, out_path)
    except Exception:
        if tmp_path.exists():
            tmp_path.unlink()
        raise

    stats["output_bytes"] = out_path.stat().st_size
    return stats


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Repack Godot 4.x resources + recooked mobile textures into sts2.pck.")
    parser.add_argument("--src", required=True, help="Unpacked source PCK tree")
    parser.add_argument("--tex", default="", help="Recooked mobile texture tree (.astc.ctex / .etc2.ctex)")
    parser.add_argument("--out", required=True, help="Output .pck file path (e.g. sts2.pck)")
    parser.add_argument("--override-cfg", default="", help="Optional override.cfg to embed at PCK root")
    parser.add_argument(
        "--english-only-fonts",
        action="store_true",
        help="Drop non-English localized .fontdata files and remap their .import files to English fallback fonts",
    )
    args = parser.parse_args(argv)

    tex_dir = pathlib.Path(args.tex) if args.tex else None
    override_cfg = pathlib.Path(args.override_cfg) if args.override_cfg else None
    stats = pack_pck(
        pathlib.Path(args.src),
        tex_dir,
        pathlib.Path(args.out),
        override_cfg=override_cfg,
        english_only_fonts=args.english_only_fonts,
    )
    print(
        f"pack_pck: files={stats['total_files']} recooked_tex={stats['recooked_textures']} "
        f"dropped_desktop_tex={stats['dropped_desktop_textures']} "
        f"rewritten_imports={stats['rewritten_imports']} "
        f"patched_fmod={stats['patched_fmod_gdextension']} "
        f"dropped_fontdata={stats['dropped_fontdata']} "
        f"rewritten_font_imports={stats['rewritten_font_imports']} "
        f"output_bytes={stats['output_bytes']:,} -> {args.out}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
