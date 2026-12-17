# Reproducibility Guide — Building All Native Binaries from Source

This document explains how to rebuild every native binary component used by the *Slay the Spire 2* iOS port so you do not have to trust third-party prebuilt archives. All downloaded CI archives are pinned by SHA-256 in [`checksums.sha256`](../checksums.sha256).

---

## Overview of Native Components

| Artifact | Origin | How to Rebuild |
|---|---|---|
| `sts2.xcframework` (`libgodot.a`) | Godot Engine `4.5.1-stable` (`module_mono_enabled=yes`) | Section 1 below |
| `MoltenVK.xcframework` | KhronosGroup/MoltenVK (matching Godot 4.5.1) | Section 1 below |
| `libspine_godot.ios.template_release.framework` | `EsotericSoftware/spine-runtimes` (`4.2`) + `godot-cpp` (`4.5`) + `patches/spine-no-gpu-readback.patch` | Section 2 / `.github/workflows/spine-ios.yml` |
| `fmod.ios.template_release.framework` | FMOD Godot GDExtension (iOS arm64) | Section 3 below |
| `sts2.dylib` (`sts2_aot.xcframework`) | This repo (`sts2.csproj` + `port/` + `src/`) via .NET 9 NativeAOT | Section 4 / `.github/workflows/ios.yml` |
| `sts2.pck` (BYOA) | User's legitimate Steam `SlayTheSpire2.pck` + `tools/byoa/build_ios_pck.py` | [`docs/BYOA.md`](BYOA.md) |

---

## 1. Rebuilding `sts2.xcframework` (`libgodot.a`) & `MoltenVK.xcframework`

**Prerequisites (macOS):** Xcode 15+ with iOS SDK, Python 3 + `scons>=4.0`, .NET 9 SDK, `vulkan-sdk` / MoltenVK for iOS.

```bash
# 1. Clone Godot 4.5.1-stable
git clone --depth 1 --branch 4.5.1-stable https://github.com/godotengine/godot.git
cd godot

# 2. Fetch or build MoltenVK.xcframework (Godot 4.5.1 ships a helper script)
./misc/scripts/install_vulkan_sdk_macos.sh
# Or build MoltenVK from https://github.com/KhronosGroup/MoltenVK targeting ios-arm64.

# 3. Compile iOS arm64 template_release static library with Mono/C# (.NET) support
scons -j"$(sysctl -n hw.logicalcpu)" \
  platform=ios \
  arch=arm64 \
  target=template_release \
  module_mono_enabled=yes \
  use_lto=no \
  ios_simulator=no

# 4. Package libgodot.ios.template_release.arm64.a into sts2.xcframework
xcodebuild -create-xcframework \
  -library bin/libgodot.ios.template_release.arm64.a \
  -output sts2.xcframework

# 5. Bundle sts2.xcframework + MoltenVK.xcframework into sts2-frameworks.zip
zip -qry sts2-frameworks.zip sts2.xcframework MoltenVK.xcframework
shasum -a 256 sts2-frameworks.zip
```

### Mirroring `sts2-frameworks.zip` to Your Own Repository

To remove the dependency on `HDZ123321/sts2-ios`:
1. Upload your verified `sts2-frameworks.zip` to a GitHub Release on your own repo (e.g. tag `v0.107.1-ios` or a new tag).
2. Update the SHA-256 entry for `sts2-frameworks.zip` in `checksums.sha256`.
3. In `.github/workflows/ios.yml`, set `FW_REPO: ${{ github.repository }}` (and `FW_TAG` if changed).

---

## 2. Rebuilding `spine-godot-ios.zip` (`libspine_godot`)

This repository already contains an automated macOS workflow: **`.github/workflows/spine-ios.yml`**.

