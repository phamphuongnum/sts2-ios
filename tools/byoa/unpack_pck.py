#!/usr/bin/env python3
"""Unpack a Godot 4.x .pck archive (GDPC format v2 or v3) into a directory tree.

Pure Python 3 standard library implementation. Validates magic header, format version,
encryption flags, bounds, and blocks path traversal ('..' or absolute paths).

Usage:
    python3 tools/byoa/unpack_pck.py --pck /path/to/SlayTheSpire2.pck --out /path/to/pck_src
"""

from __future__ import annotations

import argparse
import hashlib
import os
import pathlib
import struct
import sys
from dataclasses import dataclass

PCK_MAGIC = b"GDPC"
PACK_DIR_ENCRYPTED = 1 << 0
PACK_REL_FILEBASE = 1 << 1
PACK_FILE_ENCRYPTED = 1 << 0
PACK_FILE_REMOVAL = 1 << 1
CHUNK_SIZE = 4 * 1024 * 1024


@dataclass(frozen=True)
class PckEntry:
    rel_path: str
    abs_offset: int
    size: int
    md5: bytes
    flags: int


def sanitize_rel_path(raw: str) -> str:
    """Normalize a PCK entry path and reject path traversal or absolute paths."""
    cleaned = raw.replace("\\", "/")
    if cleaned.startswith("res://"):
        cleaned = cleaned[len("res://") :]
    cleaned = cleaned.lstrip("/")
    if not cleaned:
        raise ValueError(f"Empty path in PCK entry: {raw!r}")
    parts = cleaned.split("/")
    for part in parts:
        if part in ("", ".", ".."):
            raise ValueError(f"Unsafe path component in PCK entry: {raw!r}")
        if ":" in part and len(part) >= 2 and part[1] == ":":
            raise ValueError(f"Drive-prefixed path in PCK entry: {raw!r}")
    return "/".join(parts)


def read_pck_entries(pck_path: pathlib.Path) -> tuple[dict[str, int], list[PckEntry]]:
    """Parse header and directory table of a Godot 4.x PCK v2/v3 file."""
    total_size = pck_path.stat().st_size
    if total_size < 96:
        raise ValueError(f"File too small to be a valid Godot PCK ({total_size} bytes): {pck_path}")

    with pck_path.open("rb") as fh:
        magic = fh.read(4)
        if magic != PCK_MAGIC:
            raise ValueError(f"Invalid PCK magic {magic!r} (expected {PCK_MAGIC!r}): {pck_path}")

        fmt_ver, ver_major, ver_minor, ver_patch, pack_flags, file_base = struct.unpack("<5IQ", fh.read(28))
        if fmt_ver not in (2, 3):
            raise ValueError(f"Unsupported PCK format version {fmt_ver} (supported: 2, 3)")
        if pack_flags & PACK_DIR_ENCRYPTED:
            raise ValueError("Encrypted PCK directory is not supported")

        dir_base = 0
        if fmt_ver == 3:
            (dir_base,) = struct.unpack("<Q", fh.read(8))
            fh.seek(64, os.SEEK_CUR)  # 16 x uint32 reserved
            if dir_base >= total_size:
                raise ValueError(f"dir_base ({dir_base}) exceeds file size ({total_size})")
            fh.seek(dir_base)
        else:
            fh.seek(64, os.SEEK_CUR)  # 16 x uint32 reserved

        count_bytes = fh.read(4)
        if len(count_bytes) < 4:
            raise ValueError("Truncated PCK directory header (missing file count)")
        (file_count,) = struct.unpack("<I", count_bytes)

        rel_offsets = bool(pack_flags & PACK_REL_FILEBASE)
        entries: list[PckEntry] = []
        for idx in range(file_count):
            plen_bytes = fh.read(4)
            if len(plen_bytes) < 4:
                raise ValueError(f"Truncated path length at entry {idx}")
            (path_len,) = struct.unpack("<I", plen_bytes)
            if path_len == 0 or path_len > 65536:
                raise ValueError(f"Invalid path length {path_len} at entry {idx}")
            raw_path = fh.read(path_len)
            if len(raw_path) < path_len:
                raise ValueError(f"Truncated path bytes at entry {idx}")
            entry_path = raw_path.rstrip(b"\x00").decode("utf-8")

            meta = fh.read(8 + 8 + 16 + 4)
            if len(meta) < 36:
                raise ValueError(f"Truncated entry metadata at entry {idx} ({entry_path})")
            offset, size, md5_bytes, flags = struct.unpack("<QQ16sI", meta)

            if flags & PACK_FILE_REMOVAL:
                continue
            if flags & PACK_FILE_ENCRYPTED:
                raise ValueError(f"Encrypted PCK file entry is not supported: {entry_path}")

            rel_path = sanitize_rel_path(entry_path)
            abs_offset = (file_base + offset) if rel_offsets else offset
            if abs_offset < 0 or size < 0 or abs_offset + size > total_size:
                raise ValueError(
                    f"Entry out of bounds: {rel_path} (offset={abs_offset}, size={size}, total={total_size})"
                )
            entries.append(PckEntry(rel_path=rel_path, abs_offset=abs_offset, size=size, md5=md5_bytes, flags=flags))

    header = {
        "format_version": fmt_ver,
        "engine_major": ver_major,
        "engine_minor": ver_minor,
        "engine_patch": ver_patch,
        "pack_flags": pack_flags,
        "file_base": file_base,
        "dir_base": dir_base,
        "file_count": len(entries),
    }
    return header, entries


