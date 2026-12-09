#!/bin/bash
# Step 2: turns what Apple gave you into the GitHub secrets Mirror Wall's Mac builds are signed and
# notarized with. Run it on the Mac that ran scripts/make-developer-id-request.sh.
#
#   scripts/make-developer-id-secrets.sh --certificate developerID_application.cer \
#       --profile Mirror_Wall.provisionprofile --notary-key AuthKey_ABC123DEF4.p8 [--folder folder]
#
# --certificate  the Developer ID Application certificate downloaded from developer.apple.com
# --profile      the Developer ID provisioning profile for com.justfortonks.mirrorwall
# --notary-key   the App Store Connect API key file
# The folder (default: "Mirror Wall Developer ID" on the Desktop, where the request made its key) gets
# one .txt file per secret, named after it, to paste into the repository's Settings > Secrets and
# variables > Actions. The certificate's one is also put on the clipboard. Delete the .txt files after;
# keep developer-id.p12 and its password somewhere safe (a password manager). Secrets that hold a key
# ID or an issuer ID aren't made here: copy those two from App Store Connect by hand.
# Nothing secret is printed.
set -euo pipefail

OPENSSL=/usr/bin/openssl
CERT="" PROFILE="" NOTARY_KEY="" OUT="$HOME/Desktop/Mirror Wall Developer ID"
while [ $# -gt 0 ]; do
    case "$1" in
        --certificate) CERT="$2"; shift 2 ;;
        --profile) PROFILE="$2"; shift 2 ;;
        --notary-key) NOTARY_KEY="$2"; shift 2 ;;
        --folder) OUT="$2"; shift 2 ;;
        *) echo "error: unknown option $1" >&2; exit 1 ;;
    esac
done
if [ -z "$CERT" ] || [ -z "$PROFILE" ] || [ -z "$NOTARY_KEY" ]; then
    echo "usage: $0 --certificate <.cer> --profile <.provisionprofile> --notary-key <AuthKey_*.p8> [--folder <folder>]" >&2
    exit 1
fi
for file in "$CERT" "$PROFILE" "$NOTARY_KEY" "$OUT/developer-id.key"; do
    [ -f "$file" ] || { echo "error: $file not found." >&2; exit 1; }
done

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

# What the profile says, checked first so a wrong one is found now and not in a build.
security cms -D -i "$PROFILE" > "$WORK/profile.plist"
TEAM="$(/usr/libexec/PlistBuddy -c 'Print :Entitlements:com.apple.developer.team-identifier' "$WORK/profile.plist")"
APPID="$(/usr/libexec/PlistBuddy -c 'Print :Entitlements:com.apple.application-identifier' "$WORK/profile.plist")"
SYSEXT="$(/usr/libexec/PlistBuddy -c 'Print :Entitlements:com.apple.developer.system-extension.install' "$WORK/profile.plist" 2>/dev/null || echo missing)"
echo "Team: $TEAM"
echo "Profile is for: $APPID (should be $TEAM.com.justfortonks.mirrorwall)"
echo "Profile allows system extensions: $SYSEXT (should be true)"
if [ "$APPID" != "$TEAM.com.justfortonks.mirrorwall" ] || [ "$SYSEXT" != "true" ]; then
    echo "error: that profile won't do. It must be for the App ID com.justfortonks.mirrorwall with the System Extension capability." >&2
    exit 1
fi

# Apple sends the certificate as DER; the p12 carries it, its key and the Apple certificate in between.
"$OPENSSL" x509 -inform der -in "$CERT" -out "$WORK/cert.pem" 2>/dev/null || cp "$CERT" "$WORK/cert.pem"
SUBJECT="$("$OPENSSL" x509 -in "$WORK/cert.pem" -noout -subject)"
if ! grep -q "Developer ID Application" <<<"$SUBJECT"; then
    echo "error: that certificate isn't a 'Developer ID Application' one ($SUBJECT)." >&2
    echo "       On developer.apple.com, make one under Certificates › + › Developer ID Application." >&2
    exit 1
fi
# The certificate must belong to the key from the request.
CERT_KEY="$("$OPENSSL" x509 -in "$WORK/cert.pem" -noout -pubkey | "$OPENSSL" md5)"
KEY_KEY="$("$OPENSSL" pkey -in "$OUT/developer-id.key" -pubout 2>/dev/null | "$OPENSSL" md5)"
if [ "$CERT_KEY" != "$KEY_KEY" ]; then
    echo "error: that certificate was made from a different request than the key in $OUT." >&2
    exit 1
fi
curl -fsSL https://www.apple.com/certificateauthority/DeveloperIDG2CA.cer -o "$WORK/ca.cer"
"$OPENSSL" x509 -inform der -in "$WORK/ca.cer" -out "$WORK/ca.pem"

PASSWORD="$("$OPENSSL" rand -hex 16)"
"$OPENSSL" pkcs12 -export -name "Mirror Wall Developer ID" -inkey "$OUT/developer-id.key" -in "$WORK/cert.pem" \
    -certfile "$WORK/ca.pem" -out "$OUT/developer-id.p12" -passout "pass:$PASSWORD"

base64 -i "$OUT/developer-id.p12" | tr -d '\n' > "$OUT/MAC_DEVELOPER_ID_P12_BASE64.txt"
printf '%s' "$PASSWORD" > "$OUT/MAC_DEVELOPER_ID_P12_PASSWORD.txt"
base64 -i "$PROFILE" | tr -d '\n' > "$OUT/MAC_PROVISIONING_PROFILE_BASE64.txt"
base64 -i "$NOTARY_KEY" | tr -d '\n' > "$OUT/MAC_NOTARY_KEY_BASE64.txt"
find "$OUT" -maxdepth 1 -type f -exec chmod 600 {} +
if command -v pbcopy >/dev/null; then pbcopy < "$OUT/MAC_DEVELOPER_ID_P12_BASE64.txt"; fi

echo "Made the secret files in: $OUT"
echo "Certificate: $SUBJECT"
echo "Secrets to add: MAC_DEVELOPER_ID_P12_BASE64, MAC_DEVELOPER_ID_P12_PASSWORD, MAC_PROVISIONING_PROFILE_BASE64, MAC_NOTARY_KEY_BASE64, plus MAC_NOTARY_KEY_ID and MAC_NOTARY_ISSUER_ID typed in by hand."
