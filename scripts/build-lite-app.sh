#!/bin/bash
# Builds Mirror Wall Lite and its receiver into a ZIP that can be copied to another Mac.
set -euo pipefail
cd "$(dirname "$0")/.."

SIGN_IDENTITY="${MIRRORWALL_SIGN_IDENTITY:--}"
SIGN=(codesign --force --sign "$SIGN_IDENTITY")
if [ "$SIGN_IDENTITY" != "-" ] && [ -n "${MIRRORWALL_SIGN_KEYCHAIN:-}" ]; then
    SIGN+=(--keychain "$MIRRORWALL_SIGN_KEYCHAIN")
fi
DEVELOPER_ID="${MIRRORWALL_DEVELOPER_ID:-0}"
if [ "$DEVELOPER_ID" = 1 ]; then
    if [ "$SIGN_IDENTITY" = "-" ]; then
        echo "error: MIRRORWALL_DEVELOPER_ID needs MIRRORWALL_SIGN_IDENTITY (a Developer ID Application certificate)." >&2
        exit 1
    fi
    SIGN+=(--options runtime --timestamp)
fi

UXPLAY="${UXPLAY:-}"
if [ -z "$UXPLAY" ]; then
    for candidate in build/UxPlay/build/uxplay /opt/homebrew/bin/uxplay /usr/local/bin/uxplay ../UxPlay/build/uxplay "$HOME/Documents/Claude Code/casting app/UxPlay/build/uxplay"; do
        if [ -x "$candidate" ]; then
            UXPLAY="$candidate"
            break
        fi
    done
fi
if [ -z "$UXPLAY" ] || [ ! -x "$UXPLAY" ]; then
    echo "error: no executable uxplay found to package (set UXPLAY=/path/to/uxplay)." >&2
    exit 1
fi

BUILD=$(git rev-list --count HEAD)
BETA="${MIRRORWALL_BETA:-}"
case "$BETA" in
    *[!0-9]*) echo "error: MIRRORWALL_BETA must be a number." >&2; exit 1 ;;
esac
VERSION="0.$BUILD${BETA:+ beta $BETA}"

SWIFT_BUILD=(swift build -c release --product MirrorWallLite --manifest-cache local)
# Use only when the enclosing build environment already sandboxes this checkout.
if [ "${MIRRORWALL_SWIFT_DISABLE_SANDBOX:-0}" = 1 ]; then
    SWIFT_BUILD+=(--disable-sandbox)
fi
"${SWIFT_BUILD[@]}"
BIN="$("${SWIFT_BUILD[@]}" --show-bin-path)/MirrorWallLite"

mkdir -p build/lite
WORK="$(mktemp -d "$PWD/build/lite/.package.XXXXXX")"
trap 'rm -rf "$WORK"' EXIT
APP="$WORK/Mirror Wall Lite.app"
CONTENTS="$APP/Contents"
mkdir -p "$CONTENTS/MacOS" "$CONTENTS/Resources"
cp "$BIN" "$CONTENTS/MacOS/MirrorWallLite"
strip -x "$CONTENTS/MacOS/MirrorWallLite"

ICONSET="$WORK/AppIcon.iconset"
mkdir -p "$ICONSET"
for size in 16 32 128 256 512; do
    sips -z $size $size Sources/MirrorWall/Resources/AppIcon.png --out "$ICONSET/icon_${size}x${size}.png" >/dev/null
    sips -z $((size * 2)) $((size * 2)) Sources/MirrorWall/Resources/AppIcon.png --out "$ICONSET/icon_${size}x${size}@2x.png" >/dev/null
done
# Some build environments cannot run IconServices. The modern ICNS slots can carry the
# same PNGs directly, including the standard and Retina variants.
if ! iconutil -c icns "$ICONSET" -o "$CONTENTS/Resources/AppIcon.icns" 2>/dev/null; then
    python3 - "$ICONSET" "$CONTENTS/Resources/AppIcon.icns" <<'PYICON'
import struct
import sys
from pathlib import Path

iconset, output = map(Path, sys.argv[1:])
slots = {
    b"icp4": "16x16", b"ic11": "16x16@2x",
    b"icp5": "32x32", b"ic12": "32x32@2x",
    b"ic07": "128x128", b"ic13": "128x128@2x",
    b"ic08": "256x256", b"ic14": "256x256@2x",
    b"ic09": "512x512", b"ic10": "512x512@2x",
}
chunks = []
for kind, size in slots.items():
    png = (iconset / f"icon_{size}.png").read_bytes()
    chunks.append(struct.pack(">4sI", kind, len(png) + 8) + png)
