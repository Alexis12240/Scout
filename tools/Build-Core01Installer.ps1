param([string]$Makensis)
$ErrorActionPreference='Stop'
$repoRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (-not $Makensis) {
    $command=Get-Command makensis.exe -ErrorAction SilentlyContinue
    if ($command) { $Makensis=$command.Source }
    else { $Makensis=Join-Path $repoRoot '.evaluation/nsis/nsis-3.11/makensis.exe' }
}
if (-not (Test-Path -LiteralPath $Makensis)) { throw 'Indica la ruta a NSIS mediante -Makensis.' }
Push-Location (Join-Path $repoRoot 'installer')
try {
    & $Makensis 'Scout.Core01.nsi'
    if ($LASTEXITCODE -ne 0) { throw 'Falló la creación del instalador CORE01.' }
} finally { Pop-Location }
