#!/usr/bin/env python3
"""Automated roundtrip & security tests for tools/byoa/{pack_pck,unpack_pck}.py.

Verifies:
  1. GDPC v2 pack -> unpack roundtrip with 16-byte alignment and MD5 verification.
  2. Automatic .import rewriting (.bptc.ctex -> .astc.ctex, .s3tc.ctex -> .etc2.ctex,
     including path=, path.s3tc=, and dest_files=[...]) only when mobile counterparts exist.
  3. Removal of superseded desktop .bptc.ctex/.s3tc.ctex payloads and retention of unconverted ones.
  4. Optional override.cfg embedding.
  5. GDPC v3 (dir_base at end of file) unpacking.
  6. Path traversal ('../') rejection in unpack_pck.py.
"""

from __future__ import annotations

import hashlib
import pathlib
import struct
import sys
import tempfile

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import pack_pck  # noqa: E402
import unpack_pck  # noqa: E402


def write_file(root: pathlib.Path, rel: str, data: bytes) -> None:
    p = root / rel
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_bytes(data)


def build_synthetic_pck_v3(out_path: pathlib.Path, files: dict[str, bytes]) -> None:
    """Construct a minimal valid Godot 4.5 PCK v3 (dir_base after payloads)."""
    header_size = 4 + 28 + 8 + 64  # 104 bytes
    file_base = pack_pck.align_up(header_size, 16)
    entries_meta: list[tuple[bytes, int, int, bytes]] = []

    payload_buf = bytearray()
    for rel, data in sorted(files.items()):
        rel_off = pack_pck.align_up(len(payload_buf), 16)
        if rel_off > len(payload_buf):
            payload_buf.extend(b"\x00" * (rel_off - len(payload_buf)))
        payload_buf.extend(data)
        entries_meta.append((pack_pck.pad_path_bytes(rel), rel_off, len(data), hashlib.md5(data).digest()))

    dir_base = pack_pck.align_up(file_base + len(payload_buf), 16)
    with out_path.open("wb") as fh:
        fh.write(b"GDPC")
        fh.write(struct.pack("<5IQQ", 3, 4, 5, 1, unpack_pck.PACK_REL_FILEBASE, file_base, dir_base))
        fh.write(b"\x00" * 64)
        fh.write(b"\x00" * (file_base - fh.tell()))
        fh.write(payload_buf)
        fh.write(b"\x00" * (dir_base - fh.tell()))
        fh.write(struct.pack("<I", len(entries_meta)))
        for padded_path, rel_off, size, md5_bytes in entries_meta:
            fh.write(struct.pack("<I", len(padded_path)))
            fh.write(padded_path)
            fh.write(struct.pack("<QQ16sI", rel_off, size, md5_bytes, 0))


