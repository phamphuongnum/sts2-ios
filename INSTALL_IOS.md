# Slay the Spire 2 · iOS Installation Guide

## Build Artifact

| Item | Value |
|---|---|
| File | `sts2-unsigned.ipa` |
| Size | 145,452,229 bytes (~139 MiB) |
| SHA256 | `1c63ad699ddc6f76a40168cca5cdd898ba1afffba0b719a3d3f310c01e325e5b` |
| MD5 | `6d0da42ce681121c89eafd5a01d475e4` |
| Bundle ID | `com.example.sts2` |
| Min iOS | iOS 14.0+ (arm64 devices only, no simulator) |
| Signing | **Unsigned** — must be signed before installing |
| Game Version | 0.111.1 |
| Source commit | `ab4bbac436a3cb8a6d5a181ad21da35cc54225ef` |
| Build | GitHub Actions run `50199930598` (macos-15-intel) |
| Download | https://github.com/phamphuongnum/sts2-ios/releases/download/ios-dev/sts2-unsigned.ipa |

> Values above are synced with the latest verified rolling `ios-dev` artifact snapshot and tested by `tools/refresh_release_notes.py --verify` in CI. For exact live hashes of subsequent CI builds, check the `ios-dev` release page.

## Bundle Structure

```
Payload/sts2.app/sts2                                    61,547,544   Main binary (Godot 4.5.1 Mono)
Payload/sts2.app/Frameworks/sts2.dylib                  77,885,584   NativeAOT game logic
Payload/sts2.app/Frameworks/libspine_godot.ios.template_release.framework/
  libspine_godot.ios.template_release                   1,275,288   Spine 4.2 GDExtension
Payload/sts2.app/Frameworks/fmod.ios.template_release.framework/
  fmod.ios.template_release                               4,287,144   FMOD GDExtension
Payload/sts2.app/sts2.pck                                external (BYOA — Documents/sts2.pck)   Game resources
Payload/sts2.app/release_info.json                              167   Build metadata
Payload/sts2.app/Info.plist                                   1,707   App manifest
```

## Installation & Signing

The IPA is **unsigned**. All binaries in `Frameworks/` (`sts2.dylib`, `libspine_godot`, `fmod`) must be signed alongside `sts2.app`:

- **AltStore / SideStore / Sideloadly / `lc sign`:** Import `sts2-unsigned.ipa` directly; these tools automatically re-sign the app and embedded frameworks.
- **Manual `codesign` (macOS):**
  ```bash
  ./SIGN_IOS.sh "<Signing Identity>" sts2-unsigned.ipa
  ```

## Game Data (`sts2.pck` — BYOA)

Default CI builds produce a lightweight shell IPA (`bundle_pck=false`) without `sts2.pck` embedded:

1. Launch **Slay the Spire 2** once after installing/signing (or open the iOS **Files** app).
2. Copy your `sts2.pck` (magic header `GDPC`) into **On My iPhone → Slay the Spire 2** (`Documents/sts2.pck`), then tap **"Kiểm tra lại"** — or tap **"Chọn tệp sts2.pck..."** inside the app to import directly from Files / iCloud.
3. `Documents/sts2.pck` is automatically excluded from iCloud Backup (`NSURLIsExcludedFromBackupKey`) and persists across app updates/re-signing. If a bundled `sts2.pck` is present (`bundle_pck=true`), `Documents/sts2.pck` still takes priority.

## Controls & Saves

- **Tap / Drag:** Left-click / card drag
- **Long-press (0.55s):** Right-click (card & relic details)
- **Two-finger tap:** ESC / Back
- **Saves:** Stored in the app's `Documents` directory. Refreshing or re-signing without uninstalling keeps your save data.

## Troubleshooting

- **Crash on launch (no logs):** Ensure `sts2.dylib` and all frameworks in `Frameworks/` were signed, and that `banks/desktop/*.bank` are present either inside `sts2.pck` or under `Payload/sts2.app/banks/desktop/`.
- **Logs:** If `debug/file_logging/enable_file_logging` is enabled in `sts2.pck`, logs are written to `Slay the Spire 2/logs/godot.log` in the iOS **Files** app.
