#!/bin/sh
# Build a Debian desktop package from the exact portable payload.
set -eu
root=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
out=${1:-"$root/artifacts/desktop"}
version=$(sed -n 's|.*<Version>\([0-9.]*\)</Version>.*|\1|p' "$root/Directory.Build.props" | tr -d '\r')
test -n "$version"
stage=$(mktemp -d)
trap 'rm -rf -- "$stage"' EXIT
tar -xzf "$out/linux-x64-standalone.tar.gz" -C "$stage"
bin="$stage/linux-x64"
pkg="$stage/package"
mkdir -p "$pkg/DEBIAN" "$pkg/usr/lib/dawmerge" "$pkg/usr/share/applications" "$pkg/usr/share/doc/dawmerge" "$pkg/usr/share/icons/hicolor/scalable/apps"
install -m755 "$bin/DAWMerge.Desktop" "$pkg/usr/lib/dawmerge/DAWMerge.Desktop"
install -m644 "$root/site/mark.svg" "$pkg/usr/share/icons/hicolor/scalable/apps/dawmerge.svg"
install -m644 "$bin/LICENSE" "$pkg/usr/share/doc/dawmerge/copyright"
install -m644 "$bin/NOTICE" "$bin/THIRD_PARTY_NOTICES.md" "$bin/DESKTOP.md" "$pkg/usr/share/doc/dawmerge/"
cat > "$pkg/DEBIAN/control" <<EOF
Package: dawmerge
Version: $version
Architecture: amd64
Maintainer: Tom Naughton <TomNaughton@users.noreply.github.com>
Section: sound
Priority: optional
Depends: libc6 (>= 2.35), libgcc-s1, libstdc++6, zlib1g, libicu72 | libicu74 | libicu76 | libicu78, libssl3 | libssl3t64, libwebkit2gtk-4.1-0 (>= 2.40), libgtk-3-0 | libgtk-3-0t64
Suggests: git, git-lfs
Description: Three-way merge editor for music projects
 Review, combine and verify Ableton Live, REAPER and DAWproject edits locally.
EOF
cat > "$pkg/usr/share/applications/dawmerge.desktop" <<EOF
[Desktop Entry]
Type=Application
Name=DAWMerge
Comment=Review and merge music projects
Exec=/usr/lib/dawmerge/DAWMerge.Desktop
Icon=dawmerge
Terminal=false
Categories=AudioVideo;Audio;
StartupNotify=false
EOF
desktop-file-validate "$pkg/usr/share/applications/dawmerge.desktop"
dpkg-deb --root-owner-group -Zgzip -z3 --build "$pkg" "$stage/dawmerge.deb"
install -m644 "$stage/dawmerge.deb" "$out/dawmerge_${version}_amd64.deb.tmp"
mv "$out/dawmerge_${version}_amd64.deb.tmp" "$out/dawmerge_${version}_amd64.deb"