def test_v2_roundtrip_and_import_rewrite() -> None:
    with tempfile.TemporaryDirectory(prefix="sts2_pck_test_") as tmpdir:
        tmp = pathlib.Path(tmpdir)
        src = tmp / "src"
        tex = tmp / "tex"

        bptc_bytes = b"GST2" + b"\x01\x00\x00\x00" + b"DESKTOP_BPTC_PAYLOAD" * 17
        s3tc_bytes = b"GST2" + b"\x01\x00\x00\x00" + b"DESKTOP_S3TC_PAYLOAD" * 13
        keep_bptc_bytes = b"GST2" + b"\x01\x00\x00\x00" + b"UNCONVERTED_BPTC"
        astc_bytes = b"GST2" + b"\x01\x00\x00\x00" + b"MOBILE_ASTC_4X4_PAYLOAD" * 11
        etc2_bytes = b"GST2" + b"\x01\x00\x00\x00" + b"MOBILE_ETC2_PAYLOAD" * 19
        project_bin = b"ECFG\x00\x00\x00\x00dummy_project_binary"
        nested_json = b'{"hello": "world", "unicode": "\xe2\x9c\x93"}\n'
        override_bytes = b"[display]\nwindow/size/viewport_width=1680\n"

        hero_import = (
            '[remap]\n'
            'importer="texture"\n'
            'path="res://.godot/imported/hero.png-abc123.bptc.ctex"\n'
            '\n[deps]\n'
            'source_file="res://assets/hero.png"\n'
            'dest_files=["res://.godot/imported/hero.png-abc123.bptc.ctex"]\n'
        ).encode("utf-8")

        icon_import = (
            '[remap]\n'
            'importer="texture"\n'
            'path.s3tc="res://.godot/imported/icon.png-def456.s3tc.ctex"\n'
            '\n[deps]\n'
            'source_file="res://assets/icon.png"\n'
            'dest_files=["res://.godot/imported/icon.png-def456.s3tc.ctex"]\n'
        ).encode("utf-8")

        keep_import = (
            '[remap]\n'
            'importer="texture"\n'
            'path="res://.godot/imported/keep.png-999.bptc.ctex"\n'
            '\n[deps]\n'
            'dest_files=["res://.godot/imported/keep.png-999.bptc.ctex"]\n'
        ).encode("utf-8")

        write_file(src, ".godot/imported/hero.png-abc123.bptc.ctex", bptc_bytes)
        write_file(src, ".godot/imported/icon.png-def456.s3tc.ctex", s3tc_bytes)
        write_file(src, ".godot/imported/keep.png-999.bptc.ctex", keep_bptc_bytes)
        write_file(src, "assets/hero.png.import", hero_import)
        write_file(src, "assets/icon.png.import", icon_import)
        write_file(src, "assets/keep.png.import", keep_import)
        write_file(src, "project.binary", project_bin)
        write_file(src, "nested/sub/dir/data.json", nested_json)

        write_file(tex, ".godot/imported/hero.png-abc123.astc.ctex", astc_bytes)
        write_file(tex, ".godot/imported/icon.png-def456.etc2.ctex", etc2_bytes)

        override_cfg = tmp / "override.cfg"
        override_cfg.write_bytes(override_bytes)

        # 1. Plain pack -> unpack (no tex recook)
        raw_pck = tmp / "steam_mini.pck"
        pack_stats = pack_pck.pack_pck(src, None, raw_pck)
        assert pack_stats["total_files"] == 8
        assert pack_stats["dropped_desktop_textures"] == 0

        raw_out = tmp / "unpacked_raw"
        unpack_stats = unpack_pck.unpack_pck(raw_pck, raw_out, verify_md5=True)
        assert unpack_stats["format_version"] == 2
        assert unpack_stats["extracted_files"] == 8
        assert (raw_out / ".godot/imported/hero.png-abc123.bptc.ctex").read_bytes() == bptc_bytes
        assert (raw_out / "nested/sub/dir/data.json").read_bytes() == nested_json

        # 2. iOS repack with --tex and --override-cfg
        ios_pck = tmp / "sts2_ios_mini.pck"
        ios_stats = pack_pck.pack_pck(src, tex, ios_pck, override_cfg=override_cfg)
        assert ios_stats["recooked_textures"] == 2
        assert ios_stats["dropped_desktop_textures"] == 2
        assert ios_stats["rewritten_imports"] == 2
        assert ios_stats["total_files"] == 9  # 8 - 2 desktop + 2 mobile + 1 override.cfg

        header, entries = unpack_pck.read_pck_entries(ios_pck)
        assert header["format_version"] == 2
        assert header["file_base"] % 16 == 0
        for e in entries:
            assert e.abs_offset % 16 == 0, f"unaligned payload offset for {e.rel_path}: {e.abs_offset}"

        ios_out = tmp / "unpacked_ios"
        unpack_pck.unpack_pck(ios_pck, ios_out, verify_md5=True)

        assert not (ios_out / ".godot/imported/hero.png-abc123.bptc.ctex").exists()
        assert not (ios_out / ".godot/imported/icon.png-def456.s3tc.ctex").exists()
        assert (ios_out / ".godot/imported/hero.png-abc123.astc.ctex").read_bytes() == astc_bytes
        assert (ios_out / ".godot/imported/icon.png-def456.etc2.ctex").read_bytes() == etc2_bytes
        assert (ios_out / ".godot/imported/keep.png-999.bptc.ctex").read_bytes() == keep_bptc_bytes
        assert (ios_out / "project.binary").read_bytes() == project_bin
        assert (ios_out / "nested/sub/dir/data.json").read_bytes() == nested_json
        assert (ios_out / "override.cfg").read_bytes() == override_bytes

        new_hero_imp = (ios_out / "assets/hero.png.import").read_text(encoding="utf-8")
        assert ".bptc.ctex" not in new_hero_imp
        assert 'path="res://.godot/imported/hero.png-abc123.astc.ctex"' in new_hero_imp
        assert 'dest_files=["res://.godot/imported/hero.png-abc123.astc.ctex"]' in new_hero_imp

        new_icon_imp = (ios_out / "assets/icon.png.import").read_text(encoding="utf-8")
        assert ".s3tc.ctex" not in new_icon_imp
        assert 'path.etc2="res://.godot/imported/icon.png-def456.etc2.ctex"' in new_icon_imp
        assert 'dest_files=["res://.godot/imported/icon.png-def456.etc2.ctex"]' in new_icon_imp

        # Unconverted texture's .import must remain untouched
        assert (ios_out / "assets/keep.png.import").read_bytes() == keep_import


