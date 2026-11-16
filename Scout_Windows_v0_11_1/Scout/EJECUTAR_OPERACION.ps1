param(
    [Parameter(Mandatory=$true)][ValidateSet('Scout','Semantica','Comprobar','Gpu')][string]$Operacion,
    [Parameter(Mandatory=$true)][string]$Resultado,
    [ValidateSet('CPU','CUDA')][string]$Backend='CPU',
    [switch]$Repair,
    [string]$Progreso=''
)
# El archivo de resultado pertenece a una sola ejecucion. No depende de que
# Start-Process conserve un ExitCode disponible despues de terminar el hijo.
$ErrorActionPreference = 'Stop'
$previousProgress = $env:SCOUT_SETUP_PROGRESS
if ($Progreso) { $env:SCOUT_SETUP_PROGRESS = $Progreso }
$code = 1
$message = ''
try {
    $LASTEXITCODE = 0
    switch ($Operacion) {
        'Scout' { & (Join-Path $PSScriptRoot 'INSTALAR.ps1') -NoLaunch }
        'Semantica' { & (Join-Path $PSScriptRoot 'INSTALAR_SEMANTICA.ps1') -Backend $Backend -Repair:$Repair }
        'Gpu' { & (Join-Path $PSScriptRoot 'INSTALAR_GPU.ps1') -Repair:$Repair }
        'Comprobar' { & (Join-Path $PSScriptRoot 'VERIFICAR_SEMANTICA.ps1') }
    }
    if ($LASTEXITCODE -eq 0) { $code = 0 }
    else { $code = [int]$LASTEXITCODE; $message = 'La operacion termino con codigo ' + $code + '. Consulta el registro.' }
} catch {
    $message = $_.Exception.Message
    Write-Output ('ERROR: ' + $message)
} finally {
    $env:SCOUT_SETUP_PROGRESS = $previousProgress
    $temporary = $Resultado + '.tmp'
    @{ ExitCode = $code; Message = $message; Operation = $Operacion } |
        ConvertTo-Json -Compress | Set-Content -LiteralPath $temporary -Encoding UTF8
    Move-Item -LiteralPath $temporary -Destination $Resultado -Force
}
exit $code
