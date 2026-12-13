$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$out = Join-Path $root 'WindowsBuild'
$runtime = Join-Path $out 'container-runtime'
New-Item -ItemType Directory -Force $runtime | Out-Null
. "$PSScriptRoot\msvc.ps1"
& "$vc\bin\Hostx64\x64\cl.exe" /nologo /MT /O2 /EHsc @includes "$PSScriptRoot\..\native\ContainerProbe.cpp" "/Fo$out\ContainerProbe.obj" "/Fe$runtime\ContainerProbe.exe" /link /SUBSYSTEM:WINDOWS @libs
if ($LASTEXITCODE -ne 0) { throw 'Container header helper compilation failed' }
