FFMPEG ?= $(firstword $(wildcard /opt/homebrew/bin/ffmpeg /usr/local/bin/ffmpeg))
export FFMPEG

.DEFAULT_GOAL := app
.NOTPARALLEL:

.PHONY: app app-universal run check check-stream-cadence check-object-audio check-object-spatial validate check-stream-recovery check-xpc check-preview check-library-preview check-stream check-stream-incomplete check-player-layout check-stream-scale check-stream-throughput check-stream-codecs check-stream-hdr10 check-stream-hdr-shadows check-stream-hdr10plus check-stream-dolby81 check-stream-dolby7 check-stream-audio check-stream-audio-references fetch-converter clean

validate: check-xpc check-preview check-library-preview check-player-layout check-stream check-stream-recovery \
    check-stream-incomplete check-stream-scale check-stream-throughput check-stream-codecs \
    check-stream-hdr10 check-stream-hdr-shadows check-stream-hdr10plus check-stream-dolby81 check-stream-dolby7 check-stream-audio \
    check-stream-cadence check-object-audio

app:
	@/bin/bash scripts/local-build.sh app

app-universal:
	@/bin/bash scripts/local-build.sh app-universal

run: app
	@/usr/bin/open CineAdaptBuild/CineAdapt.app

check:
	@/bin/bash scripts/local-build.sh check

check-object-audio:
	@set -eu; work=$$(mktemp -d "$${TMPDIR:-/tmp}/cineapt-object-check.XXXXXX"); \
	trap 'rm -r "$$work"' EXIT; \
	xcrun swiftc -module-cache-path "$$work/modules" Experimental/ObjectAudio/DecodedObjectAudio.swift Experimental/ObjectAudio/Check.swift -o "$$work/check"; \
	"$$work/check"

check-object-spatial:
	@set -eu; work=$$(mktemp -d "$${TMPDIR:-/tmp}/cineapt-spatial-check.XXXXXX"); \
	trap 'rm -r "$$work"' EXIT; \
	ulimit -c 0; \
	xcrun swiftc -module-cache-path "$$work/modules" Experimental/ObjectAudio/SystemSpatialRenderer.swift \
		Experimental/ObjectAudio/SpatialRendererCheck.swift -o "$$work/check"; \
	if [ -n "$${CINEADAPT_TRUEHD_PROBE:-}" ]; then \
		python3 Experimental/ObjectAudio/check-truehd-probe.py "$$CINEADAPT_TRUEHD_PROBE" --spatial-renderer "$$work/check"; \
	else "$$work/check"; fi

clean:
	@/bin/bash scripts/local-build.sh clean

check-xpc: check app
	@/usr/bin/head -c 12 CineAdaptBuild/reference.mkv > CineAdaptBuild/truncated.mkv
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-analyzer-rejection < CineAdaptBuild/truncated.mkv
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-analyzer < CineAdaptBuild/reference.mkv

check-preview: app
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-native-preview

fetch-converter:
	@/bin/bash scripts/local-build.sh fetch-converter

check-library-preview: check app
	@/usr/bin/head -c 12 CineAdaptBuild/reference.mkv > CineAdaptBuild/preview-truncated.mkv
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-library-preview-rejection < CineAdaptBuild/preview-truncated.mkv
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-library-preview-rejection < CineAdaptBuild/pq-tagged.mkv
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-library-preview-cancel < CineAdaptBuild/preview-source.mkv
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-library-preview < CineAdaptBuild/preview-source.mkv

check-stream: app
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream < CineAdaptBuild/preview-source.mkv

check-stream-recovery: app
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream-recovery < CineAdaptBuild/preview-source.mkv

check-stream-incomplete: app
	@"$(FFMPEG)" -hide_banner -loglevel error -nostdin -y -f lavfi -i testsrc2=size=320x180:rate=24 \
		-f lavfi -i anullsrc=r=48000:cl=5.1 -t 12 -threads 2 -c:v libx264 -preset ultrafast -g 24 -bf 0 -c:a flac \
		-cluster_time_limit 1500 CineAdaptBuild/stream-index-source.mkv
	@/usr/bin/head -c "$$(( $$(/usr/bin/stat -f %z CineAdaptBuild/stream-index-source.mkv) / 2 ))" \
		CineAdaptBuild/stream-index-source.mkv > CineAdaptBuild/stream-incomplete.mkv
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream-incomplete < CineAdaptBuild/stream-incomplete.mkv

check-player-layout: app
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-player-layout

