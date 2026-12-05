#!/bin/bash
set -euo pipefail
source "$(dirname "$0")/ffmpeg-build-settings.sh"
build="$1"
source="$build/ffmpeg-source/src-$ffmpeg_recipe"
objects="$build/ffmpeg-source/objects-$ffmpeg_recipe"
xcrun clang "-mmacosx-version-min=$cineadapt_min_macos" -O2 -I"$source" -I"$objects" AppTests/DolbyVisionFixture.c \
    "$source/libavcodec/dovi_rpuenc.c" "$objects/libavcodec/libavcodec.a" \
    "$objects/libavutil/libavutil.a" -o "$build/dolby-rpu-fixture"
"$build/dolby-rpu-fixture"
