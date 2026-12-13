$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$out = Join-Path $root 'WindowsBuild\fixtures'
$ffmpeg = Join-Path $root 'WindowsBuild\runtime\ffmpeg.exe'
New-Item -ItemType Directory -Force $out | Out-Null
# These inputs are fixed synthetic patterns, not user-supplied media or scripts.
@'
1
00:00:00,500 --> 00:00:02,500
CineAdapt embedded subtitle check

2
00:00:04,000 --> 00:00:07,000
Seek and track-switch fixture
'@ | Set-Content -LiteralPath "$out\captions.srt" -Encoding UTF8
@'
;FFMETADATA1
[CHAPTER]
TIMEBASE=1/1000
START=0
END=4000
title=Beginning
[CHAPTER]
TIMEBASE=1/1000
START=4000
END=8000
title=Later chapter
'@ | Set-Content -LiteralPath "$out\chapters.txt" -Encoding ASCII
$common = @('-hide_banner','-loglevel','error','-nostdin','-y','-f','lavfi','-i','testsrc2=size=384x216:rate=24000/1001','-f','lavfi','-i','anullsrc=r=48000:cl=5.1','-i',"$out\captions.srt",'-i',"$out\chapters.txt",'-map','0:v','-map','1:a','-map','1:a','-map','1:a','-map','1:a','-map','1:a','-map','1:a','-map','2:s','-map_metadata','3','-map_chapters','3','-t','8','-c:v','libx264','-preset','ultrafast','-threads','4','-pix_fmt','yuv420p','-c:a:0','flac','-c:a:1','aac','-c:a:2','ac3','-c:a:3','eac3','-c:a:4','truehd','-c:a:5','dca','-strict','-2','-c:s','srt','-disposition:a:0','default','-metadata:s:a:0','title=FLAC 5.1','-metadata:s:a:1','title=AAC 5.1','-metadata:s:a:2','title=AC-3 5.1','-metadata:s:a:3','title=E-AC-3 5.1','-metadata:s:a:4','title=TrueHD 5.1','-metadata:s:a:5','title=DTS 5.1')
& $ffmpeg @common "$out\codecs.mkv"
if ($LASTEXITCODE -ne 0) { throw 'Codec fixture generation failed' }
& $ffmpeg -hide_banner -loglevel error -nostdin -y -f lavfi -i 'testsrc2=size=640x360:rate=24000/1001' -f lavfi -i 'anullsrc=r=48000:cl=stereo' -t 8 -c:v libx265 -preset ultrafast -pix_fmt yuv420p10le -x265-params 'pools=2:frame-threads=2:log-level=error:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc:master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,1):max-cll=1000,400' -color_primaries bt2020 -color_trc smpte2084 -colorspace bt2020nc -c:a flac "$out\hdr10.mkv"
if ($LASTEXITCODE -ne 0) { throw 'HDR10 fixture generation failed' }
# Marked-scene check: every frame and audio sample carries its own time. Video: frame n is a flat colour with R = (n mod 32) * 8 and
# G = floor(n / 32) * 8 (lossless x264, 10-second GOP so seeks decode through marked frames). Audio (lossless FLAC): left = ms mod 30000
# - 15000, right = 1000 per started 30 s. The check reads what the sandboxed player actually presented and maps it back to time.
& $ffmpeg -hide_banner -loglevel error -nostdin -y -f lavfi -i "color=c=black:s=64x36:r=24:d=40,format=gbrp,geq=r='mod(N,32)*8':g='trunc(N/32)*8':b='128'" -f lavfi -i "aevalsrc='(mod(floor(t*1000),30000)-15000)/32768|(floor(t*1000/30000)*1000)/32768':s=48000:d=40" -c:v libx264 -qp 0 -pix_fmt yuv444p -g 240 -keyint_min 240 -sc_threshold 0 -preset ultrafast -c:a flac -t 40 "$out\skip-timecode.mkv"
if ($LASTEXITCODE -ne 0) { throw 'Marked-scene fixture generation failed' }
Write-Output 'Generated local silent SDR/audio/subtitle/chapter, HEVC Main 10 HDR10 and timecoded marked-scene fixtures.'
