# Función pura: comprobación y plan separados de la instalación.
function Get-ScoutSemanticPlan {
    param([ValidateSet('CPU','CUDA')][string]$Backend, $State, [switch]$Repair)
    $torchReady = $null -ne $State -and $State.torchReady -eq $true
    $requirementsReady = $null -ne $State -and $State.requirementsReady -eq $true
    $importsReady = $null -ne $State -and $State.importsReady -eq $true
    # Una importación rota se repara por componente, sin reinstalar un entorno sano.
    $detailedInspection = $null -ne $State -and $null -ne $State.PSObject.Properties['torchImportsReady']
    $legacyBroken = -not $detailedInspection -and $torchReady -and $requirementsReady -and -not $importsReady
    $repairTorch = $legacyBroken -or ($detailedInspection -and $State.torchVersionsReady -and -not $State.torchImportsReady)
    # Un fallo de Torch puede impedir también importar transformers. Primero se repara
    # Torch; las bibliotecas sanas se conservan y la verificación comprueba el conjunto.
    $repairRequirements = $legacyBroken -or ($detailedInspection -and $requirementsReady -and $State.torchImportsReady -and -not $State.requirementsImportsReady)
    $brokenImports = $repairTorch -or $repairRequirements
    if ($brokenImports -and -not $Repair) {
        throw 'Hay componentes dañados. Selecciona Reparar componentes para reinstalar únicamente la parte que falla.'
    }
    [pscustomobject]@{
        InstallTorch = -not $torchReady -or $repairTorch
        InstallRequirements = -not $requirementsReady -or $repairRequirements
        ForceRepair = $brokenImports -and $Repair
        ForceRepairTorch = $repairTorch -and $Repair
        ForceRepairRequirements = $repairRequirements -and $Repair
        Reuse = $torchReady -and $requirementsReady -and $importsReady
        PreviousBackend = if ($State) { $State.backend } else { 'missing' }
        Backend = $Backend
    }
}
