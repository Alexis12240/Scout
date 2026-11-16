param([ValidateSet("CPU","CUDA")][string]$Backend="CPU", [switch]$Repair)
# Modulo opcional: no se ejecuta desde INSTALAR.cmd.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'PROGRESO_INSTALACION.ps1')
# Todos los procesos secundarios permanecen en el asistente y registran su salida.
$env:PYTHONUNBUFFERED = '1'
$env:PYTHONUTF8 = '1'
$env:PIP_NO_INPUT = '1'
$env:PIP_DISABLE_PIP_VERSION_CHECK = '1'
$env:PIP_PROGRESS_BAR = 'off' 
. (Join-Path $PSScriptRoot 'PLAN_SEMANTICA.ps1')
try {
    $logRoot = Join-Path $env:LOCALAPPDATA 'Scout\setup-logs'
    New-Item -ItemType Directory -Path $logRoot -Force | Out-Null
    $logPath = Join-Path $logRoot ('semantica-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.log')
    Start-Transcript -Path $logPath | Out-Null
    if (-not [Environment]::Is64BitOperatingSystem) { throw 'Se requiere Windows x64.' }
    if (Get-Process -Name Scout -ErrorAction SilentlyContinue) { throw 'Cierra Scout desde su bandeja antes de instalar el modulo.' }
    Write-ScoutStage 1 'Comprobando Python'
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
        & winget.exe install --id Python.Python.3.12 --exact --scope user --architecture x64 --silent --accept-package-agreements --accept-source-agreements
        if ($LASTEXITCODE -ne 0) { throw 'No se pudo instalar Python 3.12.' }
        if (-not (Test-Path $pythonPath)) { throw 'No se encontro Python 3.12. Reinicia la terminal y repite.' }
    }
    Write-ScoutStage 2 'Preparando entorno local'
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
    $state = $null
    $inspection = & $workerPython (Join-Path $PSScriptRoot 'semantic\inspect_runtime.py') $Backend
    if ($LASTEXITCODE -eq 0) {
        try { $state = ($inspection -join "`n") | ConvertFrom-Json } catch { $state = $null }
    }
    $plan = Get-ScoutSemanticPlan -Backend $Backend -State $state -Repair:$Repair
    if ($plan.Reuse) {
        Write-ScoutStage 4 'Reutilizando entorno compatible: no se instalarán paquetes'
    } else {
        if ($plan.PreviousBackend -ne 'missing' -and $plan.PreviousBackend -ne $Backend) {
            Write-Output ("Cambio solicitado: PyTorch " + $plan.PreviousBackend + " -> " + $Backend + ". Solo se sustituirá el backend seleccionado.")
        }
        if ($plan.InstallTorch) {
            Write-ScoutStage 3 ('Preparando PyTorch ' + $Backend)
            $pipArgs = @('-m','pip','install','--upgrade','torch==2.14.1','torchvision==0.29.1','--index-url',$torchIndex)
            if ($plan.ForceRepairTorch) { $pipArgs += @('--force-reinstall','--no-deps'); Write-Output 'Reparación explícita de PyTorch; se conservan sus dependencias compatibles.' }
            elseif ($plan.PreviousBackend -ne 'missing' -and $plan.PreviousBackend -ne $Backend) { $pipArgs += @('--force-reinstall','--no-deps') }
            & $workerPython @pipArgs
            if ($LASTEXITCODE -ne 0) { throw ('No se pudo preparar PyTorch ' + $Backend + '.') }
            if ($plan.ForceRepairTorch -or ($plan.PreviousBackend -ne 'missing' -and $plan.PreviousBackend -ne $Backend)) {
                # Resuelve dependencias adicionales del nuevo wheel sin reinstalar las ya compatibles.
                & $workerPython -m pip install 'torch==2.14.1' 'torchvision==0.29.1' --index-url $torchIndex
                if ($LASTEXITCODE -ne 0) { throw 'No se pudieron resolver las dependencias del nuevo backend.' }
            }
        } else { Write-Output 'PyTorch compatible: se conserva sin reinstalar.' }
        if ($plan.InstallRequirements) {
            Write-ScoutStage 4 'Preparando bibliotecas semánticas pendientes'
            $pipArgs = @('-m','pip','install','-r',(Join-Path $PSScriptRoot 'semantic\requirements.txt'))
            if ($plan.ForceRepairRequirements) { $pipArgs += @('--force-reinstall','--no-deps') }
            & $workerPython @pipArgs
            if ($LASTEXITCODE -ne 0) { throw 'No se pudieron preparar las bibliotecas semánticas.' }
            if ($plan.ForceRepairRequirements) {
                # Resuelve únicamente dependencias ausentes; no reemplaza el backend CUDA sano.
                & $workerPython -m pip install -r (Join-Path $PSScriptRoot 'semantic\requirements.txt')
                if ($LASTEXITCODE -ne 0) { throw 'No se pudieron resolver las dependencias semánticas.' }
            }
        }
    }
    Write-ScoutStage 5 'Comprobando componentes'
    & $workerPython (Join-Path $PSScriptRoot 'semantic\verify_runtime.py') --exact $(if ($Backend -eq 'CUDA') { '--cuda' })
    if ($LASTEXITCODE -ne 0) { throw 'La comprobacion de dependencias fallo.' }
    if ($Backend -eq 'CUDA') {
        & $workerPython (Join-Path $PSScriptRoot 'semantic\verify_gpu.py')
        if ($LASTEXITCODE -ne 0) { throw 'PyTorch CUDA instalado, pero la GPU no paso la prueba. Revisa controlador y registro; puedes reinstalar CPU.' }
    }
    Write-ScoutStage 6 'Dependencias semanticas listas' 
    Write-Host 'Listo. Abre Scout, activa el modulo en Preferencias > Semantica y selecciona Indexar por significado.' -ForegroundColor Green
    Write-Host 'El primer procesamiento descarga EmbeddingGemma 2. No se ha descargado ni cargado un modelo en este instalador.'
    exit 0
} catch { Write-Output ('ERROR: ' + $_.Exception.Message); Write-Output ('Registro: ' + $logPath); exit 1 } finally { try { Stop-Transcript | Out-Null } catch {} }
