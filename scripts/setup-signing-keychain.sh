#!/bin/bash
# Puts the signing certificate (scripts/make-mac-signing-cert.sh) where scripts/build-app.sh can use
# it: a keychain of its own, made for this run, so nothing of the Mac's own keychains is touched.
#
# Reads MAC_SIGNING_P12_BASE64 and MAC_SIGNING_P12_PASSWORD from the environment. Without them it
# says so and does nothing, and the app is signed ad hoc as before. With them it sets
# MIRRORWALL_SIGN_IDENTITY (the certificate's SHA-1) and MIRRORWALL_SIGN_KEYCHAIN, in $GITHUB_ENV
# when that exists (the Release workflow), otherwise as `export` lines on standard output.
#
# With a Developer ID Application certificate (a paid Apple Developer account; its secrets are
# MAC_DEVELOPER_ID_P12_BASE64 and MAC_DEVELOPER_ID_P12_PASSWORD, used instead of the two above when they
# exist) it also sets MIRRORWALL_DEVELOPER_ID=1 (the hardened-runtime build, scripts/build-app.sh) and
# sets up what Apple's notarization needs, from more secrets:
#   MAC_NOTARY_KEY_BASE64             the App Store Connect API key (base64 of AuthKey_XXXX.p8)
#   MAC_NOTARY_KEY_ID, MAC_NOTARY_ISSUER_ID
# and sets MIRRORWALL_NOTARY_KEY, _KEY_ID and _ISSUER the same way (scripts/notarize.sh). Without them a
# Developer ID build is signed but not notarized.
# Pass the folder to keep the keychain in as $1 (default: a new temporary folder). Under GitHub Actions the
# keychain is also put on the search list, which codesign needs to find the certificate.
set -euo pipefail

# A Developer ID certificate has secrets of its own, so branches that still expect the self-made one
# keep working with theirs; where both exist, this one wins.
if [ -n "${MAC_DEVELOPER_ID_P12_BASE64:-}" ]; then
    MAC_SIGNING_P12_BASE64="$MAC_DEVELOPER_ID_P12_BASE64"
    MAC_SIGNING_P12_PASSWORD="${MAC_DEVELOPER_ID_P12_PASSWORD:-}"
fi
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

# Sets a variable for the steps after this one (GitHub Actions) or prints an `export` line.
emit() {
    if [ -n "${GITHUB_ENV:-}" ]; then
        echo "$1=$2" >> "$GITHUB_ENV"
    else
        echo "export $1='$2'"
    fi
}

emit MIRRORWALL_SIGN_IDENTITY "$IDENTITY"
emit MIRRORWALL_SIGN_KEYCHAIN "$KEYCHAIN"

NAME="$(security find-identity -p codesigning "$KEYCHAIN" | sed -n 's/^ *1) [0-9A-Fa-f]* "\(.*\)".*/\1/p' | head -1)"
case "$NAME" in
"Developer ID Application:"*)
    echo "That's a Developer ID Application certificate: $NAME" >&2
    # Its chain ends at Apple's root, which macOS has; the one in between may not be in this keychain.
    if ! security find-identity -v -p codesigning "$KEYCHAIN" | grep -q "$IDENTITY"; then
        curl -fsSL https://www.apple.com/certificateauthority/DeveloperIDG2CA.cer -o "$DIR/DeveloperIDG2CA.cer"
        security import "$DIR/DeveloperIDG2CA.cer" -k "$KEYCHAIN" >/dev/null || true
        rm -f "$DIR/DeveloperIDG2CA.cer"
    fi
    emit MIRRORWALL_DEVELOPER_ID 1
    if [ -n "${MAC_NOTARY_KEY_BASE64:-}" ] && [ -n "${MAC_NOTARY_KEY_ID:-}" ] && [ -n "${MAC_NOTARY_ISSUER_ID:-}" ]; then
        printf '%s' "$MAC_NOTARY_KEY_BASE64" | base64 -D > "$DIR/notary-key.p8"
        chmod 600 "$DIR/notary-key.p8"
        emit MIRRORWALL_NOTARY_KEY "$DIR/notary-key.p8"
        emit MIRRORWALL_NOTARY_KEY_ID "$MAC_NOTARY_KEY_ID"
        emit MIRRORWALL_NOTARY_ISSUER "$MAC_NOTARY_ISSUER_ID"
    else
        echo "note: no MAC_NOTARY_* secrets, so this build isn't notarized." >&2
    fi
    ;;
*)
    if [ -n "${MAC_NOTARY_KEY_BASE64:-}" ]; then
        echo "note: the certificate isn't a Developer ID Application one, so the notarization key is left unused." >&2
    fi
    ;;
esac
