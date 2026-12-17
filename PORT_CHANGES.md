# iOS Port Changes — `fix/ios-ux-batch1`

Branch: `fix/ios-ux-batch1` (branched from `master` @ `596f85a`)  
Target: Slay the Spire 2 iOS port (`arm64`, iOS 14+, Godot 4.5.1 Mono + .NET 9 NativeAOT)

> **Runtime Verification Status:** This environment is Linux x86_64 with .NET 10 SDK (Roslyn `csc.dll`) and `GodotSharp.4.5.1.nupkg`, without macOS, Xcode, ILC `ios-arm64` workload, or a physical iPhone 12. All C# changes were compile-gated against `GodotSharp.4.5.1` + `libs/*.dll` with **0 errors**, and Godot engine behavior was verified against `godot@4.5.1-stable` C++/Obj-C++ source, but **all on-device iOS runtime behaviors are UNVERIFIED until tested on hardware**.

---

## Summary Per Work Item

### Item 0 — Restore Compilation on `master`
- **`NGame._Ready()`** (`src/MegaCrit.Sts2.Core.Nodes/NGame.cs`): Fixed invalid unbraced multi-statement lambda (`CS1002`) introduced in `0a11294`. Kept `PortGcPacer.Update(now)` commented out/disabled until device-tested (forced blocking Gen2 GCs + 64 MB `NoGCRegion` carry jetsam/hitch risk on 4 GB iPhones).
- **`PortShaderWarmup.RunWarmup()`** (`src/MegaCrit.Sts2.Core.Helpers/PortShaderWarmup.cs`): Removed duplicated `var nine = new NinePatchRect ...` block (`CS0128`).
- **`NGame.Quit()`** (`src/MegaCrit.Sts2.Core.Nodes/NGame.cs`): Removed the accidental copy-pasted iOS display-init one-liner (dead code inside `!ShouldForceFullscreen()`).
- **`NGame.ApplyDisplaySettings()`** (checked, kept): Verified the iOS display block there is needed — it forces `AspectRatioSetting.Auto` (preserving `Expand`), disables 2D/3D MSAA, and keeps `1680x960` content scale whenever graphics settings are initialized or changed.

