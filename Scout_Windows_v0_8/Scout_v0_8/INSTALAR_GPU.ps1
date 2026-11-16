$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'INSTALAR_SEMANTICA.ps1') -Backend CUDA
exit $LASTEXITCODE
