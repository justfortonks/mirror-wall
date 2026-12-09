#!/bin/bash
# Builds MirrorWall.app and packs it into MirrorWall.dmg, a disk image to copy to another Mac:
# open it there and drag Mirror Wall to Applications.
#
# For a Developer ID build (scripts/build-app.sh: MIRRORWALL_PROVISIONING_PROFILE) with Apple's
# credentials (scripts/notarize.sh: MIRRORWALL_NOTARY_*), the app and then the disk image are
# also notarized and stapled, so macOS opens them without "Open Anyway".
set -euo pipefail
cd "$(dirname "$0")/.."

scripts/build-app.sh
if [ ! -x MirrorWall.app/Contents/Resources/receiver/bin/uxplay ]; then
    echo "error: MirrorWall.app has no uxplay inside, so it wouldn't work on another Mac." >&2
    exit 1
fi

NOTARIZE=0
if [ -n "${MIRRORWALL_PROVISIONING_PROFILE:-}" ] && [ -n "${MIRRORWALL_NOTARY_KEY:-}" ]; then NOTARIZE=1; fi
if [ "$NOTARIZE" = 1 ]; then scripts/notarize.sh MirrorWall.app; fi

STAGING="$(mktemp -d)"
trap 'rm -rf "$STAGING"' EXIT
ditto MirrorWall.app "$STAGING/Mirror Wall.app"
ln -s /Applications "$STAGING/Applications"
cp THIRD_PARTY_NOTICES.md "$STAGING/Licenses and Source Code.txt"

rm -f MirrorWall.dmg
hdiutil create -quiet -volname "Mirror Wall" -srcfolder "$STAGING" -format UDZO MirrorWall.dmg
if [ -n "${MIRRORWALL_PROVISIONING_PROFILE:-}" ]; then
    DMG_SIGN=(codesign --force --sign "${MIRRORWALL_SIGN_IDENTITY:?a Developer ID build needs MIRRORWALL_SIGN_IDENTITY}" --timestamp)
    if [ -n "${MIRRORWALL_SIGN_KEYCHAIN:-}" ]; then DMG_SIGN+=(--keychain "$MIRRORWALL_SIGN_KEYCHAIN"); fi
    "${DMG_SIGN[@]}" MirrorWall.dmg
fi
if [ "$NOTARIZE" = 1 ]; then scripts/notarize.sh MirrorWall.dmg; fi
echo "Built $(pwd)/MirrorWall.dmg ($(du -h MirrorWall.dmg | cut -f1 | tr -d ' '))"
