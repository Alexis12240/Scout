param([switch]$Repair)
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'INSTALAR_SEMANTICA.ps1') -Backend CUDA -Repair:$Repair
exit $LASTEXITCODE
