<!-- Rendered by tools/refresh_release_notes.py after each CI build; do not edit generated values manually. -->

# Slay the Spire 2 · iOS (Unsigned)

| Item | Value |
|---|---|
| File | `sts2-unsigned.ipa` |
| Size | {{SIZE}} |
| SHA256 | `{{SHA256}}` |
| MD5 | `{{MD5}}` |
| Bundle ID | `app.scarlet3615.kumquat5811` |
| Min iOS | iOS 14.0+ (arm64 devices only) |
| Signing | **Unsigned** (sideload & sign with AltStore / Sideloadly / `lc sign`) |
| Game Version | 0.113.1 |
| Source commit | `{{COMMIT}}` |
| Build | GitHub Actions run `{{RUN}}` |
| Download | {{DOWNLOAD_URL}} |

## Bundle Contents

```
Payload/sts2.app/sts2                                    {{SIZE_STS2}}   Godot 4.5.1 Mono iOS runtime
Payload/sts2.app/Frameworks/sts2.dylib                  {{SIZE_DYLIB}}   .NET 9 NativeAOT game logic
Payload/sts2.app/Frameworks/libswift_Concurrency.dylib      7,741,808   Swift concurrency runtime
Payload/sts2.app/Frameworks/libspine_godot.ios.template_release.framework/
  libspine_godot.ios.template_release                       1,273,248   Spine 4.2 animations
Payload/sts2.app/Frameworks/fmod.ios.template_release.framework/
  fmod.ios.template_release                                 4,287,144   FMOD audio engine
Payload/sts2.app/sts2.pck                                {{SIZE_PCK}}   Base game assets
Payload/sts2.app/Watcher.pck                               18,610,100   Watcher character pack
Payload/sts2.app/RegentArt.pck                             34,585,560   Regent art pack
Payload/sts2.app/RegentFemArt.pck                          62,555,600   Regent alternate art pack
Payload/sts2.app/release_info.json                                167   Build metadata
```

## Notes
- All frameworks under `Frameworks/` must be signed together with `sts2.app`.
- **Touch controls:** Long-press (0.55s) = Right-click (card/relic details), two-finger tap = ESC / Back, tap & drag = Left-click / drag.
- **Saves:** Stored in the app's `Documents` folder. Re-signing without uninstalling preserves save data.
