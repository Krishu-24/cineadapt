#!/bin/bash
set -euo pipefail
source "$(dirname "$0")/ffmpeg-build-settings.sh"

build="$1"
native_arch=$(/usr/bin/uname -m)
target_arch=${3:-$native_arch}
case "$target_arch" in arm64|x86_64) ;; *) exit 64 ;; esac
tag=$(ffmpeg_cache_tag "$target_arch")
root="$build/ffmpeg-source"
archive="$root/ffmpeg-$ffmpeg_version.tar.xz"
mkdir -p "$root"
if [[ "${2:-}" == fetch && ! -f "$archive" ]]; then
    /usr/bin/curl --disable --fail --silent --show-error --location \
        --proto '=https' --proto-redir '=https' --connect-timeout 15 --max-time 900 \
        --max-filesize 15000000 -o "$archive.part" "https://ffmpeg.org/releases/ffmpeg-$ffmpeg_version.tar.xz"
    printf '%s  %s\n' "$ffmpeg_digest" "$archive.part" | /usr/bin/shasum -a 256 -c
    mv "$archive.part" "$archive"
fi
if [[ ! -f "$archive" ]]; then
    echo "MKV preview requires the verified FFmpeg source archive. Run make fetch-converter." >&2
    exit 1
fi
printf '%s  %s\n' "$ffmpeg_digest" "$archive" | /usr/bin/shasum -a 256 -c
objects="$root/objects-$tag"
if [[ -x "$root/converter-$tag" && -f "$root/COPYING.LGPLv2.1" &&
      -f "$objects/libavformat/libavformat.a" && -f "$objects/libavcodec/libavcodec.a" &&
      -f "$objects/libavutil/libavutil.a" && -f "$objects/libswresample/libswresample.a" &&
      -f "$root/src-$tag/libavcodec/hevc/parse.h" ]] &&
   /usr/bin/lipo "$root/converter-$tag" -verify_arch "$target_arch"; then
    exit 0
fi
mkdir -p "$root/src-$tag" "$root/objects-$tag"
/usr/bin/tar -xf "$archive" --strip-components 1 -C "$root/src-$tag"
cd "$root/objects-$tag"
export MACOSX_DEPLOYMENT_TARGET="$cineadapt_min_macos"
cross=(--target-os=darwin)
if [[ "$target_arch" != "$native_arch" ]]; then
    cross+=(--enable-cross-compile)
fi
"$root/src-$tag/configure" \
    "${cross[@]}" --arch="$target_arch" \
    --extra-cflags="-arch $target_arch -mmacosx-version-min=$cineadapt_min_macos" \
    --extra-ldflags="-arch $target_arch -mmacosx-version-min=$cineadapt_min_macos" \
    --disable-everything --disable-autodetect --disable-network \
    --disable-programs --enable-ffmpeg --disable-doc --disable-debug \
    --enable-static --disable-shared --disable-asm --disable-avdevice \
    --enable-protocol=fd --enable-demuxer=matroska --enable-muxer=mov \
    --enable-parser=h264,hevc,flac,aac,ac3,mlp,dca --enable-decoder=flac,aac,ac3,eac3,truehd,dca --enable-encoder=pcm_s24le \
    --enable-filter=aresample,aformat,anull,format,null \
    --enable-bsf=extract_extradata
/usr/bin/make -j3 ffmpeg
cp ffmpeg "$root/converter-$tag"
cp "$root/src-$tag/COPYING.LGPLv2.1" "$root/COPYING.LGPLv2.1"
