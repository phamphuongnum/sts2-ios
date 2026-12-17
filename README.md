# Slay the Spire 2 · iOS Port

iOS (arm64, iOS 14.0+) port of **Slay the Spire 2** (`v0.111.1`), built on **Godot 4.5.1 Mono** and **.NET 9 NativeAOT**.

## Repository Structure

| Path | Description |
|---|---|
| `src/` | C# game source (minimal `// [PORT]` hooks), iOS touch adapter (`TouchInputAdapter`), and NativeAOT entry point (`Main.cs`) |
| `port/` | Standalone iOS port helpers (`PortPlatform`, `PortSafeArea`, `PortCardPreview`, `PortTouchScroll`, `PortShaderWarmup`, `PortFrameGovernor`, `PortFpsOverlay`, `PortMemoryPressure`, `PortParticleTuner`) |
| `tools/` | Build & patching utilities (`BfiPatch`, `BfiScan`, `TypeFlags`, `patch_pbxproj.py`, `weaken_fmod_bind.py`, `refresh_release_notes.py`) |
| `sts2.xcodeproj/` | Xcode project template configured for `arm64`, iOS 14.0+, landscape orientation, and embedded frameworks |
| `sts2/` | iOS app shell (`Info.plist`, entitlements, launch assets) |
| `checksums.sha256` | Pinned SHA-256 checksums for binary archives downloaded during CI builds |
| `.github/workflows/ios.yml` | GitHub Actions workflow (`macos-15-intel` default; optional `macos-15` Apple Silicon via `runner` input) that builds & publishes `sts2-unsigned.ipa` to the rolling `ios-dev` prerelease |
| `.github/workflows/ci-check.yml` | Linux CI gate (`ubuntu-latest`) for C# compilation, `TypeFlags`/`BfiScan`, and script/YAML/plist/BOM lints |
| `INSTALL_IOS.md` | Installation, signing, and bundle structure guide |
| `docs/RELEASE_NOTES.md` | Release notes template populated by CI |

## Large Release Assets (Not Stored in Git)

The workflow fetches three binary archives at build time and verifies each against `checksums.sha256`:
- **`sts2.pck.zip`** (currently fetched from `PCK_TAG=v0.113.1-ios` until a dedicated `v0.111.1` `.pck` release asset is uploaded): Exported from **Godot 4.5.1 .NET (Mono)** with the `dotnet` feature enabled (`*.tpsheet, *.atlas, *.skel, *.spine`, optionally `*.bank`).
- **`sts2-frameworks.zip`** (`v0.107.1-ios`): Contains `sts2.xcframework` (`libgodot.a` built with `module_mono_enabled=yes`) and `MoltenVK.xcframework`. Currently fetched from `HDZ123321/sts2-ios` (pinned by SHA-256 in `checksums.sha256`); mirror this archive to this repo's own Releases and set `FW_REPO: ${{ github.repository }}` in `.github/workflows/ios.yml` to remove the external repository dependency.
- **`spine-godot-ios.zip`** (`spine-godot-ios`): Patched Spine 4.2 GDExtension without GPU readback.

## Key Technical Notes

1. **.NET 9 NativeAOT (`sts2.dylib`):** `dotnet publish -c ExportRelease -r ios-arm64 -p:PublishAot=true -p:StripSymbols=true` compiles C# into `sts2.dylib`, packaged as `sts2_aot.xcframework` and linked into `sts2.app/Frameworks/` (set `upload_dsym=true` when dispatching the workflow to upload dSYMs as a separate CI artifact).
2. **`beforefieldinit` Patch (`tools/BfiPatch`, `tools/TypeFlags`, `tools/BfiScan`):** Restores `BeforeFieldInit` on the 7 types listed in `bfi_types.txt` on the ILC input assembly (`.godot/mono/temp/obj/ExportRelease/ios-arm64/sts2.dll`) so `ModelDb.Init()` does not trigger premature static constructors (`Darv`, `JungleMazeAdventure`, etc.). Verified in CI by `TypeFlags` and `BfiScan --fail-on-problems`.
3. **FMOD & Spine:** `libspine_godot` and `fmod` are embedded as frameworks. FMOD's flat-namespace undefined symbols are weakened (`tools/weaken_fmod_bind.py`) and loaded by Godot at runtime (`tools/disable_dylib_path.py`).
4. **Sentry:** Disabled on mobile (`OS.HasFeature("mobile")`) since `sentry-native` is not bundled for iOS.
5. **External `sts2.pck` (BYOA — `sts2/Sts2PckLoader.m`):** On launch, the app prioritizes `Documents/sts2.pck` (passing `--main-pack` to Godot) and falls back to bundled `sts2.pck`. If missing, an in-app setup screen lets you drop `sts2.pck` in **Files → On My iPhone → Slay the Spire 2** or pick it via `UIDocumentPickerViewController`.

## Building via GitHub Actions

1. Ensure `sts2-frameworks.zip` and `spine-godot-ios.zip` (plus `sts2.pck.zip` if building with `bundle_pck=true`) match the hashes in `checksums.sha256`.
2. Go to **Actions → Build iOS IPA → Run workflow** (defaults: `bundle_id=com.example.sts2`, `bundle_pck=false` for a lightweight ~100–150 MB BYOA shell IPA, `upload_dsym=false`, `runner=macos-15-intel`; optionally switch `runner` to `macos-15` Apple Silicon, set `bundle_pck=true` to embed `sts2.pck`, or `upload_dsym=true` to attach crash-debugging dSYMs).
3. Download `sts2-unsigned.ipa` from the `ios-dev` prerelease, sign it with AltStore, Sideloadly, or `lc sign`, install on your iOS device, and provide `sts2.pck` via the iOS **Files** app or the in-app picker.
