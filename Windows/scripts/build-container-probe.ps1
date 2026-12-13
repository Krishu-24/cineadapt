$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$out = Join-Path $root 'WindowsBuild'
$runtime = Join-Path $out 'container-runtime'
New-Item -ItemType Directory -Force $runtime | Out-Null
$vs = 'C:\Program Files\Microsoft Visual Studio\18\Community'
$vc = (Get-ChildItem "$vs\VC\Tools\MSVC" -Directory | Sort-Object Name -Descending | Select-Object -First 1).FullName
$sdk = 'C:\Program Files (x86)\Windows Kits\10'
$version = (Get-ChildItem "$sdk\Include" -Directory | Sort-Object Name -Descending | Select-Object -First 1).Name
$includes = @("/I$vc\include", "/I$sdk\Include\$version\ucrt", "/I$sdk\Include\$version\shared", "/I$sdk\Include\$version\um")
$libs = @("/LIBPATH:$vc\lib\x64", "/LIBPATH:$sdk\Lib\$version\ucrt\x64", "/LIBPATH:$sdk\Lib\$version\um\x64")
& "$vc\bin\Hostx64\x64\cl.exe" /nologo /MT /O2 /EHsc @includes "$PSScriptRoot\..\native\ContainerProbe.cpp" "/Fo$out\ContainerProbe.obj" "/Fe$runtime\ContainerProbe.exe" /link /SUBSYSTEM:WINDOWS @libs
if ($LASTEXITCODE -ne 0) { throw 'Container header helper compilation failed' }
