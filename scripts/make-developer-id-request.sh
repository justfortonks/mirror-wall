#!/bin/bash
# Step 1 of switching Mirror Wall's Mac builds to Apple's Developer ID: makes the certificate request
# (a "CSR") to upload to developer.apple.com, and the private key it belongs to. Run it once, on a Mac.
#
#   scripts/make-developer-id-request.sh [folder]
#
# The folder (default: "Mirror Wall Developer ID" on the Desktop) gets:
#   CertificateSigningRequest.certSigningRequest   upload this at developer.apple.com › Certificates
#   developer-id.key                               the private key. Keep it: Apple's certificate is useless
#                                                  without it, and scripts/make-developer-id-secrets.sh needs it.
# Nothing here is printed except where the files are.
set -euo pipefail

OPENSSL=/usr/bin/openssl
if [ ! -x "$OPENSSL" ]; then
    echo "error: $OPENSSL not found; this script is for a Mac." >&2
    exit 1
fi

OUT="${1:-$HOME/Desktop/Mirror Wall Developer ID}"
if [ -e "$OUT/developer-id.key" ]; then
    echo "error: $OUT already has a request and key; use them, or move them away first." >&2
    exit 1
fi
mkdir -p "$OUT"
chmod 700 "$OUT"

"$OPENSSL" req -new -newkey rsa:2048 -nodes -keyout "$OUT/developer-id.key" \
    -out "$OUT/CertificateSigningRequest.certSigningRequest" \
    -subj "/CN=Mirror Wall Developer ID" 2>/dev/null
chmod 600 "$OUT/developer-id.key"

echo "Made the request in: $OUT"
echo "Upload CertificateSigningRequest.certSigningRequest to Apple, and keep developer-id.key."
