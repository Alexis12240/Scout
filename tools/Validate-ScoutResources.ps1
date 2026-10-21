param([string]$PythonPath)
$ErrorActionPreference = 'Stop'
$scoutRepo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$scoutEvidence = Join-Path $scoutRepo '.evaluation/resource-acceptance-current'
New-Item -ItemType Directory -Path $scoutEvidence -Force | Out-Null
if (-not $PythonPath) {
    $PythonPath = 'C:/Users/alexis/.cache/codex-runtimes/codex-primary-runtime/dependencies/python/python.exe'
    if (-not (Test-Path -LiteralPath $PythonPath)) { $PythonPath = (Get-Command python.exe -ErrorAction Stop).Source }
}
$scoutResults = [System.Collections.Generic.List[object]]::new()
function Invoke-ScoutCheck([string]$Name, [string]$Project, [string[]]$Arguments) {
    $scoutWatch = [Diagnostics.Stopwatch]::StartNew()
    $scoutArgs = @('run','--project', $Project, '-c','Release','--no-restore','--') + $Arguments
    & dotnet @scoutArgs 2>&1 | Tee-Object -FilePath (Join-Path $scoutEvidence "$Name.log")
    $scoutExit = $LASTEXITCODE
    $scoutResults.Add([pscustomobject]@{suite=$Name;exit_code=$scoutExit;elapsed_ms=$scoutWatch.ElapsedMilliseconds})
    $scoutResults | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $scoutEvidence 'results.json') -Encoding utf8
    if ($scoutExit -ne 0) { throw "Fallo en $Name; se conserva el log y el fixture original." }
}
function Get-ScoutFixture {
    $scoutCurrent = Get-Content -LiteralPath (Join-Path $scoutRepo '.evaluation/current-visible.json') -Raw | ConvertFrom-Json
    $scoutPath = [IO.Path]::GetFullPath($scoutCurrent.output)
    $scoutPrefix = [IO.Path]::GetFullPath((Join-Path $scoutRepo '.evaluation')) + [IO.Path]::DirectorySeparatorChar
    if (-not $scoutPath.StartsWith($scoutPrefix,[StringComparison]::OrdinalIgnoreCase)) { throw 'Fixture fuera del area de pruebas.' }
    return $scoutPath
}
Push-Location $scoutRepo
try {
    Invoke-ScoutCheck 'NativeBudget' 'tests/Scout.Llama.Checks' @('--budget')
    Invoke-ScoutCheck 'LlamaProtocol' 'tests/Scout.Llama.Checks' @()
    Invoke-ScoutCheck 'PythonProtocol' 'tests/Scout.Worker.Checks' @($PythonPath)
    Invoke-ScoutCheck 'Engine' 'tests/Scout.Engine.Checks' @()
    Invoke-ScoutCheck 'BudgetTrip' 'tests/Scout.Startup.Checks' @('--budget-trip')
    Write-Output 'CPU: cuando la ventana procese semantica, escribe scoutprobe-03 y luego galaxia. Espera resultados en cada consulta; no abras archivos.'
    Invoke-ScoutCheck 'EnduranceCpu' 'tests/Scout.Startup.Checks' @('--visible-endurance','--load-device','CPU')
    $scoutCpu = Get-ScoutFixture
    & $PythonPath tools/verify_resource_acceptance.py (Join-Path $scoutCpu 'load-result.json') (Join-Path $scoutEvidence 'cpu-verdict.json') --manual (Join-Path $scoutCpu 'manual-input-result.json')
    if ($LASTEXITCODE -ne 0) { throw 'La auditoria de CPU rechazo un criterio.' }
    Invoke-ScoutCheck 'EnduranceAuto' 'tests/Scout.Startup.Checks' @('--visible-endurance','--load-device','Auto','--manual-evidence',(Join-Path $scoutCpu 'manual-input-result.json'))
    $scoutAuto = Get-ScoutFixture
    & $PythonPath tools/verify_resource_acceptance.py (Join-Path $scoutAuto 'load-result.json') (Join-Path $scoutEvidence 'auto-verdict.json')
    if ($LASTEXITCODE -ne 0) { throw 'La auditoria de Auto rechazo un criterio.' }
    Write-Output "Protocolo terminado. Evidencia: $scoutEvidence"
} finally { Pop-Location }
