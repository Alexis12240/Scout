$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$temp = Join-Path ([IO.Path]::GetTempPath()) ('scout installer ' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp | Out-Null
$count = 0
try {
    foreach ($file in Get-ChildItem $root -Filter '*.ps1') {
        $parseErrors = $null; $tokens = $null
        [void][Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$tokens, [ref]$parseErrors)
        if ($parseErrors.Count) { throw ($file.Name + ': ' + ($parseErrors | Out-String)) }
        $count++
    }
    Copy-Item (Join-Path $root 'EJECUTAR_OPERACION.ps1') $temp
    $hostExe = Join-Path $PSHOME 'pwsh'
    if (-not (Test-Path $hostExe)) { $hostExe = Join-Path $PSHOME 'powershell.exe' }
    foreach ($operation in @('Scout','Semantica','Comprobar','Gpu')) {
        $filename = switch ($operation) { 'Scout' {'INSTALAR.ps1'} 'Semantica' {'INSTALAR_SEMANTICA.ps1'} 'Comprobar' {'VERIFICAR_SEMANTICA.ps1'} 'Gpu' {'INSTALAR_GPU.ps1'} }
        foreach ($scenario in @('success','failure','exception')) {
            $body = switch ($scenario) { 'success' {"Write-Output 'SCOUT_STAGE|6|Listo'; exit 0"} 'failure' {"Write-Output 'ERROR: fixture'; exit 1"} 'exception' {"throw 'fixture exception'"} }
            Set-Content -LiteralPath (Join-Path $temp $filename) -Value $body -Encoding UTF8
            $resultPath = Join-Path $temp ([Guid]::NewGuid().ToString('N') + '.json')
            & $hostExe -NoProfile -File (Join-Path $temp 'EJECUTAR_OPERACION.ps1') -Operacion $operation -Resultado $resultPath | Out-Null
            $exit = $LASTEXITCODE
            $result = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
            $expected = if ($scenario -eq 'success') { 0 } else { 1 }
            if ($exit -ne $expected -or $result.ExitCode -ne $expected -or $result.Operation -ne $operation) { throw "$operation/${scenario}: resultado incorrecto" }
            $count++
        }
    }
    # Ejecuta el mismo callback del asistente con controles simulados, sin WPF.
    $gui = Get-Content (Join-Path $root 'INSTALADOR_GRAFICO.ps1') -Raw
    $tickText = [regex]::Match($gui, '(?s)\$timer.Add_Tick\(\{(.*?)\r?\n\}\)').Groups[1].Value
    if (-not $tickText) { throw 'No se encontro el callback del asistente.' }
    $tick = [scriptblock]::Create($tickText)
    foreach ($scenario in @('success','failure','missing','invalid','wrong-operation','missing-code')) {
        $script:outputPath = Join-Path $temp 'output.log'; $script:errorPath = Join-Path $temp 'error.log'
        $script:resultPath = Join-Path $temp ($scenario + '.json'); $script:operationName = 'Scout'; $script:stageNumber = 0
        Set-Content $script:outputPath 'SCOUT_STAGE|6|Scout instalado'; Set-Content $script:errorPath ''
        switch ($scenario) {
            'success' { Set-Content $script:resultPath '{"ExitCode":0,"Operation":"Scout"}' }
            'failure' { Set-Content $script:resultPath '{"ExitCode":1,"Operation":"Scout","Message":"fixture failure"}' }
            'invalid' { Set-Content $script:resultPath 'bad json' }
            'wrong-operation' { Set-Content $script:resultPath '{"ExitCode":0,"Operation":"Semantica"}' }
            'missing-code' { Set-Content $script:resultPath '{"Operation":"Scout"}' }
        }
        $controls = @{}
        foreach ($name in @('AppButton','SemanticButton','VerifyButton','GpuButton','Status','Progress','Stage','Log','OpenButton','CloseButton')) { $controls[$name] = [pscustomobject]@{Text='';Value=0;IsEnabled=$false} }
        $controls.Log | Add-Member ScriptMethod ScrollToEnd {}
        $timer = [pscustomobject]@{}; $timer | Add-Member ScriptMethod Stop {}
        $script:running = [pscustomobject]@{HasExited=$true}
        $script:running | Add-Member ScriptMethod WaitForExit {}
        $script:running | Add-Member ScriptMethod Dispose {}
        if (-not $env:LOCALAPPDATA) { $env:LOCALAPPDATA = $temp }
        & $tick
        $success = $controls.Status.Text -eq 'Operacion completada.'
        if ($success -ne ($scenario -eq 'success') -or -not $controls.CloseButton.IsEnabled -or $null -ne $script:running) { throw "UI/$scenario incorrecto: $($controls.Status.Text)" }
        if ($success -and $controls.Progress.Value -ne 6) { throw 'Progreso final incompleto.' }
        $count++
    }
    . (Join-Path $root 'PLAN_SEMANTICA.ps1')
    $ready = [pscustomobject]@{torchReady=$true;requirementsReady=$true;importsReady=$true;backend='CUDA'}
    foreach ($repair in @($false,$true)) {
        $plan = Get-ScoutSemanticPlan -Backend CUDA -State $ready -Repair:$repair
        if (-not $plan.Reuse -or $plan.InstallTorch -or $plan.InstallRequirements) { throw 'El entorno compatible no se conserva.' }
        $count++
    }
    $librariesMissing = [pscustomobject]@{torchReady=$true;requirementsReady=$false;importsReady=$false;backend='CUDA'}
    $plan = Get-ScoutSemanticPlan -Backend CUDA -State $librariesMissing
    if ($plan.InstallTorch -or -not $plan.InstallRequirements) { throw 'Una biblioteca pendiente reinstala PyTorch.' }; $count++
    $backendMismatch = [pscustomobject]@{torchReady=$false;requirementsReady=$true;importsReady=$true;backend='CPU'}
    $plan = Get-ScoutSemanticPlan -Backend CUDA -State $backendMismatch
    if (-not $plan.InstallTorch -or $plan.InstallRequirements -or $plan.PreviousBackend -ne 'CPU') { throw 'Cambio de backend incorrecto.' }; $count++
    $broken = [pscustomobject]@{torchReady=$true;requirementsReady=$true;importsReady=$false;backend='CUDA'}
    $blocked = $false
    try { Get-ScoutSemanticPlan -Backend CUDA -State $broken | Out-Null } catch { $blocked = $true }
    if (-not $blocked) { throw 'La reparación implícita no fue bloqueada.' }; $count++
    $plan = Get-ScoutSemanticPlan -Backend CUDA -State $broken -Repair
    if (-not $plan.ForceRepair -or -not $plan.InstallTorch -or -not $plan.InstallRequirements) { throw 'No se planificó la reparación explícita.' }; $count++
    $plan = Get-ScoutSemanticPlan -Backend CPU -State $null
    if (-not $plan.InstallTorch -or -not $plan.InstallRequirements -or $plan.Reuse) { throw 'Entorno nuevo incorrecto.' }; $count++
    $brokenLibraries = [pscustomobject]@{torchReady=$true;torchVersionsReady=$true;requirementsReady=$true;importsReady=$false;backend='CUDA';torchImportsReady=$true;requirementsImportsReady=$false}
    $plan = Get-ScoutSemanticPlan -Backend CUDA -State $brokenLibraries -Repair
    if ($plan.InstallTorch -or $plan.ForceRepairTorch -or -not $plan.ForceRepairRequirements) { throw 'Reparar una biblioteca reinstala CUDA sano.' }; $count++
    $brokenTorch = [pscustomobject]@{torchReady=$false;torchVersionsReady=$true;requirementsReady=$true;importsReady=$false;backend='missing';torchImportsReady=$false;requirementsImportsReady=$false}
    $plan = Get-ScoutSemanticPlan -Backend CUDA -State $brokenTorch -Repair
    if (-not $plan.ForceRepairTorch -or $plan.ForceRepairRequirements -or $plan.InstallRequirements) { throw 'La reparación de Torch reinstala bibliotecas sin necesidad.' }; $count++
    $blocked = $false
    try { Get-ScoutSemanticPlan -Backend CUDA -State $brokenTorch | Out-Null } catch { $blocked = $true }
    if (-not $blocked) { throw 'Torch dañado no requiere reparación explícita.' }; $count++
    . (Join-Path $root 'PROGRESO_INSTALACION.ps1')
    $previousProgress = $env:SCOUT_SETUP_PROGRESS
    try {
        $env:SCOUT_SETUP_PROGRESS = Join-Path $temp 'stage.json'
        Write-ScoutStage 3 'Preparando GPU' | Out-Null
        $stage = Get-Content $env:SCOUT_SETUP_PROGRESS -Raw | ConvertFrom-Json
        if ($stage.Stage -ne 3 -or $stage.Total -ne 6 -or $stage.Message -ne 'Preparando GPU') { throw 'Progreso estructurado incorrecto.' }; $count++
        # El progreso permanece disponible aunque el registro rote o contenga miles de líneas.
        $script:stagePath = $env:SCOUT_SETUP_PROGRESS
        $script:running = [pscustomobject]@{HasExited=$false}
        $controls.Progress.Value = 0
        & $tick
        if ($controls.Progress.Value -ne 2 -or $controls.Status.Text -ne 'Preparando GPU') { throw 'El asistente depende del registro completo para mostrar progreso.' }; $count++
    } finally { $env:SCOUT_SETUP_PROGRESS = $previousProgress }
    Write-Output "$count comprobaciones del instalador aprobadas. WPF nativo pendiente de verificar en Windows."
} finally {
    Remove-Item -LiteralPath $temp -Recurse -Force
}
