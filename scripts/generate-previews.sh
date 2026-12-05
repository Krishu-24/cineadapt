#!/bin/bash
set -euo pipefail

assets="$1"
build="$2"
ffmpeg="${FFMPEG:-/opt/homebrew/bin/ffmpeg}"
if [[ -z "${FFMPEG:-}" && ! -x "$ffmpeg" ]]; then ffmpeg=/usr/local/bin/ffmpeg; fi
if [[ ! -x "$ffmpeg" ]]; then
    echo "FFmpeg is required to generate CineAdapt's bundled playback test clips." >&2
    exit 1
fi

# Quiet test tones. Channels take turns every two seconds.
stereo='0.025*sin(2*PI*440*t)*between(mod(t,4),0,1.5)|0.025*sin(2*PI*440*t)*between(mod(t,4),2,3.5)'
surround='0.025*sin(2*PI*440*t)*between(mod(t,12),0,1.5)|0.025*sin(2*PI*440*t)*between(mod(t,12),2,3.5)|0.025*sin(2*PI*440*t)*between(mod(t,12),4,5.5)|0.025*sin(2*PI*60*t)*between(mod(t,12),6,7.5)|0.025*sin(2*PI*440*t)*between(mod(t,12),8,9.5)|0.025*sin(2*PI*440*t)*between(mod(t,12),10,11.5)'

render() {
    "$ffmpeg" -hide_banner -loglevel error -nostdin -y -filter_complex_threads 1 \
        -f lavfi -i 'testsrc2=size=320x180:rate=12' \
        -f lavfi -i "aevalsrc=exprs='$1':s=48000:d=24:c=$2" \
        -map 0:v:0 -map 1:a:0 -t 24 -c:v libx264 -threads 2 -pix_fmt yuv420p \
        -c:a aac -b:a "$3" -movflags +faststart "$assets/preview-$4.mov"
}

render "$stereo" stereo 128k stereo
render "$surround" 5.1 320k surround

# This fixture is generated here and is the only MKV sent to the converter.
mkv="$build/preview-source.mkv"
mov="$assets/preview-mkv-surround.mov"
"$ffmpeg" -hide_banner -loglevel error -nostdin -y -filter_complex_threads 1 \
    -f lavfi -i 'testsrc2=size=320x180:rate=12' \
    -f lavfi -i "aevalsrc=exprs='$surround':s=48000:d=24:c=5.1" \
    -map 0:v:0 -map 1:a:0 -t 24 -c:v libx264 -threads 2 -pix_fmt yuv420p \
    -c:a flac -sample_fmt s16 "$mkv"
"$ffmpeg" -hide_banner -loglevel error -nostdin -y -i "$mkv" \
    -map 0:v:0 -map 0:a:0 -c:v copy -c:a pcm_s16le -movflags +faststart "$mov"

fingerprint() {
    "$ffmpeg" -hide_banner -loglevel error -nostdin -i "$1" -map "$2" "$3" "$4" -f hash -hash sha256 -
}
source_video=$(fingerprint "$mkv" 0:v:0 -c:v copy)
prepared_video=$(fingerprint "$mov" 0:v:0 -c:v copy)
source_audio=$(fingerprint "$mkv" 0:a:0 -c:a pcm_s16le)
prepared_audio=$(fingerprint "$mov" 0:a:0 -c:a pcm_s16le)
if [[ -z "$source_video" || -z "$source_audio" || "$source_video" != "$prepared_video" || "$source_audio" != "$prepared_audio" ]]; then
    echo "MKV preview failed the encoded video or decoded PCM integrity check." >&2
    exit 1
fi
echo "MKV preview matched the original H.264 packets and decoded 5.1 PCM."
