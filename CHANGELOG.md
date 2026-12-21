# Changelog — Slay the Spire 2 iOS Port

Tóm tắt toàn bộ các thay đổi đã hoàn thiện và kiểm chứng trên thiết bị thật (**iPhone 12, iOS, 2532×1170 landscape**) từ nền gốc `master` (`596f85a`).

---

## Tổng quan trạng thái hiện tại (`v0.111.1`)

- **Độ phân giải logic & Bố cục iOS:** `1680×1080` (`ContentScaleFactor = 1.0`, `SensorLandscape` xoay tự do 2 chiều ngang).
- **Safe Area (`port/PortSafeArea.cs`):** áp dụng **HUD-only safe insets** (không bóp `GlobalCanvasTransform`), giữ nền game / `OverlayBackstop` / `NTransition` phủ 100% toàn màn hình đồng thời né tai thỏ & thanh home cho TopBar, Combat UI, Main Menu, Card Library (`NCardLibrary`), Inspect Card và các nút Back/Proceed.
  - Bổ sung phóng to màn hình chọn bài **`Choose a Card` `1.5×` auto-fit** (`ab4bbac`, **UNVERIFIED** trên iPhone 12).
- **Tương tác chạm (`TouchInputAdapter`, `PortCardPreview`, `PortTouchScroll`, `NullPlatformUtilStrategy`):**
  - Sửa double-localization ở `EmitRightClick` (`Viewport.PushInput(ev, true)`).
  - Nâng nhẹ bài trên tay & bổ sung **sticky touch card preview** (`PortCardPreview`).
  - Hỗ trợ kéo cuộn bằng ngón tay trên Timeline (`NSlotsContainer`) và Credits (`NCreditsScreen`).
  - Kết nối bàn phím ảo iOS (`DisplayServer.VirtualKeyboardShow` / `VirtualKeyboardHide`).
