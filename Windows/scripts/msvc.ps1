# Dot-source this file: finds the installed MSVC compiler and Windows SDK and sets $vc, $sdk, $sdkVersion, $includes and $libs.
# Any Visual Studio 2022 or later edition (Community, Professional, Enterprise or Build Tools) with the
# "Desktop development with C++" workload works. Nothing is installed or changed.
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = $null
if (Test-Path $vswhere) {
    $vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1
}
if (!$vs) { $vs = 'C:\Program Files\Microsoft Visual Studio\18\Community' }
if (!(Test-Path "$vs\VC\Tools\MSVC")) { throw 'MSVC not found. Install Visual Studio 2022 or later (or the Build Tools) with "Desktop development with C++".' }
$vc = (Get-ChildItem "$vs\VC\Tools\MSVC" -Directory | Sort-Object Name -Descending | Select-Object -First 1).FullName
$sdk = 'C:\Program Files (x86)\Windows Kits\10'
if (!(Test-Path "$sdk\Include")) { throw 'Windows 10/11 SDK not found. Add it in the Visual Studio Installer.' }
$sdkVersion = (Get-ChildItem "$sdk\Include" -Directory | Where-Object { Test-Path "$($_.FullName)\um\windows.h" } | Sort-Object Name -Descending | Select-Object -First 1).Name
$includes = @("/I$vc\include", "/I$sdk\Include\$sdkVersion\ucrt", "/I$sdk\Include\$sdkVersion\shared", "/I$sdk\Include\$sdkVersion\um")
$libs = @("/LIBPATH:$vc\lib\x64", "/LIBPATH:$sdk\Lib\$sdkVersion\ucrt\x64", "/LIBPATH:$sdk\Lib\$sdkVersion\um\x64")
