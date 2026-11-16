# Progreso por etapas: nunca presenta como porcentaje los bytes de una descarga.
function Write-ScoutStage {
    param([int]$Number, [string]$Message)
    Write-Output ('SCOUT_STAGE|' + $Number + '|' + $Message)
    if ($env:SCOUT_SETUP_PROGRESS) {
        $temporary = $env:SCOUT_SETUP_PROGRESS + '.tmp'
        @{ Stage=$Number; Total=6; Message=$Message } | ConvertTo-Json -Compress |
            Set-Content -LiteralPath $temporary -Encoding UTF8
        Move-Item -LiteralPath $temporary -Destination $env:SCOUT_SETUP_PROGRESS -Force
    }
}
