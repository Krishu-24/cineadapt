# Records the connected displays and audio endpoints (read-only) to WindowsBuild\hdmi-baseline.md.
# Run it with the HDMI route connected; run it again after an unplug/reconnect to compare.
$ErrorActionPreference = 'Stop'
$out = Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'WindowsBuild'
$exe = Join-Path $out 'CineAdapt.Checks.exe'
if (!(Test-Path $exe)) { throw 'Build first: Windows\build.ps1' }
$process = Start-Process -FilePath $exe -ArgumentList 'baseline' -WorkingDirectory $out -WindowStyle Hidden -PassThru -Wait
switch ($process.ExitCode) {
    0 { Write-Output 'Digital (HDMI/DisplayPort) route found.' }
    3 { Write-Output 'Recorded, but no HDMI/DisplayPort output or audio endpoint is present. Connect the route and run again.' }
    default { throw "Baseline failed with exit code $($process.ExitCode)" }
}
Write-Output "Record: $out\hdmi-baseline.md"
