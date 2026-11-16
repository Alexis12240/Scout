# Función pura: comprobación y plan separados de la instalación.
function Get-ScoutSemanticPlan {
    param([ValidateSet('CPU','CUDA')][string]$Backend, $State, [switch]$Repair)
    $torchReady = $null -ne $State -and $State.torchReady -eq $true
    $requirementsReady = $null -ne $State -and $State.requirementsReady -eq $true
    $importsReady = $null -ne $State -and $State.importsReady -eq $true
    # Repair no provoca descargas cuando las comprobaciones ya pasan.
    $brokenImports = $torchReady -and $requirementsReady -and -not $importsReady
    if ($brokenImports -and -not $Repair) {
        throw 'Las versiones coinciden pero hay componentes dañados. Selecciona Reparar componentes para reinstalarlos explícitamente.'
    }
    [pscustomobject]@{
        InstallTorch = -not $torchReady -or $brokenImports
        InstallRequirements = -not $requirementsReady -or $brokenImports
        ForceRepair = $brokenImports -and $Repair
        Reuse = $torchReady -and $requirementsReady -and $importsReady
        PreviousBackend = if ($State) { $State.backend } else { 'missing' }
        Backend = $Backend
    }
}
