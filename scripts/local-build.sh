#!/bin/bash
set -euo pipefail
cd "$(dirname "$0")/.."
source scripts/ffmpeg-build-settings.sh
root=$(pwd -P)
build="$root/CineAdaptBuild"
marker="$build/.cineapt-generated-v1"
case "${1:-}" in app|app-universal|check|clean|fetch-converter) ;; *) exit 64 ;; esac
if [[ -L "$build" ]]; then echo "Refusing symbolic build directory." >&2; exit 1; fi
if [[ -e "$build" ]]; then
    if [[ ! -f "$marker" || -L "$marker" ]] || ! grep -qxF "$root" "$marker"; then
        echo "CineAdaptBuild is not marked as this project's generated directory." >&2
        exit 1
    fi
elif [[ "$1" == clean ]]; then
    exit 0
else
    mkdir -m 700 "$build"
    printf '%s\n' "$root" > "$marker"
fi
if [[ "$1" == clean ]]; then
    /bin/rm -rf -- "$build"
    echo "Removed CineAdaptBuild. Recreate it with make app."
    exit 0
fi
export CLANG_MODULE_CACHE_PATH="$build/modules"
export TMPDIR="$build/temp/"
mkdir -p "$CLANG_MODULE_CACHE_PATH" "$TMPDIR"
if [[ "$1" == fetch-converter ]]; then
    /bin/bash scripts/build-converter.sh "$build" fetch
    exit 0
