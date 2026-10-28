param([string]$OutputDirectory,[switch]$FrameworkDependent,[switch]$LegacyNsis,[string]$Makensis='')
$ErrorActionPreference='Stop'
if ($LegacyNsis) {
    & (Join-Path $PSScriptRoot 'tools/Build-Core01Installer.ps1') -Makensis $Makensis
    exit $LASTEXITCODE
}
$arguments=@{}
if ($OutputDirectory) { $arguments.OutputDirectory=$OutputDirectory }
if ($FrameworkDependent) { $arguments.FrameworkDependent=$true }
& (Join-Path $PSScriptRoot 'tools/Build-ScoutNativeSetup.ps1') @arguments