### Item 1 — Bug A: Landscape Orientation Lock
- **`NGame._Ready()`** (`src/MegaCrit.Sts2.Core.Nodes/NGame.cs`): Added `DisplayServer.ScreenSetOrientation(DisplayServer.ScreenOrientation.SensorLandscape)` at iOS startup. `sts2/sts2-Info.plist` was not modified.
- **Engine verification (`godot@4.5.1-stable`):**
  - `drivers/apple_embedded/display_server_apple_embedded.mm:660-674`: `screen_set_orientation` updates `screen_orientation` and triggers `[GDTAppDelegateService.viewController setNeedsUpdateOfSupportedInterfaceOrientations]` (iOS 16+) or `[UIViewController attemptRotationToDeviceOrientation]` (iOS 14–15).
  - `drivers/apple_embedded/view_controller.mm:239-280`: `SCREEN_LANDSCAPE` (fixed `"landscape"` in `project.godot`) returns `shouldAutorotate = NO` and `UIInterfaceOrientationMaskLandscapeLeft` on iPhone (explaining Bug A). Switching to `SCREEN_SENSOR_LANDSCAPE` sets `shouldAutorotate = YES` and `UIInterfaceOrientationMaskLandscape` (both Left and Right).
  - **Confidence:** High (~95%) statically; **UNVERIFIED** on physical device (assumes HDZ's `libgodot.a` did not patch out `screen_set_orientation`).

### Item 2 — Bug B: First-Use Shader / VFX Hitch
- Confirmed `PortShaderWarmup.Start(GetTree())` is reached on iOS at `NGame.cs:1030` (in `LaunchMainMenu`, after `await LoadMainMenu()`).
- **Fixed empty-string `ResourcePath` collision in `PortShaderWarmup.TryAdd()`** (`src/MegaCrit.Sts2.Core.Helpers/PortShaderWarmup.cs`): Godot returns `""` (not `null`) for embedded sub-resource shaders/materials inside `.tscn`, so `??` previously collapsed all inline VFX shaders onto key `""` and skipped warming all but the first. Switched both lines (`ShaderMaterial` and generic `Material`) to `string.IsNullOrEmpty(...)`, bumped `WarmupVersion` from `8` to `9` (ensuring existing installs re-run warmup), and added `Log.Info` logging the collected unique material count.
- **What `PortShaderWarmup` v9 covers:** `.tres`/`.gdshader`/`.material` in `res://shaders` and `res://materials`; `material`, `process_material`, and `surface_material_override/0` inside `res://scenes/vfx/*.tscn` (now including inline sub-resources); all `CanvasItemMaterial` `BlendModeEnum` × `LightModeEnum` pairs across `Sprite2D`, `Line2D`, `Polygon2D`, `NinePatchRect`; `GpuParticles2D` for `ParticleProcessMaterial` and `Shader.Mode.Particles`; rendered directly on `tree.Root` (matching main swapchain pixel format, unlike build `79f3252`'s offscreen `SubViewport`).
- **What it still does NOT cover:** `SpineSprite`/`SpineMesh2D` shaders/blend passes, combined `GpuParticles2D` with a custom `CanvasItem` draw `Material`, inline shaders located outside `res://scenes/vfx` (e.g. `res://scenes/cards`, `combat`, `creatures`, `ui`), and iOS OS/driver-update marker invalidation.

### Item 3 — Bug C: Safe Area (`PortSafeArea.cs`, Approach A)
- **Godot 4.5.1 iOS safe-area units proof** (`drivers/apple_embedded/display_server_apple_embedded.mm:479-489`):
  - `get_display_safe_area()` multiplies UIKit `view.safeAreaInsets` (points) by `screen_get_scale()` and subtracts from `screen_get_size()`. Thus `DisplayServer.GetDisplaySafeArea()` returns **physical screen pixels (including Retina scale)** with top-left origin `(0, 0)` in the oriented window space — identical to `DisplayServer.WindowGetSize()` and `Window.GetStretchTransform()`.
- **Godot 4.5.1 `GlobalCanvasTransform` safety proof** (`scene/main/viewport.cpp:1242-1246,1433-1466,1793-1818`, `scene/main/window.cpp:1190-1328,3016-3028`, `scene/main/canvas_item.cpp:1233-1237`):
  - `Window::get_final_transform() = window_transform * stretch_transform * global_canvas_transform`.
  - `_update_viewport_size()` never overwrites `global_canvas_transform`.
  - `_make_input_local()`, `Viewport::get_mouse_position()` (mobile emulated mouse fallback), `CanvasItem::get_global_mouse_position()`, and `Viewport::gui_find_control()` all invert `get_final_transform()`, keeping Control hit-testing, `NMouseCardPlay` (`GetVisibleRect().Size.Y * 0.75/0.95` vs `GetMousePosition()`), `NTargetingArrow`, and `NHoverTipSet` aligned 1:1 in logical canvas coordinates.
- **Implementation (`src/MegaCrit.Sts2.Core.Helpers/PortSafeArea.cs`):**
  - On iOS startup (`Attach`), sets `RenderingServer.SetDefaultClearColor(Colors.Black)`, logs startup metrics, connects `Window.SizeChanged`, and applies `GlobalCanvasTransform` (immediate + deferred).
  - Re-applies deferred after `NGame.ApplyDisplaySettings()`, and runs a lightweight 250 ms `Poll(nowMs)` checking `(GetDisplaySafeArea(), ScreenGetOrientation())` to handle 180° landscape rotations where pixel window dimensions don't change.
  - Logs `windowSize`, `visibleRect`, `safeArea`, `scale`, and `origin` at startup and on every `Apply()`.
  - **iPhone 12 landscape math check** (`2532×1170` px @ 3x, safe `(141, 0, 2250, 1107)` px, `visible = 2077×960`): `scale ≈ 0.8888`, `origin ≈ (115.7, 27.5)` → rendered canvas sits strictly inside `x ∈ [141, 2391]`, `y ∈ [33.5, 1073.5]` px (clears notch, corners, and 63 px home indicator).

### Item 3b — `TouchInputAdapter` Double-Localization Fix
- **`TouchInputAdapter.EmitRightClick()`** (`src/MegaCrit.Sts2.Core.Touch/TouchInputAdapter.cs`): Converted from `static` to instance method and replaced `Input.ParseInputEvent(mouseButton)` with `GetViewport()?.PushInput(mouseButton, true)` (verified in `GodotSharp.xml`: `Viewport.PushInput(InputEvent, bool)`), preventing Godot from transforming already-localized `InputEventScreenTouch` coordinates a second time. `EmitAction` was left unchanged (`Input.ParseInputEvent`).
- **Instantiation check:** **Nothing in C# (`src/`, `addons/`, `RiderTestRunner/`) instantiates `TouchInputAdapter`.** It is only declared with `[ScriptPath("res://src/Core/Touch/TouchInputAdapter.cs")]`, so it executes only if the external `sts2.pck` registers it as an autoload (not verified offline; no new autoload/instantiation was added per instructions).

### Item 4 — Bug D: Hand Layout Lift + Sticky Card Preview
- **4a — Clean Hand Lift:**
  - Removed the cumulative `-56f` `NPlayerHand` offset hack and per-node `GetType().Name` reflection lookup from `PortParticleTuner.OnNodeAdded()` (`src/MegaCrit.Sts2.Core.Helpers/PortParticleTuner.cs`), keeping `TuneCpu` and `TuneGpu` intact.
  - Added `PortCardPreview.IosHandLift = -52f` (documented as a first guess to tune on device) and applied `PortCardPreview.HandPositionOffset` cleanly in `HandPosHelper.GetPosition()` (`src/MegaCrit.Sts2.Core.Helpers/HandPosHelper.cs`), lifting all resting hand cards uniformly on iOS while keeping desktop unchanged.
- **4b — Sticky Card Preview (`src/MegaCrit.Sts2.Core.Helpers/PortCardPreview.cs`):**
  - **Activation guard (`IsActive`):** iOS only, `Mode.Play`, `!InCardPlay`, `!PeekButton.IsPeeking`, `CombatManager.Instance.IsInProgress`, `!IsUsingDirectionalNavigation`, `!NTargetManager.IsInSelection`, `!NMapScreen.IsOpen`, `NOverlayStack.ScreenCount == 0`, `NModalContainer.OpenModal == null`.
  - **State Machine:**
    - `Idle` → **Tap down on card `H`** (`NHandCardHolder.OnMousePressed`): suppresses immediate `HolderMouseClicked`, records press start pos & `alreadyPreviewed = (_previewedHolder == H)`, focuses `H` if needed, sets `_previewedHolder = H`.
    - `Pressing` → **Upward drag `dy >= 28f`** (`NGame._Input` first statement → `PortCardPreview.OnInput` on `InputEventMouseMotion`): clears sticky state and immediately calls `hand.PortStartCardPlay(H, viaClick: false)` (normal drag-to-play).
    - `Pressing (new card)` → **Finger lift** (`InputEventMouseButton(Left, Released)`): keeps `_previewedHolder = H`; `NHandCardHolder.OnUnfocus()` checks `PortCardPreview.ShouldBlockUnfocus(this)` and blocks touch-exit unfocus so `H` stays raised, scale `1`, angle `0`, with hover tips visible.
    - `StickyPreview(H)` → **Tap down on card `B != H`**: `NPlayerHand.OnHolderFocused(B)` clears & unfocuses `H` *before* assigning `FocusedHolder = B`, then `B` becomes the new sticky preview.
    - `StickyPreview(H)` → **Tap #2 (short tap) on `H`**: clears sticky state without 1-frame visual drop, schedules deferred `hand.PortStartCardPlay(H, viaClick: true)` (`startedViaShortcut: true` → `TargetMode.ClickMouseToTarget`). If `PortStartCardPlay` returns `false`, unfocuses `H`.
    - `StickyPreview(H)` → **Tap anywhere outside hand cards (battlefield, End Turn, Map, Settings, Relics, Enemies)**: `NGame._Input` on `Left Pressed` sets `_pendingDismiss = true` and queues `CallDeferred(FlushPendingDismiss)`; if no hand card's `OnMousePressed` cleared `_pendingDismiss`, `FlushPendingDismiss` clears and unfocuses `H` at the end of the same frame (exact Godot GUI hit-testing, no rotated-AABB guesswork).
    - **Lifecycle clears:** `StartCardPlay`, `CancelAllCardPlay` (covers `OnCombatEnded` and `SelectCards`), `AnimDisable` (End Turn / enemy turn), `RemoveCardHolder`, `NHandCardHolder._ExitTree`/`Clear`, `NPlayerHand._ExitTree`, and `NPlayerHand.RefreshLayout` (`Revalidate` checks `IsInstanceValid`, `IsInsideTree`, `ActiveHolders` membership, and `IsActive`).
  - **Explicit analysis of `NMouseCardPlay.IsCardInCancelZone()` on Tap #2:**
    - Checked `src/MegaCrit.Sts2.Core.Nodes.Combat/NMouseCardPlay.cs:150,190,213-216,451-459`:
      - `_hasLeftCardCancelZoneOnce` initializes to `false` (`:150`).
      - `CancelZoneThreshold` is `_viewport.GetVisibleRect().Size.Y * 0.95f` (`:190`).
      - `IsCardInCancelZone()` executes `_hasLeftCardCancelZoneOnce |= (_viewport.GetMousePosition().Y <= CancelZoneThreshold); return _viewport.GetMousePosition().Y > CancelZoneThreshold && _hasLeftCardCancelZoneOnce;`.
    - **Conclusion:** A second tap on a card whose pointer Y is `> 0.95 * visibleHeight` does **NOT** immediately cancel via `IsCardInCancelZone()` because `_hasLeftCardCancelZoneOnce` starts `false` and only becomes `true` after the pointer moves `<= 0.95 * visibleHeight`. Furthermore, because `PortStartCardPlay(holder, true)` is invoked via `CallDeferred` *after* tap #2's `MouseReleased` event has already propagated, `NMouseCardPlay.cs:215`'s release-cancel (`if (OS.HasFeature("mobile") && !IsCardInPlayZone()) CancelPlayCard()`) does **not** see tap #2's release either. No `NMouseCardPlay.cs` hook was needed.

### Item 5 — Crash Fix: Daily Run `LeaderboardManager` NRE
- **`NGame.GameStartup()`** (`src/MegaCrit.Sts2.Core.Nodes/NGame.cs`): Removed `if (!Godot.OS.HasFeature("mobile"))` from `LeaderboardManager.Initialize()`, while keeping `SteamStatsManager.Initialize()` skipped on mobile.
- **Verification:** `LeaderboardManager.Initialize()` (`src/MegaCrit.Sts2.Core.Leaderboard/LeaderboardManager.cs:26-36`) binds `NullLeaderboardStrategy` when `!SteamInitializer.Initialized`. `NullLeaderboardStrategy` (`src/MegaCrit.Sts2.Core.Platform.Null/NullLeaderboardStrategy.cs`) has zero Steamworks references and uses only `GodotFileIo` + source-generated `JsonSerializationUtility` (`leaderboards.save`).

### Item 6 — CI Safety: Rolling Prerelease IPA Target
- **`.github/workflows/ios.yml`:** Added `IPA_RELEASE_TAG: ios-dev` in `env:`. Kept `PCK_TAG: v0.113.1-ios` strictly for downloading `sts2.pck.zip`. Updated only the final release publish lines to create (`--prerelease`) or edit `ios-dev` with `GITHUB_SHA` and `GITHUB_RUN_NUMBER` in the release notes and upload `sts2-unsigned.ipa` with `--clobber` to `ios-dev`. Nothing else in the workflow was changed.

---

## Files & Functions Touched

| File | Functions / Sections Touched |
|---|---|
| `src/MegaCrit.Sts2.Core.Nodes/NGame.cs` | `_Ready`, `GameStartup`, `ApplyDisplaySettings`, `Quit`, `_Input` |
| `src/MegaCrit.Sts2.Core.Helpers/PortShaderWarmup.cs` | `WarmupVersion`, `RunWarmup`, `TryAdd` |
| `src/MegaCrit.Sts2.Core.Helpers/PortSafeArea.cs` *(NEW)* | `Attach`, `Apply`, `Poll`, `SafeAreaPixels`, `SafeWindowSize` |
| `src/MegaCrit.Sts2.Core.Touch/TouchInputAdapter.cs` | `EmitRightClick` |
| `src/MegaCrit.Sts2.Core.Helpers/PortParticleTuner.cs` | `OnNodeAdded` |
| `src/MegaCrit.Sts2.Core.Helpers/HandPosHelper.cs` | `GetPosition` |
| `src/MegaCrit.Sts2.Core.Helpers/PortCardPreview.cs` *(NEW)* | `IosHandLift`, `HandPositionOffset`, `IsActive`, `OnHolderFocused`, `ShouldBlockUnfocus`, `TryHandleMousePressed`, `OnInput`, `FlushPendingDismiss`, `OnHolderRemoved`, `Revalidate`, `Clear` |
| `src/MegaCrit.Sts2.Core.Nodes.Cards.Holders/NHandCardHolder.cs` | `_ExitTree`, `Clear`, `OnUnfocus`, `OnMousePressed` |
| `src/MegaCrit.Sts2.Core.Nodes.Combat/NPlayerHand.cs` | `_ExitTree`, `RemoveCardHolder`, `OnHolderFocused`, `CancelAllCardPlay`, `RefreshLayout`, `PortStartCardPlay`, `StartCardPlay`, `AnimDisable` |
| `.github/workflows/ios.yml` | `env.IPA_RELEASE_TAG`, `Package IPA (fast store) & Publish to Release` |

---

## Assumptions & UNVERIFIED Runtime Items

- **Assumptions:**
  1. HDZ123321's patched `libgodot.a` retains upstream Godot 4.5.1 behavior for `DisplayServerAppleEmbedded::screen_set_orientation`, `get_display_safe_area`, and `Window::get_final_transform` / `Viewport::_make_input_local`.
  2. `sts2.pck` sets `emulate_mouse_from_touch = true` (already confirmed by owner's description of hold-to-hover working on build `79f3252`).
  3. On non-targeted cards (`Defend`, `Whirlwind`), tap #2 enters STS2's existing click-to-play state (`MultiCreatureTargeting(ClickMouseToTarget)`), where a follow-up tap in the play zone confirms play (while dragging upward plays in one gesture).
- **UNVERIFIED at runtime (must be verified on physical iPhone 12):**
  1. Rotation between `LandscapeLeft` and `LandscapeRight` after launch.
  2. `PortShaderWarmup` v9 warmup duration, logged unique material count, and reduction of first-use card VFX hitches.
  3. `PortSafeArea` logged metrics (`windowSize`, `visibleRect`, `safeArea`, `scale`, `origin`), visual alignment inside notch/corners/home-indicator, and 1:1 finger-to-button hit accuracy.
  4. `TouchInputAdapter` long-press right-click landing on the touched card/relic (and whether `sts2.pck` autoloads `TouchInputAdapter`).
  5. `PortCardPreview.IosHandLift = -52f` visual ergonomics and full sticky-preview / tap-to-play / drag-to-play feel.
  6. Daily Run screen opening and displaying/saving without NRE.
  7. NativeAOT ILC compilation & Xcode archiving on macOS (`ios-arm64`) and CI upload to the `ios-dev` prerelease.

---

## Manual Test Checklist — iPhone 12 (Landscape)

1. **Orientation (Bug A):** Launch app in landscape, rotate 180° (`LandscapeLeft` ↔ `LandscapeRight`) multiple times during Main Menu and Combat; verify screen flips smoothly both ways and `PortSafeArea` logs updated orientation without clipping.
2. **Safe Area & Hit Accuracy (Bug C):** Check `godot.log` for `[PortSafeArea] Startup attach` and `[PortSafeArea] Apply` lines; verify top-bar buttons (Settings, Map, Deck, Relics), Back/Confirm buttons, End Turn, Draw/Discard piles, and Energy orb clear the notch, rounded corners, and home indicator in both landscape directions, and every tap lands exactly on the control under the finger.
3. **Shader Warmup (Bug B):** Check `godot.log` for `[PortShaderWarmup] Collected N unique materials (v9)` and `Done`; play several never-seen cards with distinct VFX (strikes, blocks, AoE, powers, status effects) and compare first-use smoothness vs build `79f3252`.
4. **Hand Lift & Sticky Card Preview (Bug D):**
   - Verify resting hand cards (1-card, 5-card, 10-card hands) sit clearly above the home indicator with readable titles/costs/art (note if `IosHandLift = -52f` needs tuning).
   - **Tap #1** on a card: card raises to full size, scale 1, angle 0, hover tips appear, and **stays** raised after lifting finger.
   - **Tap another card:** previous card drops cleanly and hover tips switch to the new card.
   - **Tap empty battlefield:** preview clears and card drops back into hand.
   - **Tap #2 on previewed single-target card (e.g. Strike):** targeting arrow appears; tap an enemy to play it; repeat and tap bottom/background to cancel cleanly.
   - **Tap #2 on previewed non-targeted card (e.g. Defend):** card enters click-to-play; tap battlefield to play (or tap bottom to cancel).
   - **Drag upward** on either an unpreviewed OR previewed card: immediate smooth drag-to-play without needing a second tap.
   - **End Turn** while a card is previewed: preview clears immediately with no stuck card or hover tip.
   - **Card selection in hand** (e.g. Armaments / True Grit / Survivor): selection works normally without sticky preview interfering.
   - **Long-press (0.55s)** on a card/relic (if `TouchInputAdapter` autoload is active in `sts2.pck`): inspect panel opens for the exact card/relic under the finger.
5. **Daily Run Crash Fix (Item 5):** Open Daily Run from Main Menu; verify it opens with zero crash / NRE.
6. **Mid-Combat Overlays:** While a card is previewed in combat, open and close **Map** and **Settings**; verify preview clears cleanly on open and gameplay/layout resume cleanly on close.
