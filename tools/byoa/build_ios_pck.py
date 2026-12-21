#!/usr/bin/env python3
"""End-to-end BYOA converter: Steam SlayTheSpire2.pck -> iOS-ready sts2.pck.

Orchestrates the full local asset conversion pipeline on Windows, macOS, or Linux:
  1. unpack_pck.py                 Extract Steam .pck -> <work>/pck113/
  2. tools/texdump/make_plan.py    Generate _plan.json & _verify.json
  3. godot --headless recook.gd    Recook BPTC -> ASTC 4x4 and S3TC -> ETC2
  4. godot --headless verify.gd    Spot-check recooked texture headers & formats
  5. pack_pck.py                   Rewrite .import paths, drop desktop variants, pack GDPC v2
  6. godot --headless pckcheck.gd  Mount & validate every .ctex inside the output sts2.pck

Usage:
    python3 tools/byoa/build_ios_pck.py \
        --steam-pck "/path/to/SlayTheSpire2.pck" \
        --godot "/path/to/godot" \
        --out sts2.pck
"""

from __future__ import annotations

import argparse
import hashlib
import os
import pathlib
import shutil
import subprocess
import sys
import tempfile

BYOA_DIR = pathlib.Path(__file__).resolve().parent
REPO_ROOT = BYOA_DIR.parent.parent
TEXDUMP_DIR = REPO_ROOT / "tools" / "texdump"


