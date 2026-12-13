$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$out = Join-Path $root 'WindowsBuild'
$fixtures = Join-Path $out 'fixtures'
New-Item -ItemType Directory -Force $fixtures | Out-Null
$ffmpeg = Join-Path $out 'runtime\ffmpeg.exe'
& $ffmpeg -hide_banner -loglevel error -nostdin -y -f lavfi -i 'color=size=64x48:rate=2' -f lavfi -i 'anullsrc=r=8000:cl=5.1' -t 12600 -g 8 -bf 0 -threads 2 -c:v libx264 -c:a flac "$fixtures\scale-base.mkv"
if ($LASTEXITCODE -ne 0) { throw 'Scale base generation failed' }
python "$root\scripts\stream-scale-fixture.py" "$fixtures\scale-base.mkv" "$fixtures\scale-sparse.mkv"
if ($LASTEXITCODE -ne 0) { throw 'Sparse scale generation failed' }
$check = Start-Process -FilePath "$out\CineAdapt.Checks.exe" -ArgumentList 'scale' -WindowStyle Hidden -PassThru -Wait
Get-Content "$out\scale-checks.txt"
if ($check.ExitCode -ne 0) { throw 'Windows scale checks failed' }
