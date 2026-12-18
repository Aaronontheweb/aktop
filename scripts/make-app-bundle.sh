#!/usr/bin/env bash
set -euo pipefail

fail() { printf 'aktop: %s\n' "$*" >&2; exit 1; }

[[ $# == 3 ]] || fail 'Usage: make-app-bundle.sh <publish-dir> <out-dir> <version>'
publish_dir=$(cd -- "$1" && pwd -P)
version=$3
[[ -f $publish_dir/aktop && -x $publish_dir/aktop ]] || fail "No executable aktop in $publish_dir."
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || fail 'Use a numeric bundle version (major.minor.patch).'
script_dir=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
mkdir -p -- "$2"
out_dir=$(cd -- "$2" && pwd -P)
destination=$out_dir/aktop.app
if [[ -e $destination || -L $destination ]]; then
    [[ ! -L $destination && -f $destination/Contents/MacOS/aktop ]] ||
        fail "$destination is not an aktop bundle."
fi

work=$(mktemp -d "$out_dir/.aktop-bundle.XXXXXXXX")
cleanup() {
    if [[ -d $work/previous && ! -e $destination && ! -L $destination ]]; then
        mv -- "$work/previous" "$destination" || return
    fi
    rm -rf -- "$work"
}
trap cleanup EXIT

bundle=$work/aktop.app
macos=$bundle/Contents/MacOS
resources=$bundle/Contents/Resources
mkdir -p -- "$macos" "$resources"
install -m 755 "$publish_dir/aktop" "$macos/"
# macOS publishes dylibs beside the executable. Also accept ELF library names for a Linux dry run.
shopt -s nullglob
for library in "$publish_dir"/*.dylib "$publish_dir"/*.so "$publish_dir"/*.so.*; do
    cp -pL -- "$library" "$macos/"
done
install -m 644 "$script_dir/../assets/icon/aktop.icns" "$resources/"

cat > "$bundle/Contents/Info.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
    <key>CFBundleExecutable</key>
    <string>aktop</string>
    <key>CFBundleIdentifier</key>
    <string>io.github.aaronontheweb.aktop</string>
    <key>CFBundleName</key>
    <string>aktop</string>
    <key>CFBundleDisplayName</key>
    <string>aktop</string>
    <key>CFBundleIconFile</key>
    <string>aktop</string>
    <key>CFBundlePackageType</key>
    <string>APPL</string>
    <key>CFBundleShortVersionString</key>
    <string>$version</string>
    <key>CFBundleVersion</key>
    <string>$version</string>
    <key>LSMinimumSystemVersion</key>
    <string>15.0</string>
    <key>NSHighResolutionCapable</key>
    <true/>
    <key>LSApplicationCategoryType</key>
    <string>public.app-category.utilities</string>
</dict>
</plist>
EOF

if command -v codesign >/dev/null; then
    codesign --force --deep --sign - "$bundle"
else
    printf 'codesign is unavailable. Skipped signing.\n'
fi

if [[ -d $destination ]]; then
    mv -- "$destination" "$work/previous"
fi
mv -- "$bundle" "$destination"
printf 'Built %s\n' "$destination"
