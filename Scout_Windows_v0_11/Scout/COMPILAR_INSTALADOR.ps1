param([string]$Makensis = '')
$ErrorActionPreference = 'Stop'
if (-not $Makensis) {
    $command = Get-Command makensis.exe -ErrorAction SilentlyContinue
    if ($command) { $Makensis = $command.Source }
    else { $Makensis = Join-Path ${env:ProgramFiles(x86)} 'NSIS\makensis.exe' }
}
if (-not (Test-Path $Makensis)) { throw 'Instala NSIS 3 desde https://nsis.sourceforge.io/Download o pasa -Makensis.' }
if (-not (Test-Path (Join-Path $PSScriptRoot 'app\Scout.exe'))) { throw 'Publica primero Scout con COMPILAR.ps1.' }
Push-Location (Join-Path $PSScriptRoot 'installer')
try {
    & $Makensis Scout.nsi
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo compilar ScoutSetup.' }
} finally { Pop-Location }