It performs the following reproducible build:
1. Clones `EsotericSoftware/spine-runtimes` (branch `4.2`, matching game `.spskel` `4.2.03`) and `godotengine/godot-cpp` (branch `4.5`, matching Godot `4.5.1`).
2. Vendors `spine-cpp` into `spine-godot/spine_godot/`.
3. Applies [`patches/spine-no-gpu-readback.patch`](../patches/spine-no-gpu-readback.patch), which eliminates per-frame `RenderingDevice::buffer_get_data()` GPU stalls (~30–40 ms per mesh resize on iPhone).
4. Builds `scons platform=ios target=template_release arch=arm64`.
5. Verifies symbol `spine_godot_library_init`, required Spine classes (`SpineSprite`, `SpineMesh2D`, etc.), and packages `spine-godot-ios.zip`.

After rebuilding, update the `spine-godot-ios.zip` hash in `checksums.sha256`.

---

## 3. FMOD iOS Framework Post-Processing

FMOD Studio / Core binaries are proprietary (Firelight Technologies). When integrating `fmod.ios.template_release.framework` into the iOS bundle:
1. Ensure `Info.plist` uses a valid RFC-1034 `CFBundleIdentifier` with hyphens (no underscores): `${BUNDLE_ID}.framework.fmod-ios-template-release`.
2. After `xcodebuild archive`, run:
   - `python3 tools/disable_dylib_path.py "$APP/sts2" "$APP/sts2.new" fmod.ios.template_release "@rpath/fmod-disabled.framework/fmod-disabled"` (prevents dyld eager load so Godot loads FMOD at GDExtension init time).
   - `python3 tools/weaken_fmod_bind.py "$FMOD"` and `--check` (weakens flat-namespace undefined symbols so iOS dyld accepts the framework).

---

## 4. Rebuilding NativeAOT `sts2.dylib` & Xcode Archive

1. **BFI tools + NativeAOT (`Sts2IosSlim=true`):**
   ```bash
   dotnet build tools/BfiPatch/BfiPatch.csproj -c Release --nologo
   dotnet build tools/TypeFlags/TypeFlags.csproj -c Release --nologo
   dotnet build tools/BfiScan/BfiScan.csproj -c Release --nologo
   dotnet publish sts2.csproj \
     -c ExportRelease \
     -r ios-arm64 \
     -p:GodotTargetPlatform=ios \
     -p:Sts2IosSlim=true \
     -p:PublishAot=true \
     -p:StripSymbols=true \
     -o out-ios-arm64
   ```
   `sts2.csproj` automatically runs `ApplyBeforeFieldInitPatch` (`tools/BfiPatch`) on `.godot/mono/temp/obj/ExportRelease/ios-arm64/sts2.dll` before `IlcCompile`. Verify with `TypeFlags` (`bfi_types.txt`) and `BfiScan --fail-on-problems`.
   Setting `Sts2IosSlim=true` excludes 9 desktop-only DLLs (`0Harmony`, `Vortice.*`, `SharpGen.*`, `MonoMod.*`, `JetBrains.Annotations`) from the iOS AOT compile graph.
2. **Xcode project patching & archiving:**
   - Package `out-ios-arm64/sts2.dylib` into `sts2_aot.xcframework`.
   - Patch `sts2.xcodeproj/project.pbxproj` via `tools/patch_pbxproj.py` (pass `--no-pck` for BYOA shell IPA) and `tools/patch_app_sources.py` (adds Obj-C bridges `sts2/Sts2IosBridge.m` and `sts2/Sts2PckLoader.m`, zero Swift dependency).
   - Archive via `tools/archive_unsigned.sh "$BUNDLE_ID"` (or `./BUILD_MACOS.sh` for signed local builds).
   - Confirm `xcrun dyld_info -exports "$APP/sts2" | grep sts2_ios_thermal_state`.

---

## 5. Reference `project.godot`

See [`docs/project.godot.reference`](project.godot.reference) for the iOS-relevant Godot 4.5.1 settings (1680×1080 `canvas_items`/`expand`, `SensorLandscape`, `emulate_mouse_from_touch`, ASTC/ETC2 VRAM compression, MSAA disabled, `.NET` assembly name `sts2`).