check-stream-scale: app
	@"$(FFMPEG)" -hide_banner -loglevel error -nostdin -y -f lavfi -i color=size=64x48:rate=2 -f lavfi -i anullsrc=r=8000:cl=5.1 -t 12600 -g 8 -bf 0 -threads 2 -c:v libx264 -c:a flac CineAdaptBuild/scale-base.mkv
	@/usr/bin/python3 scripts/stream-scale-fixture.py CineAdaptBuild/scale-base.mkv CineAdaptBuild/scale-sparse.mkv
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream-scale < CineAdaptBuild/scale-sparse.mkv

check-stream-throughput: app
	@"$(FFMPEG)" -hide_banner -loglevel error -nostdin -y -f lavfi -i color=size=1920x1080:rate=24 -f lavfi -i anullsrc=r=48000:cl=5.1 -t 14 -g 48 -bf 0 -threads 2 -c:v libx264 -preset ultrafast -level:v 5.1 -b:v 75M -minrate 75M -maxrate 75M -bufsize 75M -x264-params nal-hrd=cbr -c:a flac CineAdaptBuild/stream-throughput.mkv
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream-throughput < CineAdaptBuild/stream-throughput.mkv
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream-constrained < CineAdaptBuild/stream-throughput.mkv

check-stream-codecs: app
	@printf '%s\n' 1 '00:00:00,100 --> 00:00:04,000' 'First cue' '' \
		2 '00:00:06,500 --> 00:00:12,000' 'Second cue' > CineAdaptBuild/stream-codecs.srt
	@printf '%s\n' ';FFMETADATA1' '[CHAPTER]' 'TIMEBASE=1/1000' 'START=0' 'END=6000' 'title=Opening' \
		'[CHAPTER]' 'TIMEBASE=1/1000' 'START=6000' 'END=18000' 'title=Second scene' > CineAdaptBuild/stream-codecs.chapters
	@"$(FFMPEG)" -hide_banner -loglevel error -nostdin -y \
		-f lavfi -i testsrc2=size=320x180:rate=24 -f lavfi -i anullsrc=r=44100:cl=stereo \
		-f lavfi -i anullsrc=r=48000:cl=5.1 -f lavfi -i anullsrc=r=48000:cl=7.1 \
		-i CineAdaptBuild/stream-codecs.srt -f ffmetadata -i CineAdaptBuild/stream-codecs.chapters \
		-t 18 -map 0:v -map 1:a -map 2:a -map 3:a -map 2:a -map 4:s -map_chapters 5 \
		-c:v libx265 -preset ultrafast -pix_fmt yuv420p10le \
		-x265-params pools=2:frame-threads=1:log-level=error:keyint=48 \
		-color_primaries bt709 -color_trc bt709 -colorspace bt709 \
		-c:a:0 aac -c:a:1 ac3 -c:a:2 flac -c:a:3 eac3 -c:s srt \
		-disposition:a:0 0 -disposition:a:1 default -disposition:a:2 0 -disposition:a:3 0 \
		-metadata:s:a:0 language=eng -metadata:s:s:0 language=eng CineAdaptBuild/stream-codecs.mkv
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream-codecs < CineAdaptBuild/stream-codecs.mkv
	@"$(FFMPEG)" -hide_banner -loglevel error -nostdin -y -i CineAdaptBuild/stream-codecs.mkv \
		-t 2 -map 0:v -map 0:a:0 -c copy -bsf:v hevc_metadata=colour_primaries=9:transfer_characteristics=18:matrix_coefficients=9 \
		-color_primaries bt2020 -color_trc arib-std-b67 -colorspace bt2020nc CineAdaptBuild/stream-hdr-rejection.mkv
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream-hdr-rejection < CineAdaptBuild/stream-hdr-rejection.mkv

check-stream-hdr10 check-stream-hdr-shadows: app
	@patches='64,if(lt(X,W/2),509,if(lt(X,3*W/4),636,723))'; \
	if [ "$@" = check-stream-hdr-shadows ]; then patches='64,if(lt(X,W/2),96,if(lt(X,3*W/4),140,220))'; fi; \
	"$(FFMPEG)" -hide_banner -loglevel error -nostdin -y \
		-f lavfi -i "nullsrc=s=320x180:r=24,format=yuv420p10le,geq=lum='if(lt(X,W/4),$$patches)':cb=512:cr=512" \
		-f lavfi -i anullsrc=r=48000:cl=stereo -t 10 -c:a flac -c:v libx265 -preset ultrafast -pix_fmt yuv420p10le \
		-x265-params 'pools=2:frame-threads=1:log-level=error:keyint=48:colorprim=9:transfer=16:colormatrix=9:range=limited:hdr10=1:master-display=G(8500,39850)B(6550,2300)R(35400,14600)WP(15635,16450)L(10000000,50):max-cll=1000,400' \
		-color_primaries bt2020 -color_trc smpte2084 -colorspace bt2020nc -color_range tv CineAdaptBuild/$(patsubst check-%,%,$@).mkv
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --$@ < CineAdaptBuild/$(patsubst check-%,%,$@).mkv

