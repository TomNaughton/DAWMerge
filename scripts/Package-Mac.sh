#!/bin/bash
# Run on a native Mac. A production run requires both credentials up front.
set -euo pipefail
repo=$(cd "$(dirname "$0")/.." && pwd)
out="$repo/artifacts/desktop"
case "$(uname -sm)" in
  "Darwin arm64") rid=osx-arm64 ;;
  "Darwin x86_64") rid=osx-x64 ;;
  *) echo 'A Mac is required for signing and Gatekeeper checks.' >&2; exit 1 ;;
esac
mode=$1
case "$mode" in
  test) identity=- ;;
  release)
    identity=$DAWMERGE_DEVELOPER_ID
    [[ "$identity" == 'Developer ID Application: '* && -n "$DAWMERGE_NOTARY_PROFILE" ]] || exit 1 ;;
  *) echo 'Choose test or release.' >&2; exit 1 ;;
esac
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
tar -xzf "$out/$rid-standalone.tar.gz" -C "$work"
folder="$work/$rid"
app="$folder/DAWMerge.app"
exe="$app/Contents/MacOS/DAWMerge.Desktop"
plutil -lint "$app/Contents/Info.plist"
lipo "$exe" -verify_arch "$(uname -m)"
if [[ "$mode" == release ]]; then
    codesign --force --options runtime --timestamp --entitlements "$repo/scripts/desktop.entitlements" --sign "$identity" "$app"
    ditto -c -k --keepParent "$app" "$work/app.zip"
    xcrun notarytool submit "$work/app.zip" --keychain-profile "$DAWMERGE_NOTARY_PROFILE" --wait
    xcrun stapler staple "$app"
    xcrun stapler validate "$app"
    spctl --assess --type execute --verbose "$app"
else
    codesign --force --sign - "$app"
fi
codesign --verify --deep --strict --verbose=2 "$app"
python3 -c 'import subprocess,sys; subprocess.run([sys.argv[1],"--window-check"], check=True, timeout=60)' "$exe"
ln -s /Applications "$folder/Applications"
image="$work/DAWMerge.dmg"
hdiutil create -fs HFS+ -volname DAWMerge -srcfolder "$folder" -format UDZO "$image"
if [[ "$mode" == release ]]; then
    codesign --sign "$identity" --timestamp "$image"
    xcrun notarytool submit "$image" --keychain-profile "$DAWMERGE_NOTARY_PROFILE" --wait
    xcrun stapler staple "$image"
    xcrun stapler validate "$image"
    spctl --assess --type open --context context:primary-signature "$image"
fi
hdiutil verify "$image"
mv "$image" "$out/DAWMerge-$rid-$mode.dmg"