def test_v3_unpack() -> None:
    with tempfile.TemporaryDirectory(prefix="sts2_pck_v3_") as tmpdir:
        tmp = pathlib.Path(tmpdir)
        pck_v3 = tmp / "sample_v3.pck"
        payloads = {
            "project.binary": b"V3_PROJECT_DATA",
            "deep/path/file.txt": b"hello from godot 4.5 pck v3!\n" * 5,
        }
        build_synthetic_pck_v3(pck_v3, payloads)
        out = tmp / "out"
        stats = unpack_pck.unpack_pck(pck_v3, out, verify_md5=True)
        assert stats["format_version"] == 3
        assert stats["extracted_files"] == 2
        for rel, data in payloads.items():
            assert (out / rel).read_bytes() == data


def test_path_traversal_rejected() -> None:
    for bad in ("../escape.txt", "a/../../escape.txt", "res://../escape.txt", "C:/windows/win.ini", ""):
        try:
            unpack_pck.sanitize_rel_path(bad)
        except ValueError:
            continue
        raise AssertionError(f"Expected ValueError for unsafe path {bad!r}")


def test_fmod_and_english_only_fonts() -> None:
    with tempfile.TemporaryDirectory(prefix="sts2_pck_fmod_fonts_") as tmpdir:
        tmp = pathlib.Path(tmpdir)
        src = tmp / "src"

        fmod_ext = (
            "[configuration]\n"
            'entry_symbol = "fmod_library_init"\n'
            "[libraries]\n"
            'ios.debug  = "res://addons/fmod/libs/ios/libGodotFmod.ios.template_debug.xcframework"\n'
            'ios.release  = "res://addons/fmod/libs/ios/libGodotFmod.ios.template_release.xcframework"\n'
        ).encode("utf-8")
        en_reg = b"FONTDATA_EN_REG"
        en_bold = b"FONTDATA_EN_BOLD"
        jpn_reg = b"FONTDATA_JPN_REG"
        zhs_bold = b"FONTDATA_ZHS_BOLD"

        en_reg_imp = (
            '[remap]\nimporter="font_data_dynamic"\n'
            'path="res://.godot/imported/kreon_regular.ttf-111.fontdata"\n'
            '[deps]\ndest_files=["res://.godot/imported/kreon_regular.ttf-111.fontdata"]\n'
        ).encode("utf-8")
        en_bold_imp = (
            '[remap]\nimporter="font_data_dynamic"\n'
            'path="res://.godot/imported/kreon_bold.ttf-222.fontdata"\n'
            '[deps]\ndest_files=["res://.godot/imported/kreon_bold.ttf-222.fontdata"]\n'
        ).encode("utf-8")
        jpn_imp = (
            '[remap]\nimporter="font_data_dynamic"\n'
            'path="res://.godot/imported/jpn_reg.otf-333.fontdata"\n'
            '[deps]\ndest_files=["res://.godot/imported/jpn_reg.otf-333.fontdata"]\n'
        ).encode("utf-8")
        zhs_bold_imp = (
            '[remap]\nimporter="font_data_dynamic"\n'
            'path="res://.godot/imported/zhs_bold.otf-444.fontdata"\n'
            '[deps]\ndest_files=["res://.godot/imported/zhs_bold.otf-444.fontdata"]\n'
        ).encode("utf-8")

        write_file(src, "addons/fmod/fmod.gdextension", fmod_ext)
        write_file(src, ".godot/imported/kreon_regular.ttf-111.fontdata", en_reg)
        write_file(src, ".godot/imported/kreon_bold.ttf-222.fontdata", en_bold)
        write_file(src, ".godot/imported/jpn_reg.otf-333.fontdata", jpn_reg)
        write_file(src, ".godot/imported/zhs_bold.otf-444.fontdata", zhs_bold)
        write_file(src, "fonts/kreon_regular.ttf.import", en_reg_imp)
        write_file(src, "fonts/kreon_bold.ttf.import", en_bold_imp)
        write_file(src, "fonts/jpn/jpn_reg.otf.import", jpn_imp)
        write_file(src, "fonts/zhs/zhs_bold.otf.import", zhs_bold_imp)

        out_pck = tmp / "out.pck"
        stats = pack_pck.pack_pck(src, None, out_pck, english_only_fonts=True)
        assert stats["patched_fmod_gdextension"] == 1
        assert stats["dropped_fontdata"] == 2
        assert stats["rewritten_font_imports"] == 2

        unpacked = tmp / "unpacked"
        unpack_pck.unpack_pck(out_pck, unpacked, verify_md5=True)

        patched_ext = (unpacked / "addons/fmod/fmod.gdextension").read_text(encoding="utf-8")
        assert "libGodotFmod.ios.template_" not in patched_ext
        assert 'ios.debug  = "res://addons/fmod/libs/ios/fmod.ios.template_debug.framework"' in patched_ext
        assert 'ios.release  = "res://addons/fmod/libs/ios/fmod.ios.template_release.framework"' in patched_ext

        assert (unpacked / ".godot/imported/kreon_regular.ttf-111.fontdata").read_bytes() == en_reg
        assert (unpacked / ".godot/imported/kreon_bold.ttf-222.fontdata").read_bytes() == en_bold
        assert not (unpacked / ".godot/imported/jpn_reg.otf-333.fontdata").exists()
        assert not (unpacked / ".godot/imported/zhs_bold.otf-444.fontdata").exists()

        new_jpn = (unpacked / "fonts/jpn/jpn_reg.otf.import").read_text(encoding="utf-8")
        assert 'path="res://.godot/imported/kreon_regular.ttf-111.fontdata"' in new_jpn
        assert 'dest_files=["res://.godot/imported/kreon_regular.ttf-111.fontdata"]' in new_jpn

        new_zhs = (unpacked / "fonts/zhs/zhs_bold.otf.import").read_text(encoding="utf-8")
        assert 'path="res://.godot/imported/kreon_bold.ttf-222.fontdata"' in new_zhs
        assert 'dest_files=["res://.godot/imported/kreon_bold.ttf-222.fontdata"]' in new_zhs


def main() -> int:
    test_v2_roundtrip_and_import_rewrite()
    test_fmod_and_english_only_fonts()
    test_v3_unpack()
    test_path_traversal_rejected()
    print("test_pck_roundtrip: ALL TESTS PASSED")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
