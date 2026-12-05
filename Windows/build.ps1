param([switch]$Test, [switch]$IsolationCheck, [switch]$Run)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root 'WindowsBuild'
New-Item -ItemType Directory -Force $out | Out-Null
$compiler = 'C:\Program Files\Microsoft Visual Studio\18\Community\MSBuild\Current\Bin\Roslyn\csc.exe'
if (!(Test-Path $compiler)) { $compiler = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" }
$framework = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$references = @('System.dll','System.Core.dll','System.Windows.Forms.dll','System.Drawing.dll','System.Web.Extensions.dll','System.Management.dll') | ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$references += @('PresentationFramework.dll','PresentationCore.dll','WindowsBase.dll','WindowsFormsIntegration.dll') | ForEach-Object { '/reference:' + (Join-Path "$framework\WPF" $_) }
$references += '/reference:' + (Join-Path $framework 'System.Xaml.dll')
$sources = @(Get-ChildItem $PSScriptRoot -Filter '*.cs' | ForEach-Object FullName)
$resources = @(Get-ChildItem $PSScriptRoot -Filter '*.xaml' | ForEach-Object { '/resource:' + $_.FullName + ',CineAdapt.' + $_.Name })
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /langversion:5 "/win32manifest:$PSScriptRoot\app.manifest" "/out:$out\CineAdapt.exe" @references @resources @sources
if ($LASTEXITCODE -ne 0) { throw 'Windows compilation failed' }
& "$PSScriptRoot\build-container-probe.ps1"
if ($IsolationCheck) {
    $vs = 'C:\Program Files\Microsoft Visual Studio\18\Community'
    $vc = (Get-ChildItem "$vs\VC\Tools\MSVC" -Directory | Sort-Object Name -Descending | Select-Object -First 1).FullName
    $sdk = 'C:\Program Files (x86)\Windows Kits\10'
    $sdkVersion = (Get-ChildItem "$sdk\Include" -Directory | Sort-Object Name -Descending | Select-Object -First 1).Name
    $probe = Join-Path $out 'probe-runtime'
    New-Item -ItemType Directory -Force $probe | Out-Null
    $includes = @("/I$vc\include", "/I$sdk\Include\$sdkVersion\ucrt", "/I$sdk\Include\$sdkVersion\shared", "/I$sdk\Include\$sdkVersion\um")
    $libs = @("/LIBPATH:$vc\lib\x64", "/LIBPATH:$sdk\Lib\$sdkVersion\ucrt\x64", "/LIBPATH:$sdk\Lib\$sdkVersion\um\x64")
    & "$vc\bin\Hostx64\x64\cl.exe" /nologo /MT /O2 @includes "$PSScriptRoot\IsolationProbe.cpp" "/Fo$out\IsolationProbe.obj" "/Fe$probe\IsolationProbe.exe" /link /SUBSYSTEM:WINDOWS @libs
    if ($LASTEXITCODE -ne 0) { throw 'Isolation probe compilation failed' }
}
if ($Test -or $IsolationCheck) {
    if (Test-Path "$out\test-results.txt") { Remove-Item -LiteralPath "$out\test-results.txt" }
    $checkArgument = if ($IsolationCheck) { '--check-isolation' } else { '--self-test' }
    $process = Start-Process -FilePath "$out\CineAdapt.exe" -ArgumentList $checkArgument -WindowStyle Hidden -PassThru -Wait
    Write-Output ('Check process exit code: ' + $process.ExitCode)
    if (Test-Path "$out\test-results.txt") { Get-Content "$out\test-results.txt" }
    if ($process.ExitCode -ne 0) { throw 'Windows checks failed' }
}
if ($Run) { Start-Process -FilePath "$out\CineAdapt.exe" }
