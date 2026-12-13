param([switch]$Test, [switch]$IsolationCheck, [switch]$Run, [string]$RuntimePublicKey = '')
# Builds the .NET solution with the pinned project-local SDK (setup-dotnet.ps1), then the two
# first-party native probes with MSVC. Output goes to WindowsBuild\.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root 'WindowsBuild'
New-Item -ItemType Directory -Force $out | Out-Null
. "$PSScriptRoot\scripts\dotnet.ps1"
& $dotnet build "$PSScriptRoot\CineAdapt.Windows.slnx" -c Release --nologo -v q "-p:CineAdaptRuntimePublicKey=$RuntimePublicKey"
if ($LASTEXITCODE -ne 0) { throw 'Windows compilation failed' }
# Run the built executables the way a user would: their apphost must find the pinned runtime by itself.
Remove-Item Env:DOTNET_ROOT -ErrorAction SilentlyContinue
& "$PSScriptRoot\scripts\build-container-probe.ps1"
if ($IsolationCheck) {
    $vs = 'C:\Program Files\Microsoft Visual Studio\18\Community'
    $vc = (Get-ChildItem "$vs\VC\Tools\MSVC" -Directory | Sort-Object Name -Descending | Select-Object -First 1).FullName
    $sdk = 'C:\Program Files (x86)\Windows Kits\10'
    $sdkVersion = (Get-ChildItem "$sdk\Include" -Directory | Sort-Object Name -Descending | Select-Object -First 1).Name
    $probe = Join-Path $out 'probe-runtime'
    New-Item -ItemType Directory -Force $probe | Out-Null
    $includes = @("/I$vc\include", "/I$sdk\Include\$sdkVersion\ucrt", "/I$sdk\Include\$sdkVersion\shared", "/I$sdk\Include\$sdkVersion\um")
    $libs = @("/LIBPATH:$vc\lib\x64", "/LIBPATH:$sdk\Lib\$sdkVersion\ucrt\x64", "/LIBPATH:$sdk\Lib\$sdkVersion\um\x64")
    & "$vc\bin\Hostx64\x64\cl.exe" /nologo /MT /O2 @includes "$PSScriptRoot\native\IsolationProbe.cpp" "/Fo$out\IsolationProbe.obj" "/Fe$probe\IsolationProbe.exe" /link /SUBSYSTEM:WINDOWS @libs
    if ($LASTEXITCODE -ne 0) { throw 'Isolation probe compilation failed' }
}
if ($Test -or $IsolationCheck) {
    if (Test-Path "$out\test-results.txt") { Remove-Item -LiteralPath "$out\test-results.txt" }
    $checkArgument = if ($IsolationCheck) { 'isolation' } else { 'self-test' }
    $process = Start-Process -FilePath "$out\CineAdapt.Checks.exe" -ArgumentList $checkArgument -WindowStyle Hidden -PassThru -Wait
    Write-Output ('Check process exit code: ' + $process.ExitCode)
    if (Test-Path "$out\test-results.txt") { Get-Content "$out\test-results.txt" -Encoding UTF8 }
    if ($process.ExitCode -ne 0) { throw 'Windows checks failed' }
}
if ($Run) { Start-Process -FilePath "$out\CineAdapt.exe" }
