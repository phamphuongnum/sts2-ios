# Third-Party Notices & Ownership Boundaries

This repository hosts an unofficial community iOS port harness and tooling layer for running **Slay the Spire 2** on iOS (arm64, iOS 14.0+). Please note the following copyright boundaries and third-party licenses.

## 1. Slay the Spire 2 (Mega Crit Games)

- **Owner:** Mega Crit Games, LLC. All rights reserved.
- **Scope:** All original *Slay the Spire 2* game logic, decompiled C# code under `src/`, game data, artwork, animations, audio banks, fonts, and localization belong exclusively to Mega Crit Games.
- **BYOA Policy (Bring Your Own Assets):** Default CI builds (`bundle_pck=false`) produce an unsigned shell IPA without `sts2.pck` game assets. Users must own a legitimate Steam copy of *Slay the Spire 2* and convert their own `SlayTheSpire2.pck` locally using `tools/byoa/build_ios_pck.py` (see [`docs/BYOA.md`](docs/BYOA.md)).
- This project is not affiliated with, endorsed by, or sponsored by Mega Crit Games.

## 2. Engines, Native SDKs & Middleware

| Component | Upstream / Owner | License / Terms | Notes |
|---|---|---|---|
| **Godot Engine 4.5.1** (`libgodot.a`, `GodotSharp`, `godot-cpp`) | Godot Engine contributors | MIT License | Engine runtime and C# bindings (`nuget_local/GodotSharp.4.5.1.nupkg`). |
| **.NET 9 Runtime & NativeAOT (`ilc`)** | .NET Foundation / Microsoft | MIT License | Compiles C# to arm64 `sts2.dylib`. |
| **MoltenVK** (`MoltenVK.xcframework`) | The Brenwill Workshop Ltd. / Khronos | Apache License 2.0 | Vulkan-over-Metal translation layer used by Godot's RenderingDevice backend on iOS. |
| **Spine Runtimes / `spine-godot` 4.2** | Esoteric Software LLC | Spine Runtimes License (proprietary / requires valid Spine license for commercial distribution) | Built from `EsotericSoftware/spine-runtimes` (`4.2`) with `patches/spine-no-gpu-readback.patch`. |
| **FMOD Studio / Core Engine** (`fmod.ios.template_release.framework`) | Firelight Technologies Pty Ltd | FMOD End User License Agreement (proprietary) | Audio middleware bundled as an iOS framework. |

## 3. Managed Libraries (`libs/`)

| Library | License | iOS Slim (`Sts2IosSlim=true`) |
|---|---|---|
| `SmartFormat` / `SmartFormat.ZString` | MIT License | Included |
| `System.IO.Hashing` | MIT License | Included |
| `Sentry` / `Sentry.Godot` | MIT License | Included in compile graph; runtime disabled on mobile |
| `Steamworks.NET` | MIT License | Included in compile graph; Null platform strategy used on mobile |
| `0Harmony` / `MonoMod.Backports` / `MonoMod.ILHelpers` | MIT License | Excluded when `Sts2IosSlim=true` |
| `Vortice.*` / `SharpGen.Runtime*` | MIT License | Excluded when `Sts2IosSlim=true` |
| `JetBrains.Annotations` | MIT License | Excluded when `Sts2IosSlim=true` |

## 4. Original Port Code

Original files authored for this iOS port (`port/`, `sts2/Sts2*.m`, `tools/`, `.github/workflows/`, `patches/`, `BUILD_MACOS.sh`, `SIGN_IOS.sh`) are licensed under the MIT License — see [`LICENSE`](LICENSE).
