# Slay the Spire 2 · iOS Installation Guide

## Build Artifact

| Item | Value |
|---|---|
| File | `sts2-unsigned.ipa` |
| Size | 1,281,266,716 bytes (~1222 MiB) |
| SHA256 | `b800603333002ee811f990b4c100beef57572a715fbfab892265132ef6c4329c` |
| MD5 | `f4c0143da5a80df923aecdc877a5e6d5` |
| Bundle ID | `app.scarlet3615.kumquat5811` |
| Min iOS | iOS 14.0+ (arm64 devices only, no simulator) |
| Signing | **Unsigned** — must be signed before installing |
| Game Version | 0.113.1 |
| Source commit | `532f6ea1e0c6d50792cf41bd8efbf384e79a69d2` |
| Build | GitHub Actions run `49597420118` (macos-15) |
| Download | https://github.com/phamphuongnum/sts2-ios/releases/download/v0.113.1-ios-ipa/sts2-unsigned.ipa |

> Values above are automatically synced and verified by `tools/refresh_release_notes.py --verify INSTALL_IOS.md` on every CI build.

## Bundle Structure

```
Payload/sts2.app/sts2                                    61,473,048   Main binary (Godot 4.5.1 Mono)
Payload/sts2.app/Frameworks/sts2.dylib                  215,575,336   NativeAOT game logic
Payload/sts2.app/Frameworks/libswift_Concurrency.dylib    7,741,808   Swift concurrency runtime
Payload/sts2.app/Frameworks/libspine_godot.ios.template_release.framework/
  libspine_godot.ios.template_release                     1,273,248   Spine 4.2 GDExtension
Payload/sts2.app/Frameworks/fmod.ios.template_release.framework/
  fmod.ios.template_release                               4,287,144   FMOD GDExtension
Payload/sts2.app/sts2.pck                               1,482,432,656   Game resources
Payload/sts2.app/Watcher.pck                             18,610,100   Watcher content pack
Payload/sts2.app/RegentArt.pck                           34,585,560   Regent art pack
Payload/sts2.app/RegentFemArt.pck                        62,555,600   Regent alternate art pack
Payload/sts2.app/release_info.json                              173   Build metadata
Payload/sts2.app/Info.plist                                   1,646   App manifest
```

## Installation & Signing

The IPA is **unsigned**. All binaries in `Frameworks/` (`sts2.dylib`, `libspine_godot`, `fmod`) must be signed alongside `sts2.app`:

- **AltStore / SideStore / Sideloadly / `lc sign`:** Import `sts2-unsigned.ipa` directly; these tools automatically re-sign the app and embedded frameworks.
- **Manual `codesign` (macOS):**
  ```bash
  ./SIGN_IOS.sh "<Signing Identity>" sts2-unsigned.ipa
  ```

## Controls & Saves

- **Tap / Drag:** Left-click / card drag
- **Long-press (0.55s):** Right-click (card & relic details)
- **Two-finger tap:** ESC / Back
- **Saves:** Stored in the app's `Documents` directory. Refreshing or re-signing without uninstalling keeps your save data.

## Troubleshooting

- **Crash on launch (no logs):** Ensure `sts2.dylib` and all frameworks in `Frameworks/` were signed, and that `banks/desktop/*.bank` are present either inside `sts2.pck` or under `Payload/sts2.app/banks/desktop/`.
- **Logs:** If `debug/file_logging/enable_file_logging` is enabled in `sts2.pck`, logs are written to `Slay the Spire 2/logs/godot.log` in the iOS **Files** app.
