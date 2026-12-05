#!/bin/bash
set -euo pipefail
umask 077
ipad_dir=$(cd "$(dirname "$0")" && pwd -P)
repo_dir=$(dirname "$ipad_dir")
build="$repo_dir/CineAdaptBuild"
marker="$build/.cineapt-generated-v1"
output="$build/iPadOS"
for path in "$build" "$output" "$output/DerivedData"; do
    if [[ -L "$path" ]]; then
        echo "Refusing symbolic build directory: $path" >&2
        exit 1
    fi
done
if [[ -e "$build" ]]; then
    if [[ ! -f "$marker" || -L "$marker" ]] || ! /usr/bin/grep -qxF "$repo_dir" "$marker"; then
        echo "CineAdaptBuild is missing this project's build marker." >&2
        exit 1
    fi
else
    mkdir -m 700 "$build"
    printf '%s\n' "$repo_dir" > "$marker"
fi
mkdir -p "$output"
/bin/bash "$ipad_dir/prepare-reader.sh" iphoneos
/usr/bin/xcodebuild -project "$ipad_dir/CineAdapt-iPad.xcodeproj" -scheme CineAdapt-iPad \
    -configuration Release -destination 'generic/platform=iOS' -derivedDataPath "$output/DerivedData" \
    CODE_SIGNING_ALLOWED=NO build
stage=$(/usr/bin/mktemp -d "$output/ipa-stage.XXXXXX")
trap '/bin/rm -rf -- "$stage"' EXIT
app="$output/DerivedData/Build/Products/Release-iphoneos/CineAdapt-iPad.app"
reader="$app/Extensions/MatroskaReader.appex"
test -x "$app/CineAdapt-iPad" && test -x "$reader/MatroskaReader"
/usr/bin/lipo "$app/CineAdapt-iPad" -verify_arch arm64
/usr/bin/lipo "$reader/MatroskaReader" -verify_arch arm64
point=$(/usr/libexec/PlistBuddy -c 'Print :EXAppExtensionAttributes:EXExtensionPointIdentifier' "$reader/Info.plist")
if [[ "$point" != local.cineapt.ipad.MatroskaReader ]]; then
    echo "The reader extension is missing its host binding." >&2
    exit 1
fi
mkdir "$stage/Payload"
/usr/bin/ditto "$app" "$stage/Payload/CineAdapt-iPad.app"
(cd "$stage" && /usr/bin/zip -q -r CineAdapt-iPad-unsigned.ipa Payload)
/usr/bin/unzip -tq "$stage/CineAdapt-iPad-unsigned.ipa"
/bin/mv -f "$stage/CineAdapt-iPad-unsigned.ipa" "$output/CineAdapt-iPad-unsigned.ipa"
printf '\nUnsigned IPA: %s\n' "$output/CineAdapt-iPad-unsigned.ipa"
