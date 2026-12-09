#!/bin/bash
# Builds MirrorWall.app (release) in the repository folder, with its own uxplay and GStreamer
# inside so it can be copied to another Mac.
#
# Signing: with MIRRORWALL_SIGN_IDENTITY set (the SHA-1 of a code-signing certificate, looked for in
# MIRRORWALL_SIGN_KEYCHAIN when that's set: scripts/setup-signing-keychain.sh) the app is signed with
# that certificate, so every build is the same app to macOS and its permissions (Screen Recording,
# Camera…) survive updates. Otherwise it's signed ad hoc, and each build is a stranger to macOS.
#
# Developer ID: with MIRRORWALL_PROVISIONING_PROFILE also set (the path of a Developer ID provisioning
# profile for com.justfortonks.mirrorwall with the System Extension capability) and the identity a
# "Developer ID Application" certificate, the app is built for distribution outside the App Store:
# hardened runtime, a secure timestamp on everything, the profile inside, and the Stage camera (a
# Core Media I/O camera extension, Sources/MirrorWallCamera) installed in
# Contents/Library/SystemExtensions. Without that, the app has no camera and its menu item is hidden.
# scripts/notarize.sh does what Apple wants after this (scripts/make-dmg.sh calls it).
set -euo pipefail
cd "$(dirname "$0")/.."

SIGN_IDENTITY="${MIRRORWALL_SIGN_IDENTITY:--}"
SIGN=(codesign --force --sign "$SIGN_IDENTITY")
if [ "$SIGN_IDENTITY" != "-" ] && [ -n "${MIRRORWALL_SIGN_KEYCHAIN:-}" ]; then
    SIGN+=(--keychain "$MIRRORWALL_SIGN_KEYCHAIN")
fi

PROFILE="${MIRRORWALL_PROVISIONING_PROFILE:-}"
DEVELOPER_ID=0
if [ -n "$PROFILE" ]; then
    if [ "$SIGN_IDENTITY" = "-" ]; then
        echo "error: MIRRORWALL_PROVISIONING_PROFILE needs MIRRORWALL_SIGN_IDENTITY (a Developer ID Application certificate)." >&2
        exit 1
    fi
    DEVELOPER_ID=1
    # What notarization asks of every program inside the app.
    SIGN+=(--options runtime --timestamp)
fi

swift build -c release
BIN="$(swift build -c release --show-bin-path)/MirrorWall"

APP=MirrorWall.app
rm -rf "$APP"
mkdir -p "$APP/Contents/MacOS" "$APP/Contents/Resources"
cp "$BIN" "$APP/Contents/MacOS/MirrorWall"
CAMERA_BIN="$(dirname "$BIN")/MirrorWallCamera"

# App icon: every size macOS asks for, from the 1024-pixel PNG.
ICONSET="$(mktemp -d)/AppIcon.iconset"
mkdir -p "$ICONSET"
for size in 16 32 128 256 512; do
    sips -z $size $size Sources/MirrorWall/Resources/AppIcon.png --out "$ICONSET/icon_${size}x${size}.png" >/dev/null
    sips -z $((size * 2)) $((size * 2)) Sources/MirrorWall/Resources/AppIcon.png --out "$ICONSET/icon_${size}x${size}@2x.png" >/dev/null
done
iconutil -c icns "$ICONSET" -o "$APP/Contents/Resources/AppIcon.icns"

# Version: the number of commits, so every build from newer code has a higher one (0.61, 0.62…),
# plus the commit itself and the build date, shown in Mirror Wall › About Mirror Wall.
BUILD=$(git rev-list --count HEAD)
COMMIT=$(git rev-parse --short HEAD)
COMMIT_FULL=$(git rev-parse HEAD)
if [ -n "$(git status --porcelain --untracked-files=no)" ]; then COMMIT="$COMMIT with local changes"; fi
BUILT=$(date "+%Y-%m-%d %H:%M")
# A beta (a test build published as a pre-release by the Release workflow) also carries its beta
# number, so Check for Update can tell 0.112 beta 7 from beta 8 and from the 0.112 release.
BETA="${MIRRORWALL_BETA:-}"
VERSION="0.$BUILD${BETA:+ beta $BETA}"
cat > "$APP/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key><string>Mirror Wall</string>
    <key>CFBundleDisplayName</key><string>Mirror Wall</string>
    <key>CFBundleIdentifier</key><string>com.justfortonks.mirrorwall</string>
    <key>CFBundleExecutable</key><string>MirrorWall</string>
    <key>CFBundleIconFile</key><string>AppIcon</string>
    <key>CFBundlePackageType</key><string>APPL</string>
    <key>CFBundleShortVersionString</key><string>$VERSION</string>
    <key>CFBundleVersion</key><string>$BUILD</string>
    <key>MirrorWallCommit</key><string>$COMMIT</string>
    <key>MirrorWallCommitFull</key><string>$COMMIT_FULL</string>
    <key>MirrorWallBuilt</key><string>$BUILT</string>
