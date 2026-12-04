#!/bin/bash
# Makes the certificate Mirror Wall's Mac builds are signed with, and what to put in GitHub for it.
#
# Run it once, on a Mac. The certificate is self-made and free: macOS doesn't vouch for it (the app
# still needs "Open Anyway" the first time, as before), but every build signed with it looks like
# the same app to macOS, so Screen Recording, Camera and the like stay allowed across updates.
# (Ad-hoc builds are each a stranger to macOS: its permission list keeps the old build's entry.)
#
#   scripts/make-mac-signing-cert.sh [folder]
#
# The folder (default: "Mirror Wall signing" on the Desktop) gets three files:
#   mirror-wall-signing.p12       the certificate and its private key. Keep a copy somewhere safe
#                                 (a password manager): lose it and the next certificate is a new
#                                 identity, so macOS asks for permissions once more.
#   MAC_SIGNING_P12_BASE64.txt    for the GitHub secret MAC_SIGNING_P12_BASE64 (also on the clipboard)
#   MAC_SIGNING_P12_PASSWORD.txt  for the GitHub secret MAC_SIGNING_P12_PASSWORD
# Add the two secrets under the repository's Settings > Secrets and variables > Actions, then delete
# the two .txt files. Nothing here is printed, so nothing lands in a terminal log.
set -euo pipefail

# macOS's own openssl (LibreSSL) writes a .p12 that `security import` reads on every macOS version.
OPENSSL=/usr/bin/openssl
if [ ! -x "$OPENSSL" ]; then
    echo "error: $OPENSSL not found; this script is for a Mac." >&2
    exit 1
fi

OUT="${1:-$HOME/Desktop/Mirror Wall signing}"
if [ -e "$OUT/mirror-wall-signing.p12" ]; then
    echo "error: $OUT already has a certificate; move it away first (a new one is a new identity)." >&2
    exit 1
fi
mkdir -p "$OUT"
chmod 700 "$OUT"

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

cat > "$WORK/openssl.cnf" <<'CNF'
[req]
distinguished_name = dn
x509_extensions = ext
prompt = no
[dn]
CN = Mirror Wall Signing
[ext]
basicConstraints = critical,CA:false
keyUsage = critical,digitalSignature
extendedKeyUsage = critical,codeSigning
subjectKeyIdentifier = hash
CNF

# Twenty years: the certificate is only a stable name for the app, not a promise from anyone.
"$OPENSSL" req -x509 -newkey rsa:2048 -nodes -days 7300 -config "$WORK/openssl.cnf" \
    -keyout "$WORK/key.pem" -out "$WORK/cert.pem" 2>/dev/null

PASSWORD="$("$OPENSSL" rand -hex 16)"
"$OPENSSL" pkcs12 -export -name "Mirror Wall Signing" -inkey "$WORK/key.pem" -in "$WORK/cert.pem" \
    -out "$OUT/mirror-wall-signing.p12" -passout "pass:$PASSWORD"

base64 -i "$OUT/mirror-wall-signing.p12" | tr -d '\n' > "$OUT/MAC_SIGNING_P12_BASE64.txt"
printf '%s' "$PASSWORD" > "$OUT/MAC_SIGNING_P12_PASSWORD.txt"
chmod 600 "$OUT"/*

if command -v pbcopy >/dev/null; then pbcopy < "$OUT/MAC_SIGNING_P12_BASE64.txt"; fi

FINGERPRINT="$("$OPENSSL" x509 -in "$WORK/cert.pem" -noout -fingerprint -sha1 | cut -d= -f2)"
echo "Made the certificate in: $OUT"
echo "Its SHA-1 fingerprint (not secret): $FINGERPRINT"
