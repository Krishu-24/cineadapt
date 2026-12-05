#!/bin/bash
set -euo pipefail
build="$1"
ffmpeg="${FFMPEG:-/opt/homebrew/bin/ffmpeg}"
if [[ -z "${FFMPEG:-}" && ! -x "$ffmpeg" ]]; then ffmpeg=/usr/local/bin/ffmpeg; fi
if [[ ! -x "$ffmpeg" ]]; then echo "FFmpeg is required to generate the audio fixtures." >&2; exit 1; fi
common=(-hide_banner -loglevel error -nostdin -y)
video=(-f lavfi -i testsrc2=size=192x108:rate=24)
encode=(-c:v libx264 -preset ultrafast -g 31 -threads 2)
if [[ "${2:-}" != references ]]; then
    # Quiet deterministic test signals with a distinct level and period on each channel.
    truehd_test='aevalsrc=if(lt(mod(n\,320)\,160)\,1\,-1)/256|if(lt(mod(n\,384)\,192)\,1\,-1)*2/256|if(lt(mod(n\,400)\,200)\,1\,-1)*3/256|if(lt(mod(n\,1600)\,800)\,1\,-1)*4/256|if(lt(mod(n\,436)\,218)\,1\,-1)*5/256|if(lt(mod(n\,480)\,240)\,1\,-1)*6/256:s=48000:c=5.1(side)'
    "$ffmpeg" "${common[@]}" -filter_threads 1 -f lavfi -i "$truehd_test" -t 13 \
        -c:a truehd -sample_fmt s16p -strict experimental "$build/audio-truehd.mka"
    "$ffmpeg" "${common[@]}" "${video[@]}" -i "$build/audio-truehd.mka" -f lavfi -i "anullsrc=r=48000:cl=5.1(side)" \
        -t 13 -map 0:v -map 1:a -map 2:a "${encode[@]}" \
        -c:a:0 copy -c:a:1 dca -b:a:1 768k -strict experimental \
        -disposition:a:0 default -disposition:a:1 0 "$build/audio-codecs.mkv"
    "$ffmpeg" "${common[@]}" -i "$build/audio-codecs.mkv" \
        -map 0:v -map 0:a:0 -c copy -bsf:a 'noise=amount=if(gt(n\,6000)\,1\,0)' "$build/audio-corrupt.mkv"
    exit 0
fi

(
    cd "$build"
    /usr/bin/shasum -a 256 -c <<'SHA256'
227f1008f9529b2bdf937ce856d2562d0128162ac930e2579ef4b8fd7474ee18  dts-hd-reference.dts
020c9b9e67f80de105663af191740f8b60f550107c9f765b632f4cd5efb1c6ab  truehd-atmos-reference.thd
72af29c81314deeab71cd798f38fde136a01f72a1d6c57d981278c82fe1d3f27  dts-hra-reference.dtshd
34441a4f2df89e086f67a7b0f72aa871e1cbb3b04b301470a7727038bb91b618  dts-192k-reference.dtshd
SHA256
)
"$ffmpeg" "${common[@]}" -f truehd -i "$build/truehd-atmos-reference.thd" -c:a copy "$build/truehd-atmos-reference.mka"
"$ffmpeg" "${common[@]}" -i "$build/dts-hra-reference.dtshd" -c:a copy "$build/dts-hra-reference.mka"
"$ffmpeg" "${common[@]}" -i "$build/dts-192k-reference.dtshd" -c:a copy "$build/dts-192k-reference.mka"
"$ffmpeg" "${common[@]}" "${video[@]}" -i "$build/dts-hd-reference.dts" \
    -stream_loop 200 -i "$build/truehd-atmos-reference.mka" \
    -stream_loop 200 -i "$build/dts-hra-reference.mka" -stream_loop 200 -i "$build/dts-192k-reference.mka" \
    -t 13 -map 0:v -map 1:a -map 2:a -map 3:a -map 4:a "${encode[@]}" -c:a copy \
    -disposition:a:0 default -disposition:a:1 0 -disposition:a:2 0 -disposition:a:3 0 "$build/audio-references.mkv"
