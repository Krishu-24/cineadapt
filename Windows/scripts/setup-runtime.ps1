param([switch]$Approved)
$ErrorActionPreference = 'Stop'
if (!$Approved) { throw 'Download approval is required. Run with -Approved after reviewing Windows/DEPENDENCIES.md.' }
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$out = Join-Path $root 'WindowsBuild'
$cache = Join-Path $out 'downloads'
$runtime = Join-Path $out 'runtime'
New-Item -ItemType Directory -Force $cache,$runtime | Out-Null
$items = @(
    @{ Name='mpv-x86_64-20261204-git-97f1d50712.7z'; Hash='6c80424a11a5efd1f08b2a444af4111eec2d480ee5eef0992c2103d5058a9325' },
    @{ Name='ffmpeg-x86_64-git-2c28a8c9a.7z'; Hash='278030494ce1a7d95ad7858f11f67fe7297a3a80b888c8efd5c13a8e9cc9bfac' }
)
foreach ($item in $items) {
    $archive = Join-Path $cache $item.Name
    if (!(Test-Path $archive)) {
        Invoke-WebRequest -Uri ('https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/20261204/' + $item.Name) -OutFile $archive -TimeoutSec 180
    }
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant() -ne $item.Hash) { throw ('Checksum mismatch: ' + $item.Name) }
    $entries = & tar -tf $archive
    if ($LASTEXITCODE -ne 0) { throw 'Cannot list verified archive' }
    foreach ($entry in $entries) {
        if ([IO.Path]::IsPathRooted($entry) -or $entry -match '(^|[\\/])\.\.([\\/]|$)' -or $entry.Contains(':')) { throw 'Unsafe archive member' }
    }
    & tar -xf $archive -C $runtime
    if ($LASTEXITCODE -ne 0) { throw 'Cannot extract verified archive' }
}
$files = @(Get-ChildItem $runtime -File -Recurse | Where-Object { $_.Extension -in '.exe','.dll' } | ForEach-Object {
    @{ path=$_.FullName.Substring($runtime.Length + 1); sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() }
})
@{ release='20261204'; files=$files } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $out 'runtime-lock.json') -Encoding UTF8
Write-Output 'Pinned runtime downloaded and verified. No system installation performed.'
