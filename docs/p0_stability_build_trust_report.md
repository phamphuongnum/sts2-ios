# P0 stability & build trust report

Date: 2026-12-16. Scope: P0 only. No push/tag/release/artifact upload
was performed; work is local on branch `p0-stability` in a working
copy taken from the `master` ZIP (latest commit 2026-12-16 22:08 +07).
Baseline commit in the working copy: `86935be` (master ZIP + audit
docs). Environment: Linux, Python 3.12, no .NET SDK, no Xcode.

## Results by item

### P0.1 Compile verification — PARTIALLY DONE / BLOCKED (build)
- Confirmed by inspection: `GetTree().ProcessFrame += () => var now
  = …;` in `NGame._Ready` is invalid C# (expression lambda with a
  declaration body). `SceneTree.ProcessFrame` is a parameterless
  `Action` signal event; `PortGcPacer.Update(double)` and
  `PortFrameGovernor.Update(double)` accept the tick value;
  `PortParticleTuner.Attach` is idempotent (`_attached` guard).
- Fix: block lambda, logic unchanged
  (`src/MegaCrit.Sts2.Core.Nodes/NGame.cs`, one line).
- `PortShaderWarmup` v8 `Enum.GetValues<T>()`: left as-is; the
  pattern is used across the codebase and generic `Enum.GetValues<T>`
  is NativeAOT-supported, but trimming warnings can only be confirmed
  during publish. NOT TESTED.
- `dotnet build`: BLOCKED, no .NET SDK here. Verify on Windows with
  `dotnet build sts2.csproj -c Release`, then NativeAOT publish in CI.

### P0.2 Version metadata — DONE (metadata), UNVERIFIED (PCK contents)
- Evidence for game v0.113.1: README, INSTALL_IOS.md,
  `MARKETING_VERSION = 0.113.1` in project.pbxproj, PCK tag
  `v0.113.1-ios`. `GAME_VERSION` corrected `v0.111.1 → v0.113.1`, so
  `release_info.json` now records the packaged game version.
- New single source: `tools/build_manifest.json` (game version +
  evidence, per-component tag/asset/source, expected IPA contents).
  CI asserts workflow env matches the manifest.
- Frameworks stay at `v0.107.1-ios` (sts2.xcframework + MoltenVK from
  HDZ123321/sts2-ios); documented in the manifest as predating the
  game version, not bumped without device evidence.
- UNVERIFIED: actual version inside `sts2.pck` (asset not in repo);
  confirm by inspecting the release asset's `release_info`/pack.

### P0.3 Checksum verification — PARTIALLY DONE / UNVERIFIED (hashes)
- `tools/verify_download.py`: SHA-256, exit 0 PASS / 1 FAIL /
  2 UNVERIFIED, clear messages, no secrets printed. Unit-tested
  (match, mismatch, missing, unverified).
- No trusted published checksums exist for `sts2.pck.zip`,
  `sts2-frameworks.zip`, or `spine-godot-ios.zip`, so manifest hashes
  are `null` and CI prints a loud `::warning:: … UNVERIFIED` instead
  of failing on a fabricated hash. FAIL (recorded hash mismatch)
  stops the build before unzip.
- Bootstrap procedure (in manifest): verify each asset out-of-band
  once (known-good build/device), then record its SHA-256 in
  `tools/build_manifest.json`; from then on CI enforces it.

### P0.4 Workflow hardening — DONE (static), NOT TESTED (CI run)
- `ios.yml`: top-level `contents: read`; build job read-only;
  separate `publish` job is the only `contents: write` job;
  concurrency guard; checkout pinned by SHA with
  `persist-credentials: false`; upload-artifact pinned by SHA;
  disk-space check (>= 15 GB) and Python tool tests before build;
  downloads verified before unzip; Spine replacement moved out of
  the framework-download branch (runs even when frameworks exist),
  with a warning if the Spine zip cannot be downloaded.
- IPA now publishes to its own tag `v0.113.1-ios-ipa` instead of
  overwriting the PCK input release `v0.113.1-ios`;
  `INSTALL_IOS.md` download link updated.
- Dynamic Island decision: `patch_app_sources.py` compiles only the
  app-side bridge into the app; no widget extension target exists, so
  `PlugIns/` should not be produced. Packaging now logs and removes
  `PlugIns/Sts2Island*` explicitly if present (unsigned .appex
  breaks sideload signing), and `validate_ipa.py` FAILs on any
  plugin remaining in the final IPA. Shipping the widget is a
  separate feature decision, not P0.
- `spine-ios.yml`: checkout/upload-artifact SHA-pinned,
  `persist-credentials: false`, concurrency, disk check. Its job
  still holds `contents: write` because it publishes the Spine
  release in the same job; splitting it is optional follow-up.
- UNVERIFIED: `actions/setup-dotnet@v4` and
  `actions/download-artifact@v4` remain major-tag pinned (no trusted
  SHA available in this environment; do not fabricate). SCons
  `>=4.0` and spine-runtimes/godot-cpp floating branches unchanged.

### P0.5 IPA validation — DONE (tool + tests), NOT TESTED (real IPA)
- `tools/validate_ipa.py`: structure, required files non-empty,
  executable Mach-O arm64 slice, required frameworks, unexpected
  plugins, bundle id, MinimumOSVersion presence,
  `release_info.json` version vs manifest. Exit 0 PASS / 1 FAIL /
  2 UNVERIFIED (no manifest). Never deletes anything.
- Wired into `ios.yml` after packaging, before artifact upload.
- Tests: 11 unit tests total across both tools, all PASS locally
  (`python3 -m unittest discover -s tools/tests -v`): checksum
  match/mismatch/missing/unverified; IPA complete/missing file/
  wrong version/missing framework/unexpected plugin/bundle-id
  mismatch/no-manifest.
- YAML syntax: both workflows parse OK (PyYAML).
- NOT TESTED: validation against a real built IPA; framework binary
  arch inside .framework bundles (only presence checked); deployment
  target value correctness beyond presence.

## Files changed

- `src/MegaCrit.Sts2.Core.Nodes/NGame.cs` — lambda fix (P0.1).
- `tools/build_manifest.json` — new, version/component source (P0.2).
- `tools/verify_download.py` — new (P0.3).
- `tools/validate_ipa.py` — new (P0.5).
- `tools/tests/test_p0_tools.py` — new, 11 tests.
- `.github/workflows/ios.yml` — version, hardening, verify, validate,
  publish split (P0.2–P0.5).
- `.github/workflows/spine-ios.yml` — hardening (P0.4).
- `INSTALL_IOS.md` — IPA download tag.
- `docs/reference_repo_feature_audit.md`,
  `docs/reference_repo_integration_plan.md` — from checkpoint phase.
- `docs/p0_stability_build_trust_report.md` — this report.

## Remaining / blocked / unverified

- BLOCKED: `dotnet build`, NativeAOT publish, Xcode archive, real
  IPA validation — need Windows .NET SDK / macOS / CI run.
- UNVERIFIED: all three asset checksums; PCK internal version;
  setup-dotnet/download-artifact SHAs; SCons and Spine branch pins;
  `Enum.GetValues<T>` trimming warnings.
- Device checks still needed: FMOD audio, Spine rendering, FPS
  governor idle/thermal, Dynamic Island bridge behaviour.

## Git status

Local working copy only, branch `p0-stability`, baseline `86935be`
plus P0 commits. Nothing pushed; no tag, release, or artifact upload
performed. The upstream repository is untouched.