${BETA:+    <key>MirrorWallBeta</key><string>$BETA</string>
}    <key>LSMinimumSystemVersion</key><string>14.0</string>
    <key>NSPrincipalClass</key><string>NSApplication</string>
    <key>NSHighResolutionCapable</key><true/>
    <key>NSLocalNetworkUsageDescription</key>
    <string>Mirror Wall listens for iPhones and Android phones on your network so they can mirror their screens to this Mac.</string>
    <key>NSCameraUsageDescription</key>
    <string>Mirror Wall can show a camera on the Stage, next to the phones and Mac windows you share.</string>
    <key>NSBonjourServices</key>
    <array>
        <string>_airplay._tcp</string>
        <string>_raop._tcp</string>
        <string>_mirrorwall._tcp</string>
    </array>
</dict>
</plist>
PLIST

# The receiver: a uxplay that brings its own GStreamer, so the app runs on a Mac with nothing
# else installed. Set UXPLAY to the uxplay to package; otherwise the usual places are tried,
# starting with the one scripts/build-uxplay.sh builds (what releases use).
UXPLAY="${UXPLAY:-}"
if [ -z "$UXPLAY" ]; then
    for candidate in build/UxPlay/build/uxplay /opt/homebrew/bin/uxplay /usr/local/bin/uxplay ../UxPlay/build/uxplay "$HOME/Documents/Claude Code/casting app/UxPlay/build/uxplay"; do
        if [ -x "$candidate" ]; then
            UXPLAY="$candidate"
            break
        fi
    done
fi
if [ -n "$UXPLAY" ]; then
    scripts/bundle-receiver.py "$UXPLAY" "$APP/Contents/Resources/receiver"
else
    echo "warning: no uxplay found to package (set UXPLAY=/path/to/uxplay)." >&2
    echo "         The app will look for a uxplay on the Mac it runs on instead." >&2
fi

# The OBS feed's Syphon framework, if the app was built with it (scripts/build-syphon.sh).
# Without Vendor/Syphon.xcframework the app is built without the OBS feed; with it, the app links
# the framework, so one that's missing from it would stop the app opening: say so and stop here.
# (A bare `find` of a missing folder fails, which `set -e` with pipefail turned into a silent stop.)
SYPHON=""
if [ -d Vendor/Syphon.xcframework ]; then
    SYPHON=$(find Vendor/Syphon.xcframework -maxdepth 2 -name Syphon.framework -type d | head -1 || true)
    if [ -z "$SYPHON" ]; then
        echo "error: Vendor/Syphon.xcframework has no Syphon.framework in it; run scripts/build-syphon.sh again." >&2
        exit 1
    fi
else
    echo "note: no Vendor/Syphon.xcframework, so this app has no OBS feed (run scripts/build-syphon.sh for one)." >&2
fi
if [ -n "$SYPHON" ]; then
    mkdir -p "$APP/Contents/Frameworks"
    cp -R "$SYPHON" "$APP/Contents/Frameworks/"
    "${SIGN[@]}" "$APP/Contents/Frameworks/Syphon.framework"
fi

# Licences: Mirror Wall's own (GPLv3, as UxPlay's), and the notices of what it bundles.
cp LICENSE THIRD_PARTY_NOTICES.md "$APP/Contents/Resources/"
# Phone frames drawn from photos of Android phones' fronts (PhoneBezelDrawing.swift).
cp -R Sources/MirrorWall/Resources/Bezels "$APP/Contents/Resources/"
# What's new, shown in About Mirror Wall.
cp CHANGELOG.md "$APP/Contents/Resources/"
if [ -n "$SYPHON" ] && [ -f build/Syphon-Framework/License.txt ]; then
    mkdir -p "$APP/Contents/Resources/licenses/syphon"
    cp build/Syphon-Framework/License.txt "$APP/Contents/Resources/licenses/syphon/"
fi

