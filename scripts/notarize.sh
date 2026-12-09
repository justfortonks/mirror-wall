#!/bin/bash
# Has Apple check a build and, once it passes, attaches Apple's approval to it ("staples" it), so
# macOS opens Mirror Wall without any "Open Anyway" and even with no internet.
#
#   scripts/notarize.sh MirrorWall.app     (zipped for Apple, then stapled)
#   scripts/notarize.sh MirrorWall.dmg
#
# Needs an App Store Connect API key (Users and Access > Integrations > App Store Connect API, a team
# key with the Developer role):
#   MIRRORWALL_NOTARY_KEY      the path of its AuthKey_XXXXXXXXXX.p8 file
#   MIRRORWALL_NOTARY_KEY_ID   its Key ID
#   MIRRORWALL_NOTARY_ISSUER   the Issuer ID shown above the keys
# (scripts/setup-signing-keychain.sh sets these from the MAC_NOTARY_* secrets.) Without them this says
# so and does nothing, so builds without Apple's credentials still work. The thing being notarized
# must already be signed with a Developer ID certificate, the hardened runtime and a secure
# timestamp: scripts/build-app.sh does that when it's given a provisioning profile.
set -euo pipefail

TARGET="${1:?usage: scripts/notarize.sh MirrorWall.app|MirrorWall.dmg}"
if [ -z "${MIRRORWALL_NOTARY_KEY:-}" ] || [ -z "${MIRRORWALL_NOTARY_KEY_ID:-}" ] || [ -z "${MIRRORWALL_NOTARY_ISSUER:-}" ]; then
    echo "note: no notarization credentials (MIRRORWALL_NOTARY_*), so $TARGET isn't notarized (macOS will ask for 'Open Anyway')." >&2
    exit 0
fi
AUTH=(--key "$MIRRORWALL_NOTARY_KEY" --key-id "$MIRRORWALL_NOTARY_KEY_ID" --issuer "$MIRRORWALL_NOTARY_ISSUER")

UPLOAD="$TARGET"
if [ -d "$TARGET" ]; then
    WORK="$(mktemp -d)"
    trap 'rm -rf "$WORK"' EXIT
    UPLOAD="$WORK/$(basename "$TARGET" .app).zip"
    ditto -c -k --keepParent "$TARGET" "$UPLOAD"
fi

echo "Sending $TARGET to Apple's notary service (a few minutes)..."
RESULT=""
for attempt in 1 2 3; do
    if RESULT="$(xcrun notarytool submit "$UPLOAD" "${AUTH[@]}" --wait --timeout 45m --output-format json 2>&1)"; then
        break
    fi
    echo "notarytool failed (attempt $attempt): $RESULT" >&2
    # A verdict of "Invalid" comes back as a failure too, with its id: that's not worth another try.
    if grep -q '"status" *: *"Invalid"' <<<"$RESULT"; then break; fi
    sleep 20
done

field() { /usr/bin/python3 -c 'import json,sys
try:
    print(json.loads(sys.stdin.read()).get(sys.argv[1], ""))
except Exception:
    print("")' "$1"; }
STATUS="$(field status <<<"$RESULT")"
ID="$(field id <<<"$RESULT")"
echo "Apple's answer for $TARGET: ${STATUS:-none} (submission ${ID:-unknown})"
if [ "$STATUS" != "Accepted" ]; then
    if [ -n "$ID" ]; then xcrun notarytool log "$ID" "${AUTH[@]}" || true; fi
    echo "error: Apple didn't accept $TARGET; its log is above." >&2
    exit 1
fi

xcrun stapler staple "$TARGET"
xcrun stapler validate "$TARGET"
