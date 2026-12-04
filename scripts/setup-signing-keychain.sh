#!/bin/bash
# Puts the signing certificate (scripts/make-mac-signing-cert.sh) where scripts/build-app.sh can use
# it: a keychain of its own, made for this run, so nothing of the Mac's own keychains is touched.
#
# Reads MAC_SIGNING_P12_BASE64 and MAC_SIGNING_P12_PASSWORD from the environment. Without them it
# says so and does nothing, and the app is signed ad hoc as before. With them it sets
# MIRRORWALL_SIGN_IDENTITY (the certificate's SHA-1) and MIRRORWALL_SIGN_KEYCHAIN, in $GITHUB_ENV
# when that exists (the Release workflow), otherwise as `export` lines on standard output.
# Pass the folder to keep the keychain in as $1 (default: a new temporary folder). Under GitHub Actions the
# keychain is also put on the search list, which codesign needs to find the certificate.
set -euo pipefail

if [ -z "${MAC_SIGNING_P12_BASE64:-}" ]; then
    echo "note: no MAC_SIGNING_P12_BASE64, so this build is signed ad hoc (macOS will ask for permissions again after updating)." >&2
    exit 0
fi
: "${MAC_SIGNING_P12_PASSWORD:?MAC_SIGNING_P12_PASSWORD is needed with MAC_SIGNING_P12_BASE64}"

DIR="${1:-$(mktemp -d)}"
mkdir -p "$DIR"
KEYCHAIN="$DIR/mirrorwall-signing.keychain-db"
KEYCHAIN_PASSWORD="$(uuidgen)"

printf '%s' "$MAC_SIGNING_P12_BASE64" | base64 -D > "$DIR/signing.p12"
security create-keychain -p "$KEYCHAIN_PASSWORD" "$KEYCHAIN"
# No lock timeout: a build can take a while.
security set-keychain-settings "$KEYCHAIN"
security unlock-keychain -p "$KEYCHAIN_PASSWORD" "$KEYCHAIN"
security import "$DIR/signing.p12" -k "$KEYCHAIN" -P "$MAC_SIGNING_P12_PASSWORD" -T /usr/bin/codesign >/dev/null
# Lets codesign use the key without a dialog no one is there to click.
security set-key-partition-list -S apple-tool:,apple: -s -k "$KEYCHAIN_PASSWORD" "$KEYCHAIN" >/dev/null
rm -f "$DIR/signing.p12"

# codesign only finds a self-made certificate in a keychain that's on the search list (tried on a GitHub
# Mac: looking only in this keychain said "no identity found"). On a build machine that's fine to do;
# on someone's own Mac it would change their keychain list, so it's left alone there.
if [ -n "${GITHUB_ENV:-}" ]; then
    # shellcheck disable=SC2046
    security list-keychains -d user -s "$KEYCHAIN" $(security list-keychains -d user | tr -d '"')
fi

# Not "find-identity -v": that lists only certificates macOS trusts, and this one is self-made.
IDENTITY="$(security find-identity -p codesigning "$KEYCHAIN" | awk '/^ *1\)/ {print $2; exit}')"
if [ -z "$IDENTITY" ]; then
    echo "error: the signing certificate has no usable key; make it again with scripts/make-mac-signing-cert.sh." >&2
    exit 1
fi
echo "Signing builds with certificate $IDENTITY" >&2

if [ -n "${GITHUB_ENV:-}" ]; then
    {
        echo "MIRRORWALL_SIGN_IDENTITY=$IDENTITY"
        echo "MIRRORWALL_SIGN_KEYCHAIN=$KEYCHAIN"
    } >> "$GITHUB_ENV"
else
    echo "export MIRRORWALL_SIGN_IDENTITY='$IDENTITY'"
    echo "export MIRRORWALL_SIGN_KEYCHAIN='$KEYCHAIN'"
fi
