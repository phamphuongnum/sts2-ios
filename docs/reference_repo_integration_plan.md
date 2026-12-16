# Reference repo integration plan

Companion to `reference_repo_feature_audit.md`. Nothing here is
implemented yet; this is the checkpoint document. Order is P0 → P3,
each group separately reviewable. No push/tag/release; local work
only. iOS build PASS requires macOS/Xcode (GitHub Actions or a Mac);
this environment can do static analysis and Python tests only.

## P0 — stability and build trust

1. **Verify/fix HEAD compile break** (`NGame._Ready` lambda).
   Files: `src/MegaCrit.Sts2.Core.Nodes/NGame.cs`.
   Test: `dotnet build sts2.csproj -c Release` on Windows/macOS;
   then NativeAOT publish in CI. Also check `Enum.GetValues<T>()`
   AOT warnings in `PortShaderWarmup`.
   Done when: managed build + CI publish pass.
2. **Version metadata consistency.** Single source for game version;
   `release_info.json` must say v0.113.1. Decide explicitly whether
   frameworks from v0.107.1-ios remain (document why) — do not change
   framework version silently.
   Files: `.github/workflows/ios.yml`, README, INSTALL_IOS.md.
3. **Checksum verification for CI downloads** (`sts2.pck.zip`,
   `sts2-frameworks.zip`, Spine zip). Expected hashes recorded in
   repo only after verifying the actual release assets; until then
   the step reports UNVERIFIED rather than PASS. Prefer moving
   frameworks into the owner's repo/releases to remove the
   third-party-repo dependency.
   Files: `.github/workflows/ios.yml`, new `tools/verify_download.py`
   + tests.
4. **Workflow hardening.** Pin actions by commit SHA,
   `persist-credentials: false` on checkout, concurrency guard,
   disk-space step, split `contents: write` to the upload step/job
   if feasible, stop `--clobber` overwriting the PCK release tag
   (separate IPA tag), fix Spine-replacement nesting, decide
   Dynamic Island extension fate (ship it or remove wiring).
5. **IPA validation step.** Python checker: expected payload
   (executable arch arm64, `sts2.pck`, Watcher/Regent packs,
   frameworks present, no PlugIns surprise), `release_info.json`
   version matches, bundle id as requested.
   Files: `tools/validate_ipa.py` + tests, workflow step.

## P1 — data safety, settings, diagnostics, tests

6. **Python unit tests** for existing tools first (patch scripts,
   weaken_fmod_bind, validate_ipa, verify_download) using fixtures;
   run in CI before the build. Mirrors reference test discipline
   without touching game code.
7. **Save backup/export/import (adapted).** Timestamped backups with
   manifest + hash, safety backup before any restore/import, zip
   validation (entry/size limits, extension allowlist, traversal and
   duplicate checks) modelled on reference `SaveBackupStore` /
   `SaveArchive`, rewritten for target save layout. Never overwrite
   current saves without a safety backup. Needs a minimal UI entry
   (in-game settings) or Files-app-visible folder design — decide at
   checkpoint.
8. **Graphics settings.** Wire or replace dead
   `MobileGraphicsProfile`/`MobileDevice`; render-resolution choices
   (Full / 5⁄6 / 2⁄3) and battery presets on top of existing
   `PortFrameGovernor`; remove hardcoded 1680×960/60 as the only
   behaviour. Governor remains the single owner of the FPS cap.
9. **Diagnostics.** Preserve last-launch log, share-sheet export,
   session stats (memory/GC/thermal), redaction of tokens/URLs.
   Startup failure surface at minimum via preserved log.

## P2 — polish

10. Haptics shim + setting.
11. Safe-area/Dynamic Island layout review using reference math
    patterns (not GameHost code).
12. Particle pre-simulation cap comparison vs `PortParticleTuner`;
    adopt ladder only if missing.
13. Shader-warmup inventory derived from pack contents instead of
    hand-maintained list.
14. PCK-only asset-mod import with pack-content validation
    (refuse engine files), reusing Regent pack mounting path.
15. Handler-level network allowlist; document that below-HttpClient
    enforcement is Mono-specific and not replicated.
16. Scene-lifecycle shim when moving to iOS 27 SDK/Xcode.

## P3 — deferred

- Launcher UI, AltStore source, Steam sign-in/cloud/workshop
  (needs NativeAOT SteamKit2 spike), multi-version management.

## Rejected

Mono interpreter, Harmony code mods, woven mods, on-device game
preparation, GameHost patches. Incompatible with NativeAOT by
construction.

## Test plan per group

- Python: `python -m unittest` for tools; YAML parse check.
- C#: managed build on Windows; NativeAOT publish only in CI/macOS.
- Device: touch (drag, long-press, two-finger), FPS governor
  idle/thermal, save backup/restore round-trip, log export,
  FMOD audio, Spine rendering, Dynamic Island if shipped.
- Regression: existing CI gate `bfi+cctor >= 2300`,
  `weaken_fmod_bind --check`, IPA validation.

## Checkpoint decisions needed

1. Approve P0 scope as first implementation batch?
2. Save UI: in-game settings entry vs Files-visible folder only?
3. Frameworks: keep downloading from `HDZ123321/sts2-ios` with
   checksum, or move assets under owner's releases?
4. Dynamic Island extension: ship or remove?
5. Watcher.pck: find/restore mount code or stop shipping it?
