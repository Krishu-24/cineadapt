$ErrorActionPreference = 'Stop'
$work = Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'WindowsBuild\objects'
if (!(Test-Path "$work\toolchain\bin\rustc.exe")) { throw 'Run Windows/scripts/setup-object-tools.py first.' }
$vs = 'C:\Program Files\Microsoft Visual Studio\18\Community'
$vc = (Get-ChildItem "$vs\VC\Tools\MSVC" -Directory | Sort-Object Name -Descending | Select-Object -First 1).FullName
$sdk = 'C:\Program Files (x86)\Windows Kits\10'
$version = (Get-ChildItem "$sdk\Lib" -Directory | Sort-Object Name -Descending | Select-Object -First 1).Name
foreach ($name in @('bin','vc-lib','um-lib','ucrt-lib')) { New-Item -ItemType Directory -Force "$work\microsoft\$name" | Out-Null }
Copy-Item -Path "$vc\bin\Hostx64\x64\*.dll","$vc\bin\Hostx64\x64\link.exe" -Destination "$work\microsoft\bin" -Force
Copy-Item -Path "$vc\lib\x64\*.lib" -Destination "$work\microsoft\vc-lib" -Force
Copy-Item -Path "$sdk\Lib\$version\um\x64\*.lib" -Destination "$work\microsoft\um-lib" -Force
Copy-Item -Path "$sdk\Lib\$version\ucrt\x64\*.lib" -Destination "$work\microsoft\ucrt-lib" -Force
Write-Output 'Copied the installed Microsoft linker and import libraries into the project-local isolated build cache.'