check-stream-hdr10plus: check-stream-hdr10
	@/usr/bin/python3 scripts/stream-hdr10plus-fixture.py CineAdaptBuild/stream-hdr10.mkv CineAdaptBuild/stream-hdr10plus.mkv in-band
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream-hdr10plus < CineAdaptBuild/stream-hdr10plus.mkv
	@/usr/bin/python3 scripts/stream-hdr10plus-fixture.py CineAdaptBuild/stream-hdr10.mkv CineAdaptBuild/stream-hdr10plus-container.mkv container
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream-hdr10plus-container < CineAdaptBuild/stream-hdr10plus-container.mkv

check-stream-dolby81: check-stream-hdr10
	@/bin/bash scripts/build-dolby-fixture.sh CineAdaptBuild > CineAdaptBuild/dolby-rpu.nal
	@/usr/bin/python3 scripts/stream-dolby-fixture.py CineAdaptBuild/stream-hdr10.mkv CineAdaptBuild/dolby-rpu.nal CineAdaptBuild/stream-dolby81.mkv 8.1
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream-dolby81 < CineAdaptBuild/stream-dolby81.mkv
	@/usr/bin/python3 scripts/stream-dolby-fixture.py CineAdaptBuild/stream-hdr10.mkv CineAdaptBuild/dolby-rpu.nal CineAdaptBuild/stream-dolby81-invalid.mkv 8.1-invalid
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream-dolby81-fallback < CineAdaptBuild/stream-dolby81-invalid.mkv
	@/usr/bin/python3 scripts/stream-dolby-fixture.py CineAdaptBuild/stream-hdr10.mkv CineAdaptBuild/dolby-rpu.nal CineAdaptBuild/stream-dolby5-rejected.mkv 5
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream-hdr-rejection < CineAdaptBuild/stream-dolby5-rejected.mkv

check-stream-dolby7: check-stream-hdr10
	@/bin/bash scripts/build-dolby-fixture.sh CineAdaptBuild > CineAdaptBuild/dolby-rpu.nal
	@/usr/bin/python3 scripts/stream-dolby-fixture.py CineAdaptBuild/stream-hdr10.mkv CineAdaptBuild/dolby-rpu.nal CineAdaptBuild/stream-dolby7-base.mkv 7-base
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream-dolby7-base < CineAdaptBuild/stream-dolby7-base.mkv
	@/usr/bin/python3 scripts/stream-dolby-fixture.py CineAdaptBuild/stream-hdr10.mkv CineAdaptBuild/dolby-rpu.nal CineAdaptBuild/stream-dolby7-rejected.mkv 7-invalid
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream-hdr-rejection < CineAdaptBuild/stream-dolby7-rejected.mkv

check-stream-audio: app
	@/bin/bash scripts/generate-audio-fixtures.sh CineAdaptBuild
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream-audio < CineAdaptBuild/audio-codecs.mkv
	@/usr/bin/python3 scripts/stream-truehd-lace-fixture.py CineAdaptBuild/audio-codecs.mkv CineAdaptBuild/audio-laced.mkv
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream-audio < CineAdaptBuild/audio-laced.mkv
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream-audio-corrupt < CineAdaptBuild/audio-corrupt.mkv

check-stream-audio-references: app
	@/bin/bash scripts/generate-audio-fixtures.sh CineAdaptBuild references
	@CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-stream-audio-reference < CineAdaptBuild/audio-references.mkv

check-stream-cadence: app
	@for rate in 24 60; do \
		"$(FFMPEG)" -hide_banner -loglevel error -nostdin -y \
			-f lavfi -i "testsrc2=size=320x180:rate=$${rate}000/1001" \
			-f lavfi -i anullsrc=r=48000:cl=stereo -t 16 \
			-c:v libx265 -preset ultrafast -threads 2 -pix_fmt yuv420p \
			-x265-params pools=2:frame-threads=1:keyint=30:min-keyint=30:scenecut=0:bframes=0:log-level=error \
			-c:a flac "CineAdaptBuild/cadence-$$rate.mkv" || exit; \
		CineAdaptBuild/CineAdapt.app/Contents/MacOS/CineAdapt --check-cadence-$$rate < "CineAdaptBuild/cadence-$$rate.mkv" || exit; \
	done
