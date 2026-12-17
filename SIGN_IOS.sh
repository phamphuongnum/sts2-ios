#!/usr/bin/env bash
# Sign sts2-unsigned.ipa with a local Apple signing identity on macOS.
# Usage: ./SIGN_IOS.sh <identity> [ipa] [mobileprovision]
#   identity example: 'Apple Development: Your Name (ABCDE12XYZ)'
#   List identities:  security find-identity -v -p codesigning
#   You can also pass PROVISIONING_PROFILE=/path/to/profile.mobileprovision.
set -euo pipefail

IDENTITY="${1:?Signing identity is required}"
IPA="${2:-sts2-unsigned.ipa}"
PROVISION="${3:-${PROVISIONING_PROFILE:-}}"
OUT="${OUT:-sts2-signed.ipa}"

[ -f "$IPA" ] || { echo "ERROR: IPA not found: $IPA" >&2; exit 1; }
if [ -n "$PROVISION" ] && [ ! -f "$PROVISION" ]; then
  echo "ERROR: Provisioning profile not found: $PROVISION" >&2
  exit 1
fi

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

echo "==> Unpacking $IPA"
unzip -q "$IPA" -d "$WORK"
APP="$WORK/Payload/sts2.app"
[ -d "$APP" ] || { echo "ERROR: Payload/sts2.app missing inside $IPA" >&2; exit 1; }

ENT="$APP/sts2.entitlements"
[ -f "$ENT" ] || ENT=""

if [ -n "$PROVISION" ]; then
  echo "==> Embedding provisioning profile: $(basename "$PROVISION")"
  cp "$PROVISION" "$APP/embedded.mobileprovision"
fi

# Embedded frameworks/dylibs MUST NOT inherit the main app's entitlements.
sign_embedded() {
  local target="$1"
  echo "    sign embedded $(basename "$target")"
  codesign -f -s "$IDENTITY" --timestamp=none "$target"
}

sign_app() {
  local target="$1"
  echo "    sign app $(basename "$target")"
  if [ -n "$ENT" ]; then
    codesign -f -s "$IDENTITY" --entitlements "$ENT" --timestamp=none "$target"
  else
    codesign -f -s "$IDENTITY" --timestamp=none "$target"
  fi
}

echo "==> Signing embedded frameworks and dylibs (without app entitlements)"
for f in "$APP"/Frameworks/*; do
  [ -e "$f" ] && sign_embedded "$f"
done
if [ -d "$APP/dylibs" ]; then
  while IFS= read -r -d '' f; do
    sign_embedded "$f"
  done < <(find "$APP/dylibs" -type f -name '*.dylib' -print0)
fi

if [ -d "$APP/PlugIns" ]; then
  echo "==> Signing nested extensions (PlugIns/*.appex)"
  for appex in "$APP"/PlugIns/*.appex; do
    [ -d "$appex" ] || continue
    APPEX_NAME="$(basename "$appex" .appex)"
    APPEX_ENT="$appex/$APPEX_NAME.entitlements"
    [ -f "$APPEX_ENT" ] || APPEX_ENT=""
    for f in "$appex"/Frameworks/*; do
      [ -e "$f" ] && sign_embedded "$f"
    done
    if [ -f "$appex/$APPEX_NAME" ]; then
      if [ -n "$APPEX_ENT" ]; then
        codesign -f -s "$IDENTITY" --entitlements "$APPEX_ENT" --timestamp=none "$appex/$APPEX_NAME"
      else
        codesign -f -s "$IDENTITY" --timestamp=none "$appex/$APPEX_NAME"
      fi
    fi
    echo "    sign extension $(basename "$appex")"
    if [ -n "$APPEX_ENT" ]; then
      codesign -f -s "$IDENTITY" --entitlements "$APPEX_ENT" --timestamp=none "$appex"
    else
      codesign -f -s "$IDENTITY" --timestamp=none "$appex"
    fi
  done
fi

echo "==> Signing main app bundle"
sign_app "$APP"

echo "==> Verifying signature"
codesign --verify --deep --strict --verbose=2 "$APP"
echo "--- Embedded sts2.dylib signature ---"
codesign -dvvv "$APP/Frameworks/sts2.dylib" 2>&1 | grep -E 'Identifier|Authority|TeamIdentifier|CDHash' || true
if [ -d "$APP/PlugIns" ]; then
  echo "--- Extension signatures ---"
  for appex in "$APP"/PlugIns/*.appex; do
    [ -d "$appex" ] || continue
    codesign -dvvv "$appex" 2>&1 | grep -E 'Identifier|Authority|TeamIdentifier|CDHash' || true
  done
fi

rm -f "$OUT"
( cd "$WORK" && zip -qry "$OLDPWD/$OUT" Payload )
OUT_SIZE="$(stat -f%z "$OUT" 2>/dev/null || stat -c%s "$OUT")"
echo "==> Done: $OUT ($OUT_SIZE bytes)"
echo "Install with Sideloadly / AltStore / SideStore / Xcode Devices."
