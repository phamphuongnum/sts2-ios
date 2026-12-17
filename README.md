# Slay the Spire 2 · iOS Port

iOS (arm64, iOS 14.0+) port of **Slay the Spire 2** (`v0.111.1`), built on **Godot 4.5.1 Mono** and **.NET 9 NativeAOT**.

## Repository Structure

| Path | Description |
|---|---|
| `src/` | C# game source (minimal `// [PORT]` hooks), iOS touch adapter (`TouchInputAdapter`), and NativeAOT entry point (`Main.cs`) |
| `port/` | Standalone iOS port helpers (`PortPlatform`, `PortSafeArea`, `PortCardPreview`, `PortTouchScroll`, `PortShaderWarmup`, `PortFrameGovernor`, `PortFpsOverlay`, `PortMemoryPressure`, `PortParticleTuner`, `PortHitchProfiler`) |
| `tools/` | Build, patching & BYOA utilities (`BfiPatch`, `BfiScan`, `TypeFlags`, `check_port_hooks.py`, `patch_pbxproj.py`, `patch_app_sources.py`, `weaken_fmod_bind.py`, `refresh_release_notes.py`, `tools/byoa/`, `tools/texdump/`) |
| `sts2.xcodeproj/` | Xcode project template configured for `arm64`, iOS 14.0+, landscape orientation, and embedded frameworks |
| `sts2/` | iOS app shell (`Info.plist`, entitlements, launch assets, Obj-C bridges `Sts2IosBridge.m` & `Sts2PckLoader.m`) |
| `checksums.sha256` | Pinned SHA-256 checksums for binary archives downloaded during CI builds |
| `.github/workflows/ios.yml` | GitHub Actions workflow (`macos-15-intel` default; optional `macos-15` Apple Silicon via `runner` input) that builds & publishes `sts2-unsigned.ipa` to the rolling `ios-dev` prerelease |
| `.github/workflows/ci-check.yml` | Linux CI gate (`ubuntu-latest`) for C# compilation (default + `Sts2IosSlim=true`), `TypeFlags`/`BfiScan`, `check_port_hooks.py`, `tools/byoa` roundtrip tests, and script/YAML/plist/BOM lints |
| `CHANGELOG.md` | Full summary of iOS port improvements, fixes, and verified device behavior |
| `INSTALL_IOS.md` | Installation, signing, and bundle structure guide |
| `docs/BYOA.md` | Step-by-step guide to convert your legitimate Steam `SlayTheSpire2.pck` to iOS `sts2.pck` |
| `docs/REPRODUCIBILITY.md` | From-source rebuild guide for `libgodot.a`, MoltenVK, `spine-godot`, FMOD, and NativeAOT (plus `docs/project.godot.reference`) |
| `docs/RELEASE_NOTES.md` | Release notes template populated by CI |
| `LICENSE` / `THIRD_PARTY_NOTICES.md` | MIT license (port code & tooling only) and third-party copyright boundaries |

## Large Release Assets (Not Stored in Git)

The workflow fetches binary archives at build time and verifies each against `checksums.sha256`:
- **`sts2.pck` (BYOA — recommended):** Default CI builds (`bundle_pck=false`) omit `sts2.pck`; convert your own Steam `SlayTheSpire2.pck` locally with `python3 tools/byoa/build_ios_pck.py` (see [`docs/BYOA.md`](docs/BYOA.md)). When `bundle_pck=true`, CI fetches `sts2.pck.zip` from `PCK_TAG=v0.113.1-ios` until a dedicated `v0.111.1` `.pck` release asset is uploaded.
- **`sts2-frameworks.zip`** (`v0.107.1-ios`): Contains `sts2.xcframework` (`libgodot.a` built with `module_mono_enabled=yes`) and `MoltenVK.xcframework`. Currently fetched from `HDZ123321/sts2-ios` (pinned by SHA-256 in `checksums.sha256`); see [`docs/REPRODUCIBILITY.md`](docs/REPRODUCIBILITY.md) to rebuild from Godot 4.5.1 source or mirror to your own Releases.
- **`spine-godot-ios.zip`** (`spine-godot-ios`): Patched Spine 4.2 GDExtension without GPU readback (reproducible via `.github/workflows/spine-ios.yml`).

## Key Technical Notes