def unpack_pck(pck_path: pathlib.Path, out_dir: pathlib.Path, verify_md5: bool = False) -> dict[str, int]:
    """Extract all entries of pck_path into out_dir."""
    header, entries = read_pck_entries(pck_path)
    out_root = out_dir.resolve()
    out_root.mkdir(parents=True, exist_ok=True)

    total_bytes = 0
    written = 0
    with pck_path.open("rb") as src:
        for entry in entries:
            dest = (out_root / entry.rel_path).resolve()
            try:
                dest.relative_to(out_root)
            except ValueError as exc:
                raise ValueError(f"Resolved output path escapes destination root: {entry.rel_path}") from exc

            dest.parent.mkdir(parents=True, exist_ok=True)
            src.seek(entry.abs_offset)
            remaining = entry.size
            hasher = hashlib.md5() if (verify_md5 and entry.md5 != b"\x00" * 16) else None
            with dest.open("wb") as dst:
                while remaining > 0:
                    chunk = src.read(min(CHUNK_SIZE, remaining))
                    if not chunk:
                        raise ValueError(f"Unexpected EOF while extracting {entry.rel_path}")
                    dst.write(chunk)
                    if hasher is not None:
                        hasher.update(chunk)
                    remaining -= len(chunk)
            if hasher is not None and hasher.digest() != entry.md5:
                raise ValueError(
                    f"MD5 mismatch for {entry.rel_path}: expected {entry.md5.hex()}, got {hasher.hexdigest()}"
                )
            total_bytes += entry.size
            written += 1

    return {
        **header,
        "extracted_files": written,
        "extracted_bytes": total_bytes,
    }


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Unpack a Godot 4.x .pck archive (v2/v3).")
    parser.add_argument("--pck", required=True, help="Path to input .pck file (e.g. SlayTheSpire2.pck)")
    parser.add_argument("--out", required=True, help="Destination directory for extracted res:// tree")
    parser.add_argument("--verify-md5", action="store_true", help="Verify each entry's MD5 digest while unpacking")
    args = parser.parse_args(argv)

    pck_path = pathlib.Path(args.pck)
    if not pck_path.is_file():
        sys.stderr.write(f"unpack_pck: input file not found: {pck_path}\n")
        return 1

    stats = unpack_pck(pck_path, pathlib.Path(args.out), verify_md5=args.verify_md5)
    print(
        f"unpack_pck: format=v{stats['format_version']} "
        f"godot={stats['engine_major']}.{stats['engine_minor']}.{stats['engine_patch']} "
        f"files={stats['extracted_files']} bytes={stats['extracted_bytes']:,} -> {args.out}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