- **Hiệu năng 60 FPS & Warmup VFX (`PortFrameGovernor`, `PortFpsOverlay`, `PortShaderWarmup` v12):**
  - Giữ **60 fps mặc định** (bỏ chế độ tự hạ 30 fps khi idle), chỉ hạ trần nhiệt nhẹ khi máy nóng thật sự (`Serious` → `45 fps`, `Critical` → `30 fps` qua `sts2_ios_thermal_state`).
  - Bộ đếm FPS nhỏ gọn (`PortFpsOverlay`, hiển thị `FPS | cap | T<thermal>`).
  - **`PortShaderWarmup` v12:** dựng cây visual thuần túy từ `PackedScene.GetState()` (không gắn script C#, không phát tiếng), truyền đè thuộc tính `rootOverrides` xuống scene con instanced (`vfx_common_specks.tscn`, `vfx_common_glow.tscn`...), dùng `ActiveSceneStack` duyệt đủ mọi bản sao, băm đầy đủ **64-bit `ParticleProcessMaterial::MaterialKey`** chuẩn Godot 4.5.1, render 2 frame cho `GPUParticles2D`, lưu tiến độ cộng dồn vĩnh viễn trong `Documents/warmed_scenes_v2.txt`, có thanh tiến trình + nút `Tạm dừng` một lần duy nhất ở Main Menu, và pre-warm trong lúc chuyển cảnh tối (`LoadRunAssets`, `LoadRoomCombatAssets`, `LoadRoomRestSite`).
  - Tăng tốc độ warmup nền (`9a0718b`): `InitialDelayFrames` `90→45`, `BatchScenes` `2→6` (kèm trần `BatchVisualNodeCap=64`), `CanvasMatrixChunkNodes` `4→12`, `ProgressFlushEveryItems` `25→40`, `VerySlowFrameMs` `120→250` (**UNVERIFIED** trên iPhone 12 cho tới khi build IPA mới).
- **Ổn định vòng đời & Bộ nhớ (`PortMemoryPressure`, `NGame`, `PreloadManager`, `AssetCache`, `Sts2IosBridge.m`):**
  - Sửa crash `SIGTRAP` (`SceneState::instantiate` / `CowData::get`) khi chết hoặc Give Up → bấm Main Menu: gọi `RunManager.Instance.CleanUp()` trước khi gỡ `NRun`, thêm hàng rào `ProcessFrame` sau `Cache.UnloadAssets` để xả `CallDeferred(resource.Dispose)` trước khi nạp threaded, và không gọi `Dispose()` cưỡng bức trên `PackedScene` dùng chung.
  - Gỡ bỏ `PortGcPacer` (tránh blocking Gen2 / `NoGCRegion`), thay bằng `PortMemoryPressure` hướng sự kiện `NotificationOsMemoryWarning` (`2009`).
  - Lưu save & tắt tiếng tức thì khi `NotificationApplicationPaused` (`2014`), phục hồi âm thanh khi `NotificationApplicationResumed` (`2015`) và sau cuộc gọi/Siri (`AVAudioSessionInterruptionNotification`).
  - Khôi phục `OneTimeInitialization.ExecuteDeferred()` (atlas + `ModelDb.Preload`) và `LeaderboardManager.Initialize()` (sửa Daily Run NRE).
  - Lưu thành tựu cục bộ qua `SaveManager.Instance.Progress`.
- **Native Obj-C & Gỡ Live Activities (`sts2/Sts2IosBridge.m`):**
  - Gỡ toàn bộ Live Activities / Swift bridge (`Sts2Island*`, `ActivityKit`), loại bỏ **7.7 MB `libswift_Concurrency.dylib`** khỏi IPA.
  - Thay bằng `sts2/Sts2IosBridge.m` gọn nhẹ: export `sts2_ios_thermal_state()`, xử lý `AVAudioSessionInterruptionNotification`, defer home indicator chỉ riêng cho `GDTViewController`, và gắn `NSURLIsExcludedFromBackupKey` cho thư mục/file tạm trong `Documents/`.
- **BYOA — Đọc `sts2.pck` ngoài bundle & Bộ công cụ convert (`sts2/Sts2PckLoader.m`, `tools/byoa/`):**
  - Tự động ưu tiên `Documents/sts2.pck` (`--main-pack`) và fallback về bundle; khi chưa có file sẽ hiện màn hình hướng dẫn + `UIDocumentPickerViewController` copy streaming có thanh tiến trình & xác minh magic `GDPC`.
  - Bộ công cụ Python stdlib [`tools/byoa/`](tools/byoa/) (`unpack_pck.py`, `pack_pck.py`, `build_ios_pck.py`, `test_pck_roundtrip.py`) giúp người dùng tự convert `SlayTheSpire2.pck` từ bản Steam hợp pháp sang `sts2.pck` cho iOS (xem [`docs/BYOA.md`](docs/BYOA.md)).
  - Bản vá **`9a0718b`** (đã test OK trên iPhone 12 với `sts2.pck` `~1038 MiB`): sửa strict typing GDScript 4.5.1 trong `recook.gd`, tự động patch `addons/fmod/fmod.gdextension` sang `fmod.ios.template_*.framework` (sửa lỗi mất tiếng FMOD), thêm `--astc-format {8x8,hybrid,4x4}` (mặc định ép `8x8`) và `--english-only-fonts` (bỏ `.fontdata` `jpn/kor/rus/tha/zhs/zht`, remap `.import` sang fallback `kreon_regular` / `kreon_bold`).
- **CI, Supply Chain, NativeAOT Slim & Pháp lý:**
  - Thêm `.github/workflows/ci-check.yml` (`ubuntu-latest`): biên dịch `ExportRelease` (mặc định & `-p:Sts2IosSlim=true` loại bỏ 9 DLL desktop thừa), kiểm tra `TypeFlags`, `BfiScan --fail-on-problems`, `tools/check_port_hooks.py`, `tools/byoa/test_pck_roundtrip.py`, `bash -n`, `py_compile`, YAML/plist/BOM.
  - Cứng hóa `.github/workflows/ios.yml`: pin SHA các action, tách job `build` (`contents: read`) và `publish` (`contents: write`), đẩy IPA sang prerelease cuốn chiếu `ios-dev`, kiểm tra `checksums.sha256`, xác minh Spine không GPU readback & export symbol `sts2_ios_thermal_state`, cấu hình `ExportRelease` + `StripSymbols=true`, mặc định `bundle_pck=false`, `upload_dsym=false`, `runner=macos-15-intel` (có tùy chọn `macos-15`).
  - Chuẩn hóa local scripts `SIGN_IOS.sh` và `BUILD_MACOS.sh`, sửa `fmod.ios.template_release.framework/Info.plist`, `sts2.xcscheme`, `sts2-Info.plist`, `PrivacyInfo.xcprivacy`.
  - Dọn mã nguồn chết (`MobileDevice.cs`, `MobileGraphicsProfile.cs`, `RegentCardArt*.cs`, ngừng copy 3 file `.pck` thừa), tách toàn bộ helper port sang `port/`, bổ sung `LICENSE` (MIT cho mã port/công cụ), `THIRD_PARTY_NOTICES.md`, `docs/BYOA.md`, `docs/REPRODUCIBILITY.md`, `docs/project.godot.reference`.
- **Release Hygiene & Chế độ chẩn đoán Opt-in:**
  - Chặn gửi feedback về server Mega Crit, tắt `Harmony` & `Sentry` trên mobile.
  - Các công cụ chẩn đoán đều mặc định **tắt (0 overhead)** và chỉ bật khi tạo file trống tương ứng trong `Documents/` (ứng dụng Tệp → Trên iPhone của tôi → Slay the Spire 2):
    - `enable_hitch_log.txt` → bật `PortHitchProfiler` (ghi `Documents/hitch_log.txt`)
    - `enable_devconsole.txt` → bật `NDevConsole`
    - `enable_audioprobe.txt` → bật `AudioExtensionProbe`
