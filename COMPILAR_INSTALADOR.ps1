param([string]$OutputDirectory,[switch]$FrameworkDependent)
$ErrorActionPreference='Stop'
$arguments=@{}
if ($OutputDirectory) { $arguments.OutputDirectory=$OutputDirectory }
if ($FrameworkDependent) { $arguments.FrameworkDependent=$true }
& (Join-Path $PSScriptRoot 'tools/Build-ScoutNativeSetup.ps1') @arguments
