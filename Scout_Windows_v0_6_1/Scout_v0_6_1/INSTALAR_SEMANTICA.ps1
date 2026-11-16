# Modulo opcional: no se ejecuta desde INSTALAR.cmd.
$ErrorActionPreference = 'Stop'
try {
    if (-not [Environment]::Is64BitOperatingSystem) { throw 'Se requiere Windows x64.' }
    if (Get-Process -Name Scout -ErrorAction SilentlyContinue) { throw 'Cierra Scout desde su bandeja antes de instalar el modulo.' }
    Write-Output 'SCOUT_STAGE|1|Comprobando Python'
    $pythonPath = Join-Path $env:LOCALAPPDATA 'Programs\Python\Python312\python.exe'
    if (-not (Test-Path $pythonPath)) {
        $launcher = Get-Command py.exe -ErrorAction SilentlyContinue
        if ($launcher) {
            try { $candidate = & $launcher.Source -3.12 -c 'import sys; print(sys.executable)' 2>$null } catch { $candidate = $null }
            if ($LASTEXITCODE -eq 0 -and $candidate -and (Test-Path $candidate)) { $pythonPath = $candidate }
        }
    }
    if (-not (Test-Path $pythonPath)) {
        if (-not (Get-Command winget.exe -ErrorAction SilentlyContinue)) { throw 'Instala Python 3.12 x64 desde python.org y vuelve a ejecutar este archivo.' }
        Write-Host 'Instalando Python 3.12 para el modulo opcional...'
        & winget.exe install --id Python.Python.3.12 --exact --scope user --architecture x64 --accept-package-agreements --accept-source-agreements
        if ($LASTEXITCODE -ne 0) { throw 'No se pudo instalar Python 3.12.' }
        if (-not (Test-Path $pythonPath)) { throw 'No se encontro Python 3.12. Reinicia la terminal y repite.' }
    }
    Write-Output 'SCOUT_STAGE|2|Preparando entorno local'
    $runtimeRoot = Join-Path $env:LOCALAPPDATA 'Scout\semantic-runtime'
    $venvPath = Join-Path $runtimeRoot '.venv'
    $workerPython = Join-Path $venvPath 'Scripts\python.exe'
    New-Item -ItemType Directory -Path $runtimeRoot -Force | Out-Null
    if (-not (Test-Path $workerPython)) {
        & $pythonPath -m venv $venvPath
        if ($LASTEXITCODE -ne 0) { throw 'No se pudo crear el entorno de Python.' }
    }
    Write-Output 'SCOUT_STAGE|3|Instalando PyTorch CPU'
    Write-Host 'Instalando dependencias CPU. Esta descarga puede ocupar varios GB en disco...'
    & $workerPython -m pip install --upgrade pip
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo actualizar pip.' }
    & $workerPython -m pip install 'torch==2.14.1' 'torchvision==0.29.1' --index-url https://download.pytorch.org/whl/cpu
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo instalar PyTorch CPU.' }
    Write-Output 'SCOUT_STAGE|4|Instalando bibliotecas semanticas'
    & $workerPython -m pip install -r (Join-Path $PSScriptRoot 'semantic\requirements.txt')
    if ($LASTEXITCODE -ne 0) { throw 'No se pudieron instalar las dependencias semanticas.' }
    Write-Output 'SCOUT_STAGE|5|Comprobando componentes'
    & $workerPython (Join-Path $PSScriptRoot 'semantic\verify_runtime.py')
    if ($LASTEXITCODE -ne 0) { throw 'La comprobacion de dependencias fallo.' }
    Write-Output 'SCOUT_STAGE|6|Dependencias semanticas listas'
    Write-Host 'Listo. Abre Scout, activa el modulo en Apariencia y atajo y selecciona Indexar por significado.' -ForegroundColor Green
    Write-Host 'El primer procesamiento descarga EmbeddingGemma 2. No se ha descargado ni cargado un modelo en este instalador.'
    exit 0
} catch { Write-Host $_.Exception.Message -ForegroundColor Red; exit 1 }
