# Reference repo feature audit

Date: 2026-12-16. Phase 0–1 only; no target code changed.

## Baseline

- Reference: `MikeMikerson/sts2-ios-launcher-public`, branch `main`,
  latest commit shown 2026-12-12 ("Fix stale comments, docs and tests.").
  ZIP 1,533,444 bytes. Identical to the earlier local copy except four
  docs (README, BUILDING, NETWORK, THIRD_PARTY_NOTICES).
- Target: `phamphuongnum/sts2-ios`, branch `master`, latest commit
  2026-12-16 22:08 +07 ("perf(ios): limit in-flight loads to 6, add
  idle/thermal FPS governor, disable telemetry, upgrade shader warmup
  v8"). ZIP 126,889,840 bytes.
- Delta vs the target copy audited earlier that evening: new
  `PortFrameGovernor.cs`, thermal shim in `Sts2IslandBootstrap.m`,
  asset batch 128→6 on iOS, telemetry/metrics disabled on mobile,
  shader warmup v8. Findings below include this delta.
- **Suspected compile break at HEAD:** `NGame._Ready` now contains
  `GetTree().ProcessFrame += () => var now = Time.GetTicksMsec(); …`,
  an expression lambda whose body is a declaration — not valid C#.
  Unverified by a compiler here (no .NET SDK in this environment);
  treat as P0 to confirm/fix before any integration work.
- `PortShaderWarmup` v8 uses `Enum.GetValues<T>()`; verify NativeAOT
  trimming behaviour/warnings during publish.

## Architecture difference

| | Reference (STS2Mobile) | Target (sts2-ios) |
|---|---|---|
| Runtime | Mono: launcher/patcher AOT-compiled, game + GameHost + Harmony interpreted | .NET 9 NativeAOT, whole game compiled in |
| Game data | Downloaded from Steam after ownership check, patched/converted on device | Recooked `sts2.pck` + extra packs embedded in IPA |
| Version | Profiles v0.115.0 / v0.111.1, tolerant mode otherwise | v0.113.1 source + PCK; frameworks from v0.107.1-ios |
| Mods | Code mods via Harmony detours as Mono hot-reload updates | ModManager present; DLL/Harmony mods cannot run under NativeAOT |
| Tests | ~803 .NET + 238 Python tests in CI | None; one CI gate (`bfi+cctor >= 2300`) |
| Build trust | Every download hash-pinned, actions SHA-pinned, IPA scanned | 3 curl downloads, no checksums; actions major-tag pinned |

## Target state summary (evidence in audit inventory)

Exists and wired: TouchInputAdapter (long-press = right click,
two-finger = ESC), PortShaderWarmup, PortGcPacer, PortParticleTuner,
PortFrameGovernor (new, idle 30 FPS / thermal 30/20), game save
system with migrations and `.backup`, ModManager manifest/dependency
handling, Regent art packs, Dynamic Island extension (but CI deletes
`PlugIns/Sts2Island*` before packaging).

Partial/dead: `MobileDevice` and `MobileGraphicsProfile` have no
callers; `NGame._Ready` hardcodes 1680×960 and 60 FPS for all iOS
devices. Spine replacement is nested inside the framework-download
branch, so it is silently skipped when frameworks already exist.
`Watcher.pck` ships with no mount code found in `src/`.

Missing: tests, save backup/export/import at port level, log export,
startup error surface, LICENSE/third-party notices, IPA validation
after packaging, caching/disk/concurrency in CI.

Version inconsistencies: `GAME_VERSION=v0.111.1` vs `PCK_TAG=
v0.113.1-ios` vs frameworks `v0.107.1-ios`; the wrong version is
written into `release_info.json` inside the IPA. `bfi_types.txt` has
7 types vs 8 named in the csproj comment (missing `BlitzRunModel`).

## Feature evaluation

| Feature | Reference | Target now | Benefit | Compatibility | Risk | Decision |
|---|---|---|---|---|---|---|
| Fix HEAD lambda + verify AOT publish | n/a | Suspected break | Unblocks everything | Native | Low | IMPLEMENT (P0) |
| Download checksums/pinning in CI | SHA-256/512 for all toolchain downloads | None | Supply-chain trust | Python/YAML | Low; hashes must come from verified assets, else UNVERIFIED | IMPLEMENT (P0) |
| Version metadata consistency | Profiles pin version+hashes | v0.111.1/v0.113.1/v0.107.1 mix | Correct mod/save compat checks | YAML + release_info | Low | IMPROVE (P0) |
| Workflow hardening (SHA-pinned actions, persist-credentials false, concurrency, disk cleanup, least permissions) | Yes | Major tags, contents:write whole job, --clobber onto PCK tag | Safer, reproducible CI | YAML | Low | IMPLEMENT (P0) |
| IPA content validation after packaging | scan_no_game_files + check_mono_build | None | Catch missing/extra payload, wrong arch | Python | Low | ADAPT (P0): validate expected contents instead of absence |
| Python unit tests for build tools | 238 tests | None | Regression safety for patch scripts | Python | Low | IMPLEMENT (P1) |
| Save backup store + validated export/import | SaveBackupStore, SaveArchive with limits/traversal checks, safety backup | Game-internal backup only | Data safety | Plain C#, NativeAOT-safe | Medium: must not overwrite without safety backup | ADAPT (P1) |
| Graphics settings + battery presets | PhoneGraphicsSettings, resolution 1/5⁄6/2⁄3, presets | Dead MobileGraphicsProfile, hardcoded 1680×960/60 | Battery/thermal, per-device fit | Plain C# + existing governor | Medium: settings UI surface needed | IMPROVE (P1): wire/replace dead profile, keep governor |
| Frame-rate governor | Idle/thermal, only lowers cap | PortFrameGovernor now equivalent | — | — | — | Already done; verify on device (P1 test) |
| Log preservation + share-sheet export, redaction | GameLog, SessionStats | Sentry off on mobile, no export | Diagnosability | C# + small native shim | Low | ADAPT (P1) |
| Archive/import validation limits | Mod/save import limits, traversal/duplicate checks | None | Security if import added | Plain C# | Low | IMPLEMENT with save import (P1) |
| Network allowlist policy | Steam/game host allowlist, enforced below HttpClient via Mono patch | Telemetry now disabled on mobile; no policy | Privacy | Handler-level only under NativeAOT | Medium | ADAPT (P2): handler-level, document limits |
| Scene-based lifecycle shim | scene_lifecycle.mm (iOS 27 SDK) | Unknown; check Xcode project | Future SDK compliance | ObjC++ shim | Medium | DEFER until SDK bump (P2) |
| Haptics | DeviceHaptics + setting | None found | UX | Native shim + C# | Low | IMPLEMENT (P2) |
| Safe-area/Dynamic Island layout patterns | SafeAreaCanvas, portrait/landscape math, unit-tested | Partial; hardcoded scale | Small-screen UX | Ideas/math portable, GameHost code is Harmony-based | Medium | ADAPT (P2) |
| Particle pre-simulation limits | Scene-text rewrite ladder 300→20 | PortParticleTuner exists | Perf | Compare algorithms first | Low | IMPROVE only if tuner lacks pre-sim cap (P2) |
| Shader warmup inventory | Pack-derived inventory, cache stamp | PortShaderWarmup v8 hand-built | Coverage | Concept portable | Medium | IMPROVE (P2) |
| AltStore/SideStore source generation | make_altstore_source.py | None | Easier sideload updates | Python/YAML | Low; IPA contains game data, keep private | DEFER (P3) |
| Launcher UI (Settings/Tools/About) | Full launcher | None; game starts directly | Settings surface | Would need Godot scene in target | High scope | DEFER (P3): prefer in-game settings entries |
| Steam sign-in/ownership/cloud/workshop | SteamKit2, Keychain token | None | Entitlement, cloud saves | SteamKit2 under NativeAOT unproven | High | DEFER (P3), needs spike |
| Code mods (Harmony) | Mono hot-reload detours | Incompatible | Mod ecosystem | Fundamentally Mono-only | High | REJECT for NativeAOT |
| PCK-only asset mods via LoadResourcePack | Import validation portable | Regent packs already use this | Asset mods | NativeAOT-safe | Medium: validate pack contents | ADAPT (P2) |
| On-device game preparation/texture conversion | Core architecture | Recooked PCK at build time | — | Conflicts with embedded model | High | REJECT |
| Mono runtime / woven mods / GameHost patches | Core architecture | NativeAOT | — | Incompatible | High | REJECT |

## Compatibility answers (section 5 of the brief)

1. Mono-interpreter-dependent: running original `sts2.dll`, code
   mods, woven built-in mods, GameHost.
2. Harmony/dynamic loading: code mods, GameHost UI patches.
3. Reflection/runtime patching: GameHost, parts of SteamKit2.
4. Portable to NativeAOT: save backup/archive, settings model,
   governor logic, diagnostics, archive validation, native shims,
   build pinning/CI hardening, test layout.
5. Godot project changes: settings UI, log share, haptics toggle.
6. Native framework: none required for P0/P1; small ObjC++ shims
   (share sheet, haptics, thermal — thermal already added).
7. Independent C#: save safety, settings, diagnostics.
8. Python build tools: checksums, IPA validation, workflow checks.
9. PCK/export changes: none for P0/P1; warmup inventory (P2) would
   touch pack tooling.
10. Conflict risk: graphics settings vs hardcoded `NGame._Ready`
    values and PortFrameGovernor cap ownership; save import vs game
    save migrations; anything touching `release_info.json` version.

## Legal/licence note

Reference is MIT-licensed; keep notices if code is adapted. Target
contains game assets (`res/*.pck`) and redistributed binaries with
no LICENSE/third-party notices — flag for the owner, do not publish
game data. Integrity checks must return UNVERIFIED when no trusted
reference hash exists; never fabricate expected hashes.
