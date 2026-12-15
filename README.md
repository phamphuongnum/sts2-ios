# Slay the Spire 2 · iOS Port

iOS (arm64, iOS 14.0+) port of **Slay the Spire 2** (`v0.113.1`), built on **Godot 4.5.1 Mono** and **.NET 9 NativeAOT**.

## Repository Structure

| Path | Description |
|---|---|
| `src/` | C# game source, iOS touch adapter (`TouchInputAdapter`), and NativeAOT entry point (`Main.cs`) |
| `tools/` | Build & patching utilities (`BfiPatch`, `TypeFlags`, `patch_pbxproj.py`, `weaken_fmod_bind.py`, `refresh_release_notes.py`) |
| `sts2.xcodeproj/` | Xcode project template configured for `arm64`, iOS 14.0+, landscape orientation, and embedded frameworks |
| `sts2/` | iOS app shell (`Info.plist`, entitlements, launch assets) |
| `.github/workflows/ios.yml` | GitHub Actions workflow (`macos-15`) that publishes `sts2-unsigned.ipa` |
| `INSTALL_IOS.md` | Installation, signing, and bundle structure guide |
| `docs/RELEASE_NOTES.md` | Release notes template populated by CI |

## Large Release Assets (Not Stored in Git)

The workflow fetches two large binary archives at build time:
- **`sts2.pck.zip`** (`v0.113.1-ios`): Exported from **Godot 4.5.1 .NET (Mono)** with the `dotnet` feature enabled (`*.tpsheet, *.atlas, *.skel, *.spine`, optionally `*.bank`).
- **`sts2-frameworks.zip`** (`v0.107.1-ios`): Contains `sts2.xcframework` (`libgodot.a` built with `module_mono_enabled=yes`) and `MoltenVK.xcframework`.

## Key Technical Notes

1. **.NET 9 NativeAOT (`sts2.dylib`):** `dotnet publish -r ios-arm64 -p:PublishAot=true` compiles C# into `sts2.dylib`, packaged as `sts2_aot.xcframework` and linked into `sts2.app/Frameworks/`.
2. **`beforefieldinit` Patch (`tools/BfiPatch`):** Restores `BeforeFieldInit` on 8 types listed in `bfi_types.txt` on the ILC input assembly (`.godot/mono/temp/obj/Release/ios-arm64/sts2.dll`) so `ModelDb.Init()` does not trigger premature static constructors (`Darv`, `BlitzRunModel`, etc.).
3. **FMOD & Spine:** `libspine_godot` and `fmod` are embedded as frameworks. FMOD's flat-namespace undefined symbols are weakened (`tools/weaken_fmod_bind.py`) and loaded by Godot at runtime (`tools/disable_dylib_path.py`).
4. **Sentry:** Disabled on mobile (`OS.HasFeature("mobile")`) since `sentry-native` is not bundled for iOS.

## Building via GitHub Actions

1. Ensure `sts2.pck.zip` (`v0.113.1-ios`) and `sts2-frameworks.zip` (`v0.107.1-ios`) are present in Releases (or referenced in `.github/workflows/ios.yml`).
2. Go to **Actions → Build iOS IPA → Run workflow**.
3. Download `sts2-unsigned.ipa`, sign it with AltStore, Sideloadly, or `lc sign`, and install on your iOS device.