1. **.NET 9 NativeAOT (`sts2.dylib`, `Sts2IosSlim=true`):** `dotnet publish -c ExportRelease -r ios-arm64 -p:GodotTargetPlatform=ios -p:Sts2IosSlim=true -p:PublishAot=true -p:StripSymbols=true` excludes 9 desktop-only DLLs (`0Harmony`, `Vortice.*`, `SharpGen.*`, `MonoMod.*`, `JetBrains.Annotations`) and compiles C# into `sts2.dylib`, packaged as `sts2_aot.xcframework` and linked into `sts2.app/Frameworks/` (set `upload_dsym=true` when dispatching the workflow to upload dSYMs as a separate CI artifact).
2. **`beforefieldinit` Patch (`tools/BfiPatch`, `tools/TypeFlags`, `tools/BfiScan`):** Restores `BeforeFieldInit` on the 7 types listed in `bfi_types.txt` on the ILC input assembly (`.godot/mono/temp/obj/ExportRelease/ios-arm64/sts2.dll`) so `ModelDb.Init()` does not trigger premature static constructors (`Darv`, `JungleMazeAdventure`, etc.). Verified in CI by `TypeFlags` and `BfiScan --fail-on-problems`.
3. **Display, Safe Area & Touch UX:** Logical resolution is `1680×1080` (`SensorLandscape` supporting both landscape orientations). `PortSafeArea` applies HUD-only safe insets (keeping full-screen backgrounds, popups, and transitions free of black borders); `PortCardPreview` lifts hand layout and adds sticky touch card preview; `PortTouchScroll` enables drag scrolling on Timeline and Credits; `NullPlatformUtilStrategy` wires iOS virtual keyboard input.
4. **60 FPS, Thermal Governor & Real-VFX Shader Warmup (`PortShaderWarmup` v12):** `PortFrameGovernor` maintains 60 fps by default and steps down only under real iOS thermal pressure (`Serious` → 45 fps, `Critical` → 30 fps via `sts2_ios_thermal_state`). `PortShaderWarmup` v12 performs a one-time resumable pure-visual `SceneState` warmup (`Documents/warmed_scenes_v2.txt`) with instanced sub-scene property overrides, full 64-bit `ParticleProcessMaterial` keying, 2-frame `GPUParticles2D` rendering, a Main Menu progress overlay with Pause, and dark-transition pre-warming (`LoadRunAssets`, `LoadRoomCombatAssets`, `LoadRoomRestSite`).
5. **External `sts2.pck` (BYOA — `sts2/Sts2PckLoader.m`):** On launch, the app prioritizes `Documents/sts2.pck` (passing `--main-pack` to Godot) and falls back to bundled `sts2.pck`. If missing, an in-app setup screen lets you drop `sts2.pck` in **Files → On My iPhone → Slay the Spire 2** or pick it via `UIDocumentPickerViewController`.
6. **FMOD, Spine & Pure Obj-C Bridge (`sts2/Sts2IosBridge.m`):** `libspine_godot` and `fmod` are embedded as frameworks (FMOD flat-namespace symbols weakened by `tools/weaken_fmod_bind.py`). Live Activities / Swift bridge are removed (saving `libswift_Concurrency.dylib`); `Sts2IosBridge.m` exports `sts2_ios_thermal_state`, restores `AVAudioSession` after interruptions, defers home indicator on `GDTViewController` only, and excludes caches/logs from iCloud Backup.
7. **Opt-in Diagnostics (0 overhead when disabled):** Create an empty marker file in **Files → On My iPhone → Slay the Spire 2** (`user://`) to enable optional diagnostic tools:
   - `enable_hitch_log.txt` — enables `PortHitchProfiler` (`Documents/hitch_log.txt`)
   - `enable_devconsole.txt` — enables `NDevConsole`
   - `enable_audioprobe.txt` — enables `AudioExtensionProbe`

## Building via GitHub Actions

1. Ensure `sts2-frameworks.zip` and `spine-godot-ios.zip` (plus `sts2.pck.zip` if building with `bundle_pck=true`) match the hashes in `checksums.sha256`.
2. Go to **Actions → Build iOS IPA → Run workflow** (defaults: `bundle_id=com.example.sts2`, `bundle_pck=false` for a lightweight ~100–150 MB BYOA shell IPA, `upload_dsym=false`, `runner=macos-15-intel`; optionally switch `runner` to `macos-15` Apple Silicon, set `bundle_pck=true` to embed `sts2.pck`, or `upload_dsym=true` to attach crash-debugging dSYMs).
3. Download `sts2-unsigned.ipa` from the `ios-dev` prerelease, sign it with AltStore, Sideloadly, or `lc sign`, install on your iOS device, and provide `sts2.pck` generated via [`docs/BYOA.md`](docs/BYOA.md).

## License & Copyright

Original port code and tooling are MIT-licensed — see [`LICENSE`](LICENSE) and [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md). *Slay the Spire 2* is © Mega Crit Games.
