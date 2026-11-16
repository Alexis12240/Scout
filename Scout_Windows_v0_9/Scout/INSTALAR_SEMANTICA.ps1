param([ValidateSet("CPU","CUDA")][string]$Backend="CPU")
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
    $torchIndex = if ($Backend -eq 'CUDA') { 'https://download.pytorch.org/whl/cu130' } else { 'https://download.pytorch.org/whl/cpu' }
    if ($Backend -eq 'CUDA') {
        $nvidia = Get-CimInstance Win32_VideoController | Where-Object { $_.Name -match 'NVIDIA' }
        if (-not $nvidia) { throw 'No se detecto NVIDIA. Este instalador CUDA no acelera tarjetas AMD/Intel; usa CPU.' }
        Write-Host ('GPU detectada: ' + (($nvidia | ForEach-Object { $_.Name }) -join ', '))
    }
    $checkArguments = @((Join-Path $PSScriptRoot 'semantic\verify_runtime.py'), '--exact')
    if ($Backend -eq 'CUDA') { $checkArguments += '--cuda' }
    & $workerPython @checkArguments
    $dependenciesReady = $LASTEXITCODE -eq 0
    if (-not $dependenciesReady) {
    Write-Output ('SCOUT_STAGE|3|Instalando PyTorch ' + $Backend)
    Write-Host 'Instalando dependencias del dispositivo elegido. Esta descarga puede ocupar varios GB en disco...'
    & $workerPython -m pip install --upgrade pip
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo actualizar pip.' }
    & $workerPython -m pip install --upgrade --force-reinstall 'torch==2.14.1' 'torchvision==0.29.1' --index-url $torchIndex
    if ($LASTEXITCODE -ne 0) { throw ('No se pudo instalar PyTorch ' + $Backend + '.') }
    Write-Output 'SCOUT_STAGE|4|Instalando bibliotecas semanticas'
    & $workerPython -m pip install -r (Join-Path $PSScriptRoot 'semantic\requirements.txt')
    if ($LASTEXITCODE -ne 0) { throw 'No se pudieron instalar las dependencias semanticas.' }
    } else { Write-Output 'SCOUT_STAGE|4|Reutilizando dependencias verificadas' }
    Write-Output 'SCOUT_STAGE|5|Comprobando componentes'
    & $workerPython (Join-Path $PSScriptRoot 'semantic\verify_runtime.py')
    if ($LASTEXITCODE -ne 0) { throw 'La comprobacion de dependencias fallo.' }
    if ($Backend -eq 'CUDA') {
        & $workerPython (Join-Path $PSScriptRoot 'semantic\verify_gpu.py')
        if ($LASTEXITCODE -ne 0) { throw 'PyTorch CUDA instalado, pero la GPU no paso la prueba. Revisa controlador y registro; puedes reinstalar CPU.' }
    }
    Write-Output 'SCOUT_STAGE|6|Dependencias semanticas listas' 
    Write-Host 'Listo. Abre Scout, activa el modulo en Preferencias > Semantica y selecciona Indexar por significado.' -ForegroundColor Green
    Write-Host 'El primer procesamiento descarga EmbeddingGemma 2. No se ha descargado ni cargado un modelo en este instalador.'
    exit 0
} catch { Write-Host $_.Exception.Message -ForegroundColor Red; exit 1 }
