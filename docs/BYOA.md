# BYOA Guide — Converting Your Steam `SlayTheSpire2.pck` for iOS

Default CI builds (`bundle_pck=false`) produce a lightweight unsigned shell IPA (~100–150 MiB) **without** copyrighted game assets. On first launch, the iOS app reads `sts2.pck` from its sandbox `Documents/` folder (`Files → On My iPhone → Slay the Spire 2 → sts2.pck`).

Because the desktop Steam `.pck` only ships **BPTC (BC7)** and **S3TC (DXT5/DXT1)** GPU textures — which Apple Metal on iOS cannot sample — you must recook those textures to **ASTC 4×4** and **ETC2** locally using your own legitimate Steam copy of *Slay the Spire 2*.

---

## Prerequisites

1. A legitimate Steam installation of **Slay the Spire 2** (locate `SlayTheSpire2.pck` inside your Steam game folder).
2. **Python 3.10+** (standard library only — no `pip install` needed).
3. **Godot 4.5.1** desktop binary (Standard or .NET/Mono edition; used in `--headless` mode to transcode textures and validate the final pack).
4. ~4–5 GB of free temporary disk space during conversion.

---

## One-Command Conversion (Windows / macOS / Linux)

From the root of this repository:

```bash
python3 tools/byoa/build_ios_pck.py \
  --steam-pck "/path/to/SlayTheSpire2.pck" \
  --godot "/path/to/godot" \
  --out sts2.pck
```

### Useful Options

- `--astc-format {8x8,hybrid,4x4}`: ASTC compression mode for `recook.gd` and `verify.gd` (default: `8x8`, which forces all ASTC textures to 8×8 to keep `sts2.pck` compact and reduce VRAM pressure on iOS; use `hybrid` for 4×4 `< 512 px` / 8×8 `≥ 512 px`, or `4x4` for maximum sharpness).
- `--english-only-fonts`: Drop non-English localized `.fontdata` payloads (`jpn`, `kor`, `rus`, `tha`, `zhs`, `zht`) and rewrite their `.import` files to point at English fallback fonts (`kreon_regular` / `kreon_bold`), saving ~350+ MiB.
- `--work /path/to/workdir`: Use a persistent workspace directory instead of a temporary folder. If texture recooking (~3 minutes for ~1,573 textures) is interrupted, re-running with the same `--work` automatically skips textures already recooked.
- `--override-cfg /path/to/override.cfg`: Embed an optional `override.cfg` at the root of `sts2.pck`.
- `--skip-pckcheck`: Skip the final Godot `pckcheck.gd` validation pass (not recommended unless debugging).
- `--keep-work`: Keep the temporary working directory after completion.

---

## What the Pipeline Does

`tools/byoa/build_ios_pck.py` chains 6 steps automatically:

1. **`tools/byoa/unpack_pck.py`** — Extracts your Steam `SlayTheSpire2.pck` (supports Godot 4.x `GDPC` format v2 and v3) into `<work>/pck113/`, validating magic bytes, bounds, and blocking path traversal.
2. **`tools/texdump/make_plan.py`** — Scans `<work>/pck113/.godot/imported/` and lists every `.bptc.ctex` (→ `.astc.ctex`) and `.s3tc.ctex` (→ `.etc2.ctex`) texture variant.
3. **`tools/texdump/recook.gd` (Godot headless)** — Decompresses each desktop `.ctex` and recompresses it to ASTC 4×4 (format 35) or ETC2 (format 30/31) under `<work>/pck113_tex/.godot/imported/`.
4. **`tools/texdump/verify.gd` (Godot headless)** — Spot-checks a sample of recooked ASTC and ETC2 files to confirm valid `GST2` headers and mobile formats.
5. **`tools/byoa/pack_pck.py`** — Rewrites `.import` remap paths (`path=`, `path.bptc=`, `path.s3tc=`, `dest_files=`) to point at the recooked `.astc.ctex`/`.etc2.ctex` files, drops the superseded desktop `.bptc.ctex`/`.s3tc.ctex` payloads, patches `addons/fmod/fmod.gdextension` (`libGodotFmod.ios.template_*.xcframework` → `fmod.ios.template_*.framework`) so iOS FMOD audio loads correctly, optionally strips non-English `.fontdata` with `--english-only-fonts`, and packs a 16-byte-aligned `GDPC` v2 `sts2.pck` with MD5 digests.
6. **`tools/texdump/pckcheck.gd` (Godot headless)** — Mounts the freshly built `sts2.pck` and loads every `.ctex` referenced by `.import` files to guarantee zero missing/corrupt textures.

---

## Transferring `sts2.pck` to Your iPhone / iPad

1. Sign and install `sts2-unsigned.ipa` using AltStore, SideStore, Sideloadly, `lc sign`, or `./SIGN_IOS.sh`.
2. Launch **Slay the Spire 2** once — if `sts2.pck` is not present yet, the built-in setup screen (`Sts2PckLoader.m`) will appear.
3. Provide `sts2.pck` using either method:
   - **Files app (recommended):** Copy `sts2.pck` via AirDrop, Finder/iTunes File Sharing, or iCloud Drive into **Files → On My iPhone → Slay the Spire 2 → `sts2.pck`**, then switch back to the app and tap **"Kiểm tra lại (Đã copy vào Tệp)"**.
   - **In-app picker:** Tap **"Chọn tệp sts2.pck..."** on the setup screen and pick `sts2.pck` from Files / iCloud Drive; the app copies it atomically with a progress bar and boots directly into the game.

`Documents/sts2.pck` is automatically marked with `NSURLIsExcludedFromBackupKey` so it does not consume iCloud Backup quota, and it persists across IPA re-signs/updates.

---

## Troubleshooting

- **"Invalid PCK magic" or file rejected by iOS setup screen:** Ensure you transferred the **uncompressed** `sts2.pck` (starts with ASCII `GDPC`, ≥ 10 MiB), not a `.zip` archive (`PK\x03\x04`).
- **Textures look black or missing:** Do not skip step 6 (`pckcheck.gd`); confirm `failed=0` and that format histogram contains `35` (ASTC) and `30`/`31` (ETC2) with no `22`/`23`/`24` (BPTC/S3TC).
- **Audio banks (`banks/desktop/*.bank`):** Ensure your Steam `.pck` includes FMOD banks (or place them under `banks/desktop/` inside the pack) matching the game version (`v0.111.1`).