output.write_bytes(struct.pack(">4sI", b"icns", sum(map(len, chunks)) + 8) + b"".join(chunks))
PYICON
fi

cat > "$CONTENTS/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key><string>Mirror Wall Lite</string>
    <key>CFBundleDisplayName</key><string>Mirror Wall Lite</string>
    <key>CFBundleIdentifier</key><string>com.justfortonks.mirrorwall.lite</string>
    <key>CFBundleExecutable</key><string>MirrorWallLite</string>
    <key>CFBundleIconFile</key><string>AppIcon</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleShortVersionString</key><string>$VERSION</string>
    <key>CFBundleVersion</key><string>$BUILD</string>
    <key>LSMinimumSystemVersion</key><string>14.0</string>
    <key>LSMultipleInstancesProhibited</key><true/>
    <key>NSPrincipalClass</key><string>NSApplication</string>
    <key>NSHighResolutionCapable</key><true/>
    <key>NSLocalNetworkUsageDescription</key>
    <string>Mirror Wall Lite listens for iPhones and Android phones on your network so they can mirror their screens to this Mac.</string>
    <key>NSBonjourServices</key>
    <array>
        <string>_airplay._tcp</string>
        <string>_raop._tcp</string>
        <string>_mirrorwall._tcp</string>
    </array>
</dict>
</plist>
PLIST

RECEIVER="$CONTENTS/Resources/receiver"
scripts/bundle-receiver.py "$UXPLAY" "$RECEIVER"
if [ ! -x "$RECEIVER/bin/uxplay" ]; then
    echo "error: the app has no packaged uxplay." >&2
    exit 1
fi
cp LICENSE THIRD_PARTY_NOTICES.md "$CONTENTS/Resources/"

if [ "$DEVELOPER_ID" = 1 ]; then
    # The receiver uses the same hardened-runtime allowances as Mirror Wall's receiver.
    cat > "$WORK/receiver.entitlements" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>com.apple.security.cs.allow-jit</key><true/>
    <key>com.apple.security.cs.allow-unsigned-executable-memory</key><true/>
    <key>com.apple.security.cs.disable-library-validation</key><true/>
</dict>
</plist>
PLIST
    while IFS= read -r file; do
        case "$(file -b "$file")" in
            *Mach-O*executable*) "${SIGN[@]}" --entitlements "$WORK/receiver.entitlements" "$file" ;;
            *Mach-O*) "${SIGN[@]}" "$file" ;;
        esac
    done < <(find "$RECEIVER" -type f)
fi
"${SIGN[@]}" "$APP"
codesign --verify --strict --deep "$APP"

if [ "$SIGN_IDENTITY" != "-" ]; then
    REQUIREMENT="$(codesign -dr - "$APP" 2>&1)"
    if [ "$DEVELOPER_ID" = 1 ]; then
        TEAM="$(codesign -dvv "$APP" 2>&1 | sed -n 's/^TeamIdentifier=//p')"
        if [ -z "$TEAM" ] || ! grep -q 'anchor apple generic' <<<"$REQUIREMENT" || ! grep -Fq "$TEAM" <<<"$REQUIREMENT"; then
            echo "error: the app signature does not name a Developer ID team." >&2
            exit 1
        fi
    elif ! grep -q 'certificate leaf = H"' <<<"$REQUIREMENT"; then
        echo "error: the app signature does not name the signing certificate." >&2
        exit 1
    fi
    echo "Signed with certificate $SIGN_IDENTITY"
else
    echo "Signed ad hoc (set MIRRORWALL_SIGN_IDENTITY to sign with a certificate)"
fi

if [ "$DEVELOPER_ID" = 1 ] && [ -n "${MIRRORWALL_NOTARY_KEY:-}" ]; then
    scripts/notarize.sh "$APP"
fi

ditto -c -k --keepParent "$APP" "$WORK/MirrorWallLite.zip"
DESTINATION="build/lite/MirrorWall Lite.app"
rm -rf "$DESTINATION"
mv "$APP" "$DESTINATION"
mv -f "$WORK/MirrorWallLite.zip" MirrorWallLite.zip
echo "Built $PWD/MirrorWallLite.zip ($(du -h MirrorWallLite.zip | cut -f1), $(du -sh "$DESTINATION" | cut -f1) unpacked)"
