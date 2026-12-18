#!/bin/sh
# Turns a `dotnet publish` of Desktop/ into an ad-hoc signed RipSort.app, zipped.
# Runs on macOS (sips, iconutil, codesign, ditto). Usage: bundle.sh <publish folder> <version> <zip name>
set -eu
publish=$1
version=$2
zip=$3
here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../.." && pwd)
work=$(mktemp -d)
app="$work/RipSort.app"

mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
cp -R "$publish"/. "$app/Contents/MacOS/"
sed "s/VERSION/$version/g" "$here/Info.plist" > "$app/Contents/Info.plist"

# The icon set, scaled from the 256 px logo.
iconset="$work/RipSort.iconset"
mkdir "$iconset"
for size in 16 32 128 256; do
    sips -z $size $size "$root/assets/DiscLogoSmall.png" --out "$iconset/icon_${size}x${size}.png" > /dev/null
    double=$((size * 2))
    if [ $double -le 256 ]; then
        sips -z $double $double "$root/assets/DiscLogoSmall.png" --out "$iconset/icon_${size}x${size}@2x.png" > /dev/null
    fi
done
iconutil -c icns "$iconset" -o "$app/Contents/Resources/RipSort.icns"

# Ad-hoc signature: Apple Silicon refuses unsigned code. Without a Developer ID, Gatekeeper
# still asks the user to allow the app once (see the README).
codesign --force --deep --sign - "$app"
codesign --verify --deep --strict "$app"

ditto -c -k --keepParent "$app" "$zip"
rm -rf "$work"
echo "$zip"