fi
ffmpeg="${FFMPEG:-/opt/homebrew/bin/ffmpeg}"
if [[ -z "${FFMPEG:-}" && ! -x "$ffmpeg" ]]; then ffmpeg=/usr/local/bin/ffmpeg; fi
if [[ "$ffmpeg" != /* || ! -x "$ffmpeg" ]]; then
    echo "FFmpeg is required to generate fixtures. Set FFMPEG to an absolute executable path." >&2
    exit 1
fi
export FFMPEG="$ffmpeg"
arch=$(/usr/bin/uname -m)
flags=(-target "$arch-apple-macos$cineadapt_min_macos" -module-cache-path "$CLANG_MODULE_CACHE_PATH" -parse-as-library)
if [[ "$1" == check ]]; then
    xcrun swiftc "${flags[@]}" App/Library.swift App/AnalyzerClient.swift App/OutputMonitor.swift App/PlaybackPath.swift App/AudioFormatGuide.swift App/AudioFormatLookup.swift App/PlaybackResources.swift Streaming/StreamProtocol.swift AppTests/LibraryCheck.swift -o "$build/library-check"
    "$build/library-check"
    xcrun swiftc "${flags[@]}" -D ANALYZER_CHECK Analyzer/*.swift -o "$build/analyzer-check"
    "$ffmpeg" -hide_banner -loglevel error -nostdin -y -f lavfi -i color=size=96x64:rate=1 -f lavfi -i anullsrc=r=48000:cl=stereo -t 1 -c:v libx264 -c:a flac "$build/reference.mkv"
    "$build/analyzer-check" "$build/reference.mkv" | /usr/bin/python3 -c 'import sys,json; rows=json.load(sys.stdin); assert any(r.get("width")==96 and r.get("height")==64 and r["codec"]=="h264" for r in rows); assert any(r.get("channels")==2 and r["codec"]=="flac" for r in rows)'
    "$ffmpeg" -hide_banner -loglevel error -nostdin -y -f lavfi \
        -i 'color=size=96x64:rate=1,setparams=color_primaries=bt2020:color_trc=smpte2084:colorspace=bt2020nc' \
        -t 1 -c:v ffv1 "$build/pq-tagged.mkv"
    "$build/analyzer-check" "$build/pq-tagged.mkv" | /usr/bin/python3 -c 'import sys,json; video=json.load(sys.stdin)[0]; assert video["transfer"]=="smpte2084" and video["primaries"]=="BT.2020"'
    if "$build/analyzer-check" App/Info.plist; then exit 1; fi
    exit 0
fi
installed="$build/CineAdapt.app"
if [[ -L "$installed" || ( -e "$installed" && ! -d "$installed" ) ]]; then
    echo "Expected a generated app bundle at $installed." >&2
    exit 1
fi
stage=$(/usr/bin/mktemp -d "$build/app-stage.XXXXXX")
discard_stage() {
    if [[ ! -e "$installed" && -d "$stage/previous.app" ]]; then
        if ! /bin/mv "$stage/previous.app" "$installed"; then
            echo "The previous bundle is available at $stage/previous.app." >&2
            return
        fi
    fi
    /bin/rm -rf -- "$stage"
}
trap discard_stage EXIT
app="$stage/CineAdapt.app"
mkdir -p "$app/Contents/MacOS" "$app/Contents/Resources"
/bin/bash scripts/generate-previews.sh "$app/Contents/Resources" "$build"
architectures=("$arch")
if [[ "$1" == app-universal ]]; then
    architectures=(arm64 x86_64)
fi
archive="$build/ffmpeg-source/ffmpeg-$ffmpeg_version.tar.xz"
with_streaming=false
if [[ -f "$archive" ]]; then
    with_streaming=true
elif [[ "$1" == app-universal ]]; then
    echo "Universal playback needs the pinned FFmpeg archive. Run make fetch-converter first." >&2
    exit 1
fi
service="$app/Contents/XPCServices/Analyzer.xpc"
preparation="$app/Contents/XPCServices/Preparation.xpc"
streaming="$app/Contents/XPCServices/Streaming.xpc"
speaker_library=
speaker_intel_library=
speaker_probe="${CINEADAPT_TRUEHD_PROBE:-$build/truehd-check.tijMna}"
if $with_streaming && [[ "$arch" == arm64 && -d "$speaker_probe" ]]; then
    speaker_library=$(/bin/bash scripts/build-speaker-objects.sh "$build" "$speaker_probe" "$root/Streaming/TrueHDObjects.rs")
    if [[ "${#architectures[@]}" == 2 && -d "$speaker_probe/toolchain/lib/rustlib/x86_64-apple-darwin/lib" ]]; then
        speaker_intel_library=$(/bin/bash scripts/build-speaker-objects.sh "$build" "$speaker_probe" "$root/Streaming/TrueHDObjects.rs" x86_64)
    fi
fi
mkdir -p "$service/Contents/MacOS"
cp Analyzer/Info.plist "$service/Contents/Info.plist"
cp App/Info.plist "$app/Contents/Info.plist"

build_slice() {
    local target="$1"
    local work="$stage/$target"
    local swiftflags=(-target "$target-apple-macos$cineadapt_min_macos"
                      -module-cache-path "$CLANG_MODULE_CACHE_PATH" -parse-as-library)
    if [[ "${#architectures[@]}" == 2 ]]; then swiftflags+=(-O -whole-module-optimization); fi
    mkdir -p "$work"
    xcrun swiftc "${swiftflags[@]}" Analyzer/*.swift -o "$work/Analyzer"
    xcrun swiftc "${swiftflags[@]}" App/*.swift Preparation/Protocol.swift Streaming/StreamProtocol.swift -o "$work/CineAdapt"
    if ! $with_streaming; then return 0; fi

    /bin/bash scripts/build-converter.sh "$build" build "$target"
    local tag source objects component
    tag=$(ffmpeg_cache_tag "$target")
    source="$build/ffmpeg-source/src-$tag"
    objects="$build/ffmpeg-source/objects-$tag"
    cp "$build/ffmpeg-source/converter-$tag" "$work/converter"
    xcrun swiftc "${swiftflags[@]}" Preparation/Protocol.swift Preparation/Service.swift \
        Analyzer/MatroskaHeaders.swift -o "$work/Preparation"
    for component in Reader HDR DolbyVision Profile7; do
        xcrun clang -arch "$target" "-mmacosx-version-min=$cineadapt_min_macos" -O2 -I"$source" -I"$objects" \
            -DCINEADAPT_FEL -c "Streaming/$component.c" -o "$work/$component.o"
    done
    xcrun clang -arch "$target" "-mmacosx-version-min=$cineadapt_min_macos" -O2 -I"$source" -I"$objects" \
        -c "$source/libavcodec/dovi_rpuenc.c" -o "$work/dovi_rpuenc.o"
    local bridge=Streaming/Reader.h
    local speaker_flags=() speaker_sources=() speaker_link=()
    local objects_library="$speaker_library"
    if [[ "$target" == x86_64 ]]; then objects_library="$speaker_intel_library"; fi
    if [[ -n "$objects_library" ]]; then
        bridge="$work/StreamingBridge.h"
        printf '#include "%s/Streaming/Reader.h"\n#include "%s/Streaming/TrueHDObjects.h"\n' "$root" "$root" > "$bridge"
        speaker_flags=(-D CINEADAPT_OBJECTS)
        speaker_sources=(Streaming/SpeakerObjectRenderer.swift)
        speaker_link=("$objects_library" -framework AVFoundation -framework Security -lresolv -liconv)
    fi
    xcrun swiftc "${swiftflags[@]}" ${speaker_flags[@]+"${speaker_flags[@]}"} \
        -import-objc-header "$bridge" Streaming/StreamProtocol.swift Streaming/Service.swift Streaming/PartialMatroskaIndex.swift Analyzer/MatroskaHeaders.swift \
        ${speaker_sources[@]+"${speaker_sources[@]}"} "$work/Reader.o" "$work/HDR.o" "$work/DolbyVision.o" "$work/Profile7.o" "$work/dovi_rpuenc.o" "$objects/libavformat/libavformat.a" "$objects/libavcodec/libavcodec.a" \
        "$objects/libswresample/libswresample.a" "$objects/libavutil/libavutil.a" ${speaker_link[@]+"${speaker_link[@]}"} \
        -framework CoreFoundation -framework CoreMedia -framework CoreVideo -o "$work/Streaming"
}

install_binary() {
    local component="$1" output="$2"
    if [[ "${#architectures[@]}" == 1 ]]; then
        cp "$stage/${architectures[0]}/$component" "$output"
    else
        /usr/bin/lipo -create "$stage/arm64/$component" "$stage/x86_64/$component" -output "$output"
        /usr/bin/lipo "$output" -verify_arch arm64
        /usr/bin/lipo "$output" -verify_arch x86_64
    fi
}

for target in "${architectures[@]}"; do
    build_slice "$target"
done
install_binary Analyzer "$service/Contents/MacOS/Analyzer"
/usr/bin/codesign --force --sign - --options runtime --entitlements Analyzer/Service.entitlements "$service"
if $with_streaming; then
    mkdir -p "$preparation/Contents/MacOS" "$preparation/Contents/Resources" "$streaming/Contents/MacOS" "$streaming/Contents/Resources"
    cp Preparation/Info.plist "$preparation/Contents/Info.plist"
    cp Streaming/Info.plist "$streaming/Contents/Info.plist"
    cp "$build/ffmpeg-source/COPYING.LGPLv2.1" "$preparation/Contents/Resources/"
    cp "$build/ffmpeg-source/COPYING.LGPLv2.1" "$streaming/Contents/Resources/"
    if [[ -n "$speaker_library" ]]; then
        notices="$streaming/Contents/Resources/ObjectDecoderLicenses"
        mkdir -p "$notices/truehd"
        /usr/bin/tar -xOf "$speaker_probe/upstream.tar.gz" truehdd-1f626f03c565b2fe71dab4a683c6fea61165cd03/LICENSE > "$notices/truehd/LICENSE"
        for crate in "$speaker_probe"/vendor/*; do
            [[ -d "$crate" && ! -L "$crate" ]] || continue
            for license in "$crate"/LICENSE* "$crate"/UNLICENSE "$crate"/COPYRIGHT; do
                [[ -f "$license" && ! -L "$license" ]] || continue
                destination="$notices/${crate##*/}"
                mkdir -p "$destination"
                cp "$license" "$destination/"
            done
        done
    fi
    install_binary converter "$preparation/Contents/MacOS/converter"
    install_binary Preparation "$preparation/Contents/MacOS/Preparation"
    install_binary Streaming "$streaming/Contents/MacOS/Streaming"
    /usr/bin/codesign --force --sign - --options runtime --entitlements Preparation/Converter.entitlements "$preparation/Contents/MacOS/converter"
    /usr/bin/codesign --force --sign - --options runtime --entitlements Analyzer/Service.entitlements "$preparation"
    /usr/bin/codesign --force --sign - --options runtime --entitlements Analyzer/Service.entitlements "$streaming"
fi
install_binary CineAdapt "$app/Contents/MacOS/CineAdapt"
/usr/bin/codesign --force --sign - --options runtime --entitlements App/CineAdapt.entitlements "$app"
/usr/bin/codesign --verify --deep --strict "$app"
if [[ -d "$installed" ]]; then
    /bin/mv "$installed" "$stage/previous.app"
fi
/bin/mv "$app" "$installed"
echo "Ready: $installed"