if [ "$DEVELOPER_ID" = 1 ]; then
    WORK="$(mktemp -d)"
    trap 'rm -rf "$WORK"' EXIT
    BUNDLE_ID=com.justfortonks.mirrorwall
    CAMERA_ID="$BUNDLE_ID.camera-extension"

    # The profile says which team this is, and must allow what the app asks macOS for.
    security cms -D -i "$PROFILE" > "$WORK/profile.plist"
    profile_value() { /usr/libexec/PlistBuddy -c "Print :Entitlements:$1" "$WORK/profile.plist" 2>/dev/null || true; }
    TEAM="$(profile_value com.apple.developer.team-identifier)"
    if [ -z "$TEAM" ]; then
        echo "error: $PROFILE doesn't look like a provisioning profile (no team identifier in it)." >&2
        exit 1
    fi
    if [ "$(profile_value com.apple.application-identifier)" != "$TEAM.$BUNDLE_ID" ]; then
        echo "error: the provisioning profile is for '$(profile_value com.apple.application-identifier)', not $TEAM.$BUNDLE_ID." >&2
        echo "       Make the App ID with exactly that Bundle ID (not a wildcard), then make the profile again." >&2
        exit 1
    fi
    if [ "$(profile_value com.apple.developer.system-extension.install)" != "true" ]; then
        echo "error: the provisioning profile doesn't allow system extensions (the Stage camera)." >&2
        echo "       Turn on the System Extension capability for the App ID, then make the profile again." >&2
        exit 1
    fi
    echo "Developer ID build for team $TEAM"

    # The Stage camera: a camera extension inside the app. Its mach service name has to start with an
    # app group it belongs to; a group that starts with the team needs no registration.
    GROUP="$TEAM.$BUNDLE_ID"
    EXT="$APP/Contents/Library/SystemExtensions/$CAMERA_ID.systemextension"
    mkdir -p "$EXT/Contents/MacOS"
    cp "$CAMERA_BIN" "$EXT/Contents/MacOS/MirrorWallCamera"
    cat > "$EXT/Contents/Info.plist" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleName</key><string>Mirror Wall Stage</string>
    <key>CFBundleDisplayName</key><string>Mirror Wall Stage</string>
    <key>CFBundleIdentifier</key><string>$CAMERA_ID</string>
    <key>CFBundleExecutable</key><string>MirrorWallCamera</string>
    <key>CFBundlePackageType</key><string>SYSX</string>
    <key>CFBundleShortVersionString</key><string>$VERSION</string>
    <key>CFBundleVersion</key><string>$BUILD</string>
    <key>LSMinimumSystemVersion</key><string>14.0</string>
    <key>NSSystemExtensionUsageDescription</key>
    <string>Mirror Wall's Stage camera shows the Stage in Teams, Zoom and other video apps.</string>
    <key>CMIOExtension</key>
    <dict>
        <key>CMIOExtensionMachServiceName</key><string>$GROUP.camera-extension</string>
    </dict>
</dict>
</plist>
PLIST
    cat > "$WORK/camera.entitlements" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>com.apple.security.app-sandbox</key><true/>
    <key>com.apple.security.application-groups</key>
    <array><string>$GROUP</string></array>
</dict>
</plist>
PLIST
    "${SIGN[@]}" --entitlements "$WORK/camera.entitlements" "$EXT"

    # Everything else that runs, signed the same way: the receiver's programs and libraries (made ad hoc
    # by bundle-receiver.py). uxplay and GStreamer's helper may make code at run time, which the hardened
    # runtime only allows when asked.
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
    if [ -d "$APP/Contents/Resources/receiver" ]; then
        while IFS= read -r file; do
            case "$(file -b "$file")" in
                *Mach-O*executable*) "${SIGN[@]}" --entitlements "$WORK/receiver.entitlements" "$file" ;;
                *Mach-O*) "${SIGN[@]}" "$file" ;;
            esac
        done < <(find "$APP/Contents/Resources/receiver" -type f)
    fi

    cp "$PROFILE" "$APP/Contents/embedded.provisionprofile"
    cat > "$WORK/app.entitlements" <<PLIST
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>com.apple.application-identifier</key><string>$TEAM.$BUNDLE_ID</string>
    <key>com.apple.developer.team-identifier</key><string>$TEAM</string>
    <key>com.apple.developer.system-extension.install</key><true/>
    <key>com.apple.security.device.camera</key><true/>
    <key>com.apple.security.cs.disable-library-validation</key><true/>
</dict>
</plist>
PLIST
    "${SIGN[@]}" --entitlements "$WORK/app.entitlements" "$APP"
else
    "${SIGN[@]}" "$APP"
fi
codesign --verify --strict --deep "$APP"
if [ "$SIGN_IDENTITY" != "-" ]; then
    # What macOS remembers permissions by is this "designated requirement". It must name the
    # certificate: if it were only the app's code hash, every build would again be a stranger.
    # (A Developer ID one names Apple's chain and the team, which is as steady.)
    REQUIREMENT="$(codesign -dr - "$APP" 2>&1)"
    if [ "$DEVELOPER_ID" = 1 ]; then
        if ! grep -q 'anchor apple generic' <<<"$REQUIREMENT" || ! grep -q "$TEAM" <<<"$REQUIREMENT"; then
            echo "error: the app was signed, but not as a Developer ID app of team $TEAM:" >&2
            echo "$REQUIREMENT" >&2
            exit 1
        fi
        echo "Signed for distribution (Developer ID, team $TEAM) with certificate $SIGN_IDENTITY"
    else
        # (A Developer ID certificate without a profile, no camera: its requirement names Apple's chain.)
        if ! grep -q 'certificate leaf = H"' <<<"$REQUIREMENT" && ! grep -q 'anchor apple generic' <<<"$REQUIREMENT"; then
            echo "error: the app was signed, but not in a way that names the certificate:" >&2
            echo "$REQUIREMENT" >&2
            exit 1
        fi
        echo "Signed with certificate $SIGN_IDENTITY"
    fi
else
    echo "Signed ad hoc (set MIRRORWALL_SIGN_IDENTITY to sign with a certificate)"
fi
echo "Built $(pwd)/$APP"
