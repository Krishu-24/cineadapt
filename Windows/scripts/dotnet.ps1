# Dot-source this file: it points the project-local .NET SDK at project-local folders for this
# PowerShell process only. Nothing is installed or changed system-wide.
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$sdk = Join-Path $root 'WindowsBuild\dotnet'
if (!(Test-Path (Join-Path $sdk 'dotnet.exe'))) { throw 'Project-local .NET SDK missing. Run Windows/scripts/setup-dotnet.ps1 -Approved after reviewing Windows/DEPENDENCIES.md.' }
$env:DOTNET_ROOT = $sdk
$env:DOTNET_CLI_HOME = Join-Path $root 'WindowsBuild\dotnet-home'
$env:NUGET_PACKAGES = Join-Path $root 'WindowsBuild\nuget'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = '0'
$env:MSBUILDDISABLENODEREUSE = '1'
$dotnet = Join-Path $sdk 'dotnet.exe'
