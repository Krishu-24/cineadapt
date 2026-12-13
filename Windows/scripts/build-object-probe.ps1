$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$out = Join-Path $root 'WindowsBuild'
$runtime = Join-Path $out 'object-runtime'
New-Item -ItemType Directory -Force $runtime | Out-Null
Copy-Item -LiteralPath "$out\objects\target\x86_64-pc-windows-msvc\release\cineadapt_objects.dll" -Destination "$runtime\cineadapt_objects.dll" -Force
$vs = 'C:\Program Files\Microsoft Visual Studio\18\Community'
$vc = (Get-ChildItem "$vs\VC\Tools\MSVC" -Directory | Sort-Object Name -Descending | Select-Object -First 1).FullName
$sdk = 'C:\Program Files (x86)\Windows Kits\10'
$version = (Get-ChildItem "$sdk\Include" -Directory | Sort-Object Name -Descending | Select-Object -First 1).Name
$includes = @("/I$vc\include", "/I$sdk\Include\$version\ucrt", "/I$sdk\Include\$version\shared", "/I$sdk\Include\$version\um")
$libs = @("/LIBPATH:$vc\lib\x64", "/LIBPATH:$sdk\Lib\$version\ucrt\x64", "/LIBPATH:$sdk\Lib\$version\um\x64")
& "$vc\bin\Hostx64\x64\cl.exe" /nologo /MT /O2 /EHsc @includes "$PSScriptRoot\..\native\ObjectDecoderProbe.cpp" "/Fo$out\ObjectDecoderProbe.obj" "/Fe$runtime\ObjectDecoderProbe.exe" /link /SUBSYSTEM:WINDOWS @libs
if ($LASTEXITCODE -ne 0) { throw 'Object decoder probe compilation failed' }
Get-ChildItem $runtime -File | ForEach-Object { Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256 } | Select-Object Hash,Path | ConvertTo-Json | Set-Content "$out\object-runtime-lock.json" -Encoding UTF8
Write-Output 'Built separate object-decoder probe. This does not enable object playback in the player.'