def sha256_file(path: pathlib.Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as fh:
        for chunk in iter(lambda: fh.read(4 * 1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def run_step(title: str, cmd: list[str], env: dict[str, str] | None = None) -> None:
    print(f"\n==> {title}")
    print("    $ " + " ".join(cmd))
    proc = subprocess.run(cmd, env=env)
    if proc.returncode != 0:
        raise SystemExit(f"build_ios_pck: step failed ({title}) with exit code {proc.returncode}")


def resolve_godot(godot_arg: str) -> str:
    if godot_arg:
        found = shutil.which(godot_arg) or (godot_arg if pathlib.Path(godot_arg).is_file() else "")
        if not found:
            raise SystemExit(f"build_ios_pck: Godot executable not found: {godot_arg}")
        return found
    for candidate in ("godot", "godot4", "Godot_mono", "/Applications/Godot_mono.app/Contents/MacOS/Godot"):
        found = shutil.which(candidate) or (candidate if pathlib.Path(candidate).is_file() else "")
        if found:
            return found
    raise SystemExit(
        "build_ios_pck: Godot 4.5.1 executable not found on PATH; pass --godot /path/to/godot"
    )


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(
        description="Convert a legitimate Steam SlayTheSpire2.pck into an iOS-ready sts2.pck (BYOA)."
    )
    parser.add_argument("--steam-pck", required=True, help="Path to your Steam SlayTheSpire2.pck")
    parser.add_argument("--godot", default="", help="Path to Godot 4.5.1 binary (or on PATH)")
    parser.add_argument("--out", default="sts2.pck", help="Output iOS PCK path (default: ./sts2.pck)")
    parser.add_argument(
        "--work",
        default="",
        help="Optional persistent working directory (enables resume if recook is interrupted)",
    )
    parser.add_argument("--override-cfg", default="", help="Optional override.cfg to embed at PCK root")
    parser.add_argument(
        "--astc-format",
        choices=("8x8", "hybrid", "4x4"),
        default="8x8",
        help="ASTC compression mode: 8x8 (default, forces all ASTC to 8x8), hybrid (>=512px uses 8x8), or 4x4",
    )
    parser.add_argument(
        "--english-only-fonts",
        action="store_true",
        help="Drop non-English localized .fontdata files and remap their .import files to English fallback fonts",
    )
    parser.add_argument("--skip-pckcheck", action="store_true", help="Skip final Godot pckcheck.gd validation")
    parser.add_argument("--keep-work", action="store_true", help="Do not delete temporary working directory")
    args = parser.parse_args(argv)

    steam_pck = pathlib.Path(args.steam_pck).expanduser().resolve()
    if not steam_pck.is_file():
        raise SystemExit(f"build_ios_pck: Steam PCK not found: {steam_pck}")

    godot_bin = resolve_godot(args.godot)
    out_path = pathlib.Path(args.out).expanduser().resolve()

    created_temp = False
    if args.work:
        work_root = pathlib.Path(args.work).expanduser().resolve()
        work_root.mkdir(parents=True, exist_ok=True)
    else:
        work_root = pathlib.Path(tempfile.mkdtemp(prefix="sts2_byoa_"))
        created_temp = True

    # tools/texdump/{recook,verify}.gd expect <STS2_WORKSPACE>/pck113 and <STS2_WORKSPACE>/pck113_tex.
    src_tree = work_root / "pck113"
    tex_tree = work_root / "pck113_tex"
    plan_json = TEXDUMP_DIR / "_plan.json"
    verify_json = TEXDUMP_DIR / "_verify.json"

    env = os.environ.copy()
    env["STS2_WORKSPACE"] = str(work_root)
    env["STS2_ASTC_FORMAT"] = args.astc_format

    try:
        if not (src_tree / ".godot" / "imported").is_dir():
            run_step(
                "1/6 Unpacking Steam PCK",
                [sys.executable, str(BYOA_DIR / "unpack_pck.py"), "--pck", str(steam_pck), "--out", str(src_tree)],
            )
        else:
            print(f"\n==> 1/6 Reusing existing unpacked tree: {src_tree}")

        run_step(
            "2/6 Generating texture recook plan",
            [
                sys.executable,
                str(TEXDUMP_DIR / "make_plan.py"),
                "--tree",
                str(src_tree),
                "--out",
                str(plan_json),
                "--verify-out",
                str(verify_json),
            ],
        )

        run_step(
            "3/6 Recooking desktop textures (BPTC -> ASTC, S3TC -> ETC2)",
            [godot_bin, "--headless", "--path", str(TEXDUMP_DIR), "--script", "recook.gd"],
            env=env,
        )

        run_step(
            "4/6 Spot-checking recooked textures",
            [godot_bin, "--headless", "--path", str(TEXDUMP_DIR), "--script", "verify.gd"],
            env=env,
        )

        pack_cmd = [
            sys.executable,
            str(BYOA_DIR / "pack_pck.py"),
            "--src",
            str(src_tree),
            "--tex",
            str(tex_tree),
            "--out",
            str(out_path),
        ]
        if args.override_cfg:
            pack_cmd.extend(["--override-cfg", str(pathlib.Path(args.override_cfg).expanduser().resolve())])
        if args.english_only_fonts:
            pack_cmd.append("--english-only-fonts")
        run_step("5/6 Packing iOS sts2.pck (GDPC v2)", pack_cmd)

        if not args.skip_pckcheck:
            run_step(
                "6/6 Validating output PCK with Godot (pckcheck.gd)",
                [godot_bin, "--headless", "--path", str(TEXDUMP_DIR), "--script", "pckcheck.gd", "--", str(out_path)],
                env=env,
            )
        else:
            print("\n==> 6/6 Skipped pckcheck.gd (--skip-pckcheck)")

        size_bytes = out_path.stat().st_size
        digest = sha256_file(out_path)
        print("\n============================================================")
        print("SUCCESS: iOS sts2.pck built!")
        print(f"  File:   {out_path}")
        print(f"  Size:   {size_bytes:,} bytes (~{size_bytes / (1024 * 1024):.1f} MiB)")
        print(f"  SHA256: {digest}")
        print("------------------------------------------------------------")
        print("Next step on iPhone / iPad:")
        print("  Copy this file to: Files -> On My iPhone -> Slay the Spire 2 -> sts2.pck")
        print("  (or pick it directly via the in-app setup screen on first launch).")
        print("============================================================")
    finally:
        for gen in (plan_json, verify_json):
            if gen.exists():
                gen.unlink()
        if created_temp:
            if args.keep_work:
                print(f"build_ios_pck: keeping temporary workspace at {work_root}")
            else:
                shutil.rmtree(work_root, ignore_errors=True)

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
