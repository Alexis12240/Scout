$ErrorActionPreference = 'Stop'
try {
    $runtimePython = Join-Path $env:LOCALAPPDATA 'Scout\semantic-runtime\.venv\Scripts\python.exe'
    if (-not (Test-Path $runtimePython)) { throw 'No esta instalado el modulo semantico.' }
    Write-Output 'SCOUT_STAGE|1|Comprobando dependencias instaladas'
    & $runtimePython (Join-Path $PSScriptRoot 'semantic\verify_runtime.py')
    if ($LASTEXITCODE -ne 0) { throw 'Fallo la comprobacion de dependencias.' }
    Write-Output 'SCOUT_STAGE|6|Comprobacion aprobada; no se han cargado pesos'
    exit 0
} catch { Write-Output $_.Exception.Message; exit 1 }
