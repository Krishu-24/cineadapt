param([switch]$Approved)
# Project-local .NET SDK. No installer, no PATH/registry/system changes; everything lives in the
# ignored WindowsBuild folder and is removed by deleting WindowsBuild\dotnet.
$ErrorActionPreference = 'Stop'
if (!$Approved) { throw 'Download approval is required. Run with -Approved after reviewing Windows/DEPENDENCIES.md.' }
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$out = Join-Path $root 'WindowsBuild'
$cache = Join-Path $out 'downloads'
$target = Join-Path $out 'dotnet'
$version = '10.0.404'
$name = "dotnet-sdk-$version-win-x64.zip"
# SHA-512 published in Microsoft's release metadata:
# https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json
$sha512 = '330ddd2665b43cd2e428216a0d8ea1ac7bb19b5434fdc530e62010dc3b52823a620bf95489d628e1ed6f5122401793ee4887cca4a0191223' + '61a1231497f632ee'
if (Test-Path (Join-Path $target "sdk\$version")) { Write-Output "SDK $version already present."; return }
New-Item -ItemType Directory -Force $cache | Out-Null
$archive = Join-Path $cache $name
if (!(Test-Path $archive)) {
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest -Uri "https://builds.dotnet.microsoft.com/dotnet/Sdk/$version/$name" -OutFile $archive -TimeoutSec 900
}
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA512).Hash.ToLowerInvariant() -ne $sha512) { Remove-Item -LiteralPath $archive; throw "Checksum mismatch: $name" }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($archive)
try {
    foreach ($entry in $zip.Entries) {
        if ([IO.Path]::IsPathRooted($entry.FullName) -or $entry.FullName -match '(^|[\\/])\.\.([\\/]|$)' -or $entry.FullName.Contains(':')) { throw 'Unsafe archive member' }
    }
} finally { $zip.Dispose() }
if (Test-Path $target) { Remove-Item -LiteralPath $target -Recurse -Force }
[IO.Compression.ZipFile]::ExtractToDirectory($archive, $target)
Write-Output "Pinned .NET SDK $version verified and extracted to WindowsBuild\dotnet."
