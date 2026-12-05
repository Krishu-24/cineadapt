#!/bin/bash
set -euo pipefail
umask 077
ipad_dir=$(cd "$(dirname "$0")" && pwd -P)
repo_dir=$(dirname "$ipad_dir")
source "$repo_dir/scripts/ffmpeg-build-settings.sh"
platform=${1:-iphoneos}
case "$platform" in
    iphoneos) target=arm64-apple-ios26.0; rust_target=aarch64-apple-ios ;;
    iphonesimulator) target=arm64-apple-ios26.0-simulator; rust_target=aarch64-apple-ios-sim ;;
    *) echo "Expected iphoneos or iphonesimulator." >&2; exit 64 ;;
esac
build="$repo_dir/CineAdaptBuild"
marker="$build/.cineapt-generated-v1"
root="$build/iPadOS/Reader"
archive="$build/ffmpeg-source/ffmpeg-$ffmpeg_version.tar.xz"
notices="$root/ObjectDecoderLicenses"
for directory in "$build" "$build/iPadOS" "$root" "$root/$platform" "$notices"; do
    if [[ -L "$directory" ]]; then echo "Refusing symbolic build directory." >&2; exit 1; fi
done
if [[ ! -f "$marker" || -L "$marker" ]] || ! /usr/bin/grep -qxF "$repo_dir" "$marker"; then
    echo "CineAdaptBuild is missing this project's build marker." >&2
    exit 1
fi
if [[ ! -f "$archive" || -L "$archive" ]]; then
    echo "The verified FFmpeg source archive is needed. Run make fetch-converter after approving the download." >&2
    exit 1
fi
printf '%s  %s\n' "$ffmpeg_digest" "$archive" | /usr/bin/shasum -a 256 -c
sdk=$(/usr/bin/xcrun --sdk "$platform" --show-sdk-path)
clang=$(/usr/bin/xcrun --sdk "$platform" --find clang)
output="$root/$platform"
mkdir -p "$output" "$notices"
object_cache="${CINEADAPT_TRUEHD_PROBE:-$build/truehd-check.tijMna}"
rust_std="$object_cache/toolchain/lib/rustlib/$rust_target"
objects=false
if [[ -x "$object_cache/toolchain/bin/cargo" && -d "$rust_std/lib" && -f "$rust_std/.cineadapt-rust-std-sha256" ]]; then
    objects=true
fi
stamp=$({
    printf '%s\n' "$ffmpeg_digest" "$target" "$sdk"
    "$clang" --version
    printf '%s\n' "$objects"
    if $objects; then
        /usr/bin/shasum -a 256 "$rust_std/.cineadapt-rust-std-sha256" "$object_cache/Cargo.lock" \
            "$repo_dir/Streaming/TrueHDObjects.rs" "$repo_dir/Streaming/TrueHDObjects.h" \
            "$repo_dir/scripts/build-speaker-objects.sh"
    fi
    /usr/bin/shasum -a 256 "$ipad_dir/prepare-reader.sh" "$repo_dir"/Streaming/{Reader,HDR,DolbyVision}.{c,h}
} | /usr/bin/shasum -a 256)
if [[ -f "$output/libCineAdaptReader.a" && -f "$output/stamp" && -f "$output/COPYING.LGPLv2.1" && \
      -f "$output/Objects.xcconfig" && $(<"$output/stamp") == "$stamp" ]]; then
    cp "$output/COPYING.LGPLv2.1" "$root/COPYING.LGPLv2.1"
    exit 0
fi
stage=$(/usr/bin/mktemp -d "$output/reader-stage.XXXXXX")
trap '/bin/rm -rf -- "$stage"' EXIT
mkdir "$stage/src" "$stage/objects"
/usr/bin/tar -xf "$archive" --strip-components 1 -C "$stage/src"
cd "$stage/objects"
flags=(-target "$target" -isysroot "$sdk")
"$stage/src/configure" --enable-cross-compile --target-os=darwin --arch=arm64 \
    --cc="$clang" --extra-cflags="${flags[*]}" --extra-ldflags="${flags[*]}" \
    --disable-everything --disable-autodetect --disable-network --disable-programs \
    --disable-doc --disable-debug --enable-static --disable-shared --disable-asm \
    --disable-avdevice --disable-avfilter --disable-swscale \
    --enable-demuxer=matroska --enable-parser=h264,hevc,flac,aac,ac3,mlp,dca \
    --enable-decoder=flac,aac,ac3,eac3,truehd,dca --enable-bsf=extract_extradata
/usr/bin/make -j3 libavformat/libavformat.a libavcodec/libavcodec.a libavutil/libavutil.a libswresample/libswresample.a
for component in Reader HDR DolbyVision; do
    "$clang" "${flags[@]}" -O2 -I"$stage/src" -I"$stage/objects" \
        -c "$repo_dir/Streaming/$component.c" -o "$stage/$component.o"
done
object_library=()
: > "$stage/Objects.xcconfig"
if $objects; then
    library=$(/bin/bash "$repo_dir/scripts/build-speaker-objects.sh" "$build" "$object_cache" \
        "$repo_dir/Streaming/TrueHDObjects.rs" "$rust_target")
    test -s "$library"
    object_library=("$library")
    printf 'CINEADAPT_OBJECT_CONDITIONS[sdk=%s*] = CINEADAPT_OBJECTS\n' "$platform" >> "$stage/Objects.xcconfig"
    printf 'CINEADAPT_OBJECT_LINK_FLAGS[sdk=%s*] = -lresolv -liconv -framework Security\n' "$platform" >> "$stage/Objects.xcconfig"
    mkdir -p "$notices/truehd" "$notices/rust"
    /usr/bin/tar -xOf "$object_cache/upstream.tar.gz" truehdd-1f626f03c565b2fe71dab4a683c6fea61165cd03/LICENSE > "$notices/truehd/LICENSE"
    for license in "$rust_std"/LICENSE-* "$rust_std/COPYRIGHT"; do
        [[ -f "$license" && ! -L "$license" ]] || continue
        cp "$license" "$notices/rust/"
    done
    for crate in "$object_cache"/vendor/*; do
        [[ -d "$crate" && ! -L "$crate" ]] || continue
        for license in "$crate"/LICENSE* "$crate"/UNLICENSE "$crate"/COPYRIGHT; do
            [[ -f "$license" && ! -L "$license" ]] || continue
            destination="$notices/${crate##*/}"
            mkdir -p "$destination"
            cp "$license" "$destination/"
        done
    done
fi
/usr/bin/libtool -static -o "$stage/libCineAdaptReader.a" "$stage"/{Reader,HDR,DolbyVision}.o \
    libavformat/libavformat.a libavcodec/libavcodec.a libswresample/libswresample.a libavutil/libavutil.a \
    ${object_library[@]+"${object_library[@]}"}
cp "$stage/src/COPYING.LGPLv2.1" "$output/COPYING.LGPLv2.1"
cp "$output/COPYING.LGPLv2.1" "$root/COPYING.LGPLv2.1"
mv -f "$stage/libCineAdaptReader.a" "$output/libCineAdaptReader.a"
mv -f "$stage/Objects.xcconfig" "$output/Objects.xcconfig"
printf '%s\n' "$stamp" > "$output/stamp"
