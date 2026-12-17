#!/usr/bin/env bash
# ============================================================================
# Slay the Spire 2 -> iOS local macOS build script
# Prerequisites: Xcode 15+, .NET 9 SDK, Python 3, sts2.xcframework & MoltenVK.xcframework
# Mirrors .github/workflows/ios.yml by calling the shared tools/*.py scripts.
# ============================================================================
set -euo pipefail

HERE="$(cd "$(dirname "$0")" && pwd)"
PROJ="${PROJ:-$HERE}"
OUT="${OUT:-$HERE}"
TEAM_ID="${TEAM_ID:-}"
BUNDLE_ID="${BUNDLE_ID:-com.example.sts2}"
CONFIG="${CONFIG:-ExportRelease}"
XCODE_CONFIG="${XCODE_CONFIG:-Release}"
BUNDLE_PCK="${BUNDLE_PCK:-false}"
STRIP_SYMBOLS="${STRIP_SYMBOLS:-true}"
SPINE_ZIP="${SPINE_ZIP:-}"

echo "== 0. Environment check =="
[ -n "$TEAM_ID" ] || { echo "Please set TEAM_ID (10-char Apple Developer Team ID, e.g. ABCDE12XYZ)" >&2; exit 1; }
command -v dotnet >/dev/null || { echo "Missing dotnet SDK" >&2; exit 1; }
command -v xcodebuild >/dev/null || { echo "Missing Xcode (xcodebuild)" >&2; exit 1; }
command -v python3 >/dev/null || { echo "Missing python3" >&2; exit 1; }
[ -f "$PROJ/sts2.csproj" ] || { echo "Missing $PROJ/sts2.csproj" >&2; exit 1; }
[ -d "$OUT/sts2.xcframework" ] || { echo "Missing $OUT/sts2.xcframework (extract sts2-frameworks.zip first)" >&2; exit 1; }
[ -d "$OUT/MoltenVK.xcframework" ] || { echo "Missing $OUT/MoltenVK.xcframework (extract sts2-frameworks.zip first)" >&2; exit 1; }
if [ "$BUNDLE_PCK" = "true" ] && [ ! -f "$OUT/sts2.pck" ]; then
    echo "BUNDLE_PCK=true but $OUT/sts2.pck is missing" >&2
    exit 1
fi

echo "== 1. Prepare FMOD plist & patched Spine framework =="
fmod_plists=()
while IFS= read -r -d '' plist; do
    fmod_plists+=("$plist")
done < <(find "$OUT" -path "*fmod.ios.template_release.framework*/Info.plist" -print0)
FMOD_BUNDLE_ID="${BUNDLE_ID//_/-}.framework.fmod-ios-template-release"
for plist in ${fmod_plists[@]+"${fmod_plists[@]}"}; do
    /usr/libexec/PlistBuddy -c "Set :CFBundleIdentifier $FMOD_BUNDLE_ID" "$plist"
done

if [ -n "$SPINE_ZIP" ]; then
    [ -f "$SPINE_ZIP" ] || { echo "SPINE_ZIP not found: $SPINE_ZIP" >&2; exit 1; }
    SPINE_TMP="$(mktemp -d)"
    trap 'rm -rf "$SPINE_TMP"' EXIT
    unzip -q "$SPINE_ZIP" -d "$SPINE_TMP"
    spine_dirs=()
    while IFS= read -r -d '' dir; do
        spine_dirs+=("$dir")
    done < <(find "$OUT" -type d -name "libspine_godot.ios.template_release.framework" -print0)
    replaced=0
    for dst in ${spine_dirs[@]+"${spine_dirs[@]}"}; do
        echo "Replacing $dst with patched Spine framework from $SPINE_ZIP"
        rm -rf "$dst"
        cp -R "$SPINE_TMP/libspine_godot.ios.template_release.framework" "$dst"
        replaced=$((replaced + 1))
    done
    [ "$replaced" -ge 1 ] || { echo "No libspine_godot.ios.template_release.framework found under $OUT" >&2; exit 1; }
fi

spine_check_dirs=()
while IFS= read -r -d '' dir; do
    spine_check_dirs+=("$dir")
done < <(find "$OUT" -type d -name "libspine_godot.ios.template_release.framework" -print0)
for dst in ${spine_check_dirs[@]+"${spine_check_dirs[@]}"}; do
    if ! strings "$dst/libspine_godot.ios.template_release" | grep -F "no GPU readback" >/dev/null; then
        echo "WARNING: $dst lacks 'no GPU readback' patch marker (pass SPINE_ZIP=/path/to/spine-godot-ios.zip to replace)" >&2
    fi
done

echo "== 2. Build BFI tools & .NET NativeAOT (ios-arm64) =="
cd "$PROJ"
dotnet build tools/BfiPatch/BfiPatch.csproj -c Release --nologo
dotnet build tools/TypeFlags/TypeFlags.csproj -c Release --nologo
dotnet build tools/BfiScan/BfiScan.csproj -c Release --nologo

PUBLISH_DIR="$PROJ/.godot/mono/temp/bin/$CONFIG-ios-arm64"
dotnet publish sts2.csproj \
    -c "$CONFIG" \
    -r ios-arm64 \
    -p:GodotTargetPlatform=ios \
    -p:Sts2IosSlim=true \
    -p:PublishAot=true \
    -p:StripSymbols="$STRIP_SYMBOLS" \
    -p:TrimmerSingleWarn=false \
    -o "$PUBLISH_DIR"

OBJ_DLL="$PROJ/.godot/mono/temp/obj/$CONFIG/ios-arm64/sts2.dll"
BFI_OUT="$(dotnet tools/TypeFlags/bin/Release/net9.0/TypeFlags.dll "$OBJ_DLL" "$PROJ/bfi_types.txt")"
printf '%s\n' "$BFI_OUT"
BFI_LINE="${BFI_OUT%%$'\n'*}"
BFI_COUNT="$(printf '%s\n' "$BFI_LINE" | sed -n 's/.*bfi[+]cctor=\([0-9]*\).*/\1/p')"
if [ -z "$BFI_COUNT" ] || [ "$BFI_COUNT" -lt 2300 ]; then
    echo "ERROR: deferred type initializers dropped to '$BFI_COUNT' (expected >= 2300)" >&2
    exit 1
fi
dotnet tools/BfiScan/bin/Release/net9.0/bfiscan.dll "$OBJ_DLL" --fail-on-problems --resolver-dir "$PROJ/libs"

DYLIB="$PUBLISH_DIR/sts2.dylib"
[ -f "$DYLIB" ] || { echo "Missing $DYLIB — inspect dotnet publish output" >&2; exit 1; }

echo "== 3. Package sts2_aot.xcframework & patch Xcode project via shared tools =="
AOT_XCF="$OUT/sts2_aot.xcframework"
rm -rf "$AOT_XCF"
xcodebuild -create-xcframework -library "$DYLIB" -output "$AOT_XCF"

PBX="$OUT/sts2.xcodeproj/project.pbxproj"
if [ "$BUNDLE_PCK" = "true" ]; then
    python3 "$HERE/tools/patch_pbxproj.py" "$PBX"
else
    python3 "$HERE/tools/patch_pbxproj.py" "$PBX" --no-pck
fi
python3 "$HERE/tools/patch_app_sources.py" "$PBX"

echo "== 4. Write export signing options =="
/usr/libexec/PlistBuddy -c "Set :method development" "$OUT/sts2/export_options.plist" 2>/dev/null || true
/usr/libexec/PlistBuddy -c "Set :teamID $TEAM_ID" "$OUT/sts2/export_options.plist" 2>/dev/null || true

echo "== 5. Archive =="
rm -rf "$OUT/build"
xcodebuild archive \
    -project "$OUT/sts2.xcodeproj" \
    -scheme sts2 \
    -configuration "$XCODE_CONFIG" \
    -sdk iphoneos \
    -arch arm64 \
    -archivePath "$OUT/build/sts2.xcarchive" \
    DEVELOPMENT_TEAM="$TEAM_ID" \
    PRODUCT_BUNDLE_IDENTIFIER="$BUNDLE_ID" \
    CODE_SIGN_STYLE=Automatic \
    -allowProvisioningUpdates

echo "== 6. Post-process Mach-O (FMOD weaken/disable + thermal export check) =="
APP="$OUT/build/sts2.xcarchive/Products/Applications/sts2.app"
python3 "$HERE/tools/disable_dylib_path.py" "$APP/sts2" "$APP/sts2.new" fmod.ios.template_release "@rpath/fmod-disabled.framework/fmod-disabled"
mv "$APP/sts2.new" "$APP/sts2"
chmod +x "$APP/sts2"
if ! xcrun dyld_info -exports "$APP/sts2" | grep -F "sts2_ios_thermal_state"; then
    echo "ERROR: Expected symbol sts2_ios_thermal_state is not exported by $APP/sts2" >&2
    xcrun nm -gU "$APP/sts2" | grep -i thermal || true
    exit 1
fi
FMOD="$APP/Frameworks/fmod.ios.template_release.framework/fmod.ios.template_release"
python3 "$HERE/tools/weaken_fmod_bind.py" "$FMOD"
python3 "$HERE/tools/weaken_fmod_bind.py" --check "$FMOD"

echo "== 7. Export IPA =="
xcodebuild -exportArchive \
    -archivePath "$OUT/build/sts2.xcarchive" \
    -exportPath "$OUT/build/ipa" \
    -exportOptionsPlist "$OUT/sts2/export_options.plist" \
    -allowProvisioningUpdates

echo
echo "Done: $OUT/build/ipa/sts2.ipa"
ls -la "$OUT/build/ipa/" || true
