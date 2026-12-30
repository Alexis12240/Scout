<#
.SYNOPSIS
  Instala el auxiliar de la tecla Windows para una vista previa, lo pasa a otra copia y lo quita.
.DESCRIPTION
  Solo para la maquina desechable de GitHub Actions: necesita administrador y escribe en
  Program Files, en el Programador de tareas y en el perfil normal de Scout.
  Archivo en ASCII a proposito: Windows PowerShell 5.1 lee mal UTF-8 sin BOM.
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Preview)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Esta prueba instala el auxiliar: solo corre en GitHub Actions.' }

$first = (Resolve-Path -LiteralPath $Preview).Path
$second = Join-Path $env:RUNNER_TEMP 'otra-copia'
Copy-Item -LiteralPath $first -Destination $second -Recurse
$helpers = Join-Path $env:ProgramFiles 'Scout Keyboard'

function Install-For([string]$copy) {
    $client = Join-Path $copy 'Scout.exe'
    $run = Start-Process (Join-Path $copy 'keyboard\Scout.KeyBridge.exe') -ArgumentList '--install-client', "`"$client`"" -PassThru
    if (-not $run.WaitForExit(90000)) { $run.Kill($true); throw 'El auxiliar no termino de instalarse.' }
    if ($run.ExitCode -ne 0) {
        Get-ChildItem ([IO.Path]::GetTempPath()) -Filter 'Scout-KeyBridge-Error-*.json' | Get-Content | Write-Host
        throw "No se instalo para $client (codigo $($run.ExitCode))."
    }
    $owners = @(Get-ChildItem $helpers -Directory | Where-Object Name -NotMatch '\.' | ForEach-Object { Join-Path $_.FullName 'owner.json' })
    $served = (Get-Content -LiteralPath $owners[0] -Raw | ConvertFrom-Json).Client
    if ($owners.Count -ne 1 -or $served -ne $client) { throw "El auxiliar atiende a $served y no a $client." }
    Write-Host "PASS el auxiliar atiende a $client"
}

# Con $late, el auxiliar no puede empezar hasta pasados unos segundos, como en un inicio de Windows cargado.
function Test-Connected([string]$copy, [string]$late) {
    $health = Join-Path $env:LOCALAPPDATA 'Scout\shortcut-health-v1.json'
    Remove-Item -LiteralPath $health -ErrorAction SilentlyContinue
    $exe = Join-Path $copy 'Scout.exe'
    if ($late) {
        Disable-ScheduledTask -TaskName $late | Out-Null
        # El de antes espera medio minuto por si Scout vuelve; al iniciar Windows no hay ninguno.
        Get-Process Scout.KeyBridge -ErrorAction SilentlyContinue | Stop-Process -Force
        Start-Sleep -Seconds 1
    }
    $scout = Start-Process $exe -PassThru
    if ($late) { Start-Sleep -Seconds 12; if (Test-Path -LiteralPath $health) { throw 'El auxiliar no debia poder empezar.' }; Enable-ScheduledTask -TaskName $late | Out-Null }
    $connected = $false
    for ($i = 0; $i -lt 50 -and -not $connected; $i++) {
        Start-Sleep -Seconds 1
        if (Test-Path -LiteralPath $health) { $connected = (Get-Content -LiteralPath $health -Raw | ConvertFrom-Json).Connected }
    }
    if ($connected) {
        Get-Content -LiteralPath $health -Raw | Write-Host
        # Quien lo arranca se va enseguida: queda un solo proceso, y sigue vivo sin el.
        for ($i = 0; $i -lt 20 -and (Get-Process Scout.KeyBridge.Launch -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Seconds 1 }
        if (Get-Process Scout.KeyBridge.Launch -ErrorAction SilentlyContinue) { throw 'Quien arranca el auxiliar se quedo abierto.' }
        Start-Sleep -Seconds 3
        if (@(Get-Process Scout.KeyBridge -ErrorAction SilentlyContinue).Count -ne 1) { throw 'El auxiliar no siguio abierto por si solo.' }
        Write-Host 'PASS el auxiliar es un solo proceso'
    }
    Get-Process Scout.KeyBridge* -ErrorAction SilentlyContinue |
        Format-Table Name, @{ n = 'PrivadaMiB'; e = { [math]::Round($_.PrivateMemorySize64 / 1MB, 1) } } -AutoSize | Out-String | Write-Host
    [pscustomobject]@{ Connected = $connected; Process = $scout; Exe = $exe }
}

function Close-Scout($open) {
    Start-Process $open.Exe -ArgumentList '--exit' -Wait
    if (-not $open.Process.WaitForExit(60000)) { $open.Process.Kill($true); throw 'Scout no atendio --exit.' }
}

# La tecla Windows viene apagada de fabrica.
$profileFolder = Join-Path $env:LOCALAPPDATA 'Scout'
if (Test-Path -LiteralPath (Join-Path $profileFolder 'settings.json')) { throw 'Ya hay un perfil de Scout en esta maquina.' }
New-Item -ItemType Directory -Force $profileFolder | Out-Null
Set-Content -LiteralPath (Join-Path $profileFolder 'settings.json') -Value '{"UseWindowsKey":true}' -Encoding ascii

try {
    Install-For $first
    $open = Test-Connected $first
    if (-not $open.Connected) { throw 'Scout abierto no quedo conectado con su auxiliar.' }
    Write-Host 'PASS Scout y su auxiliar estan conectados'
    # Con Scout abierto, como cuando se pulsa el boton en Ajustes.
    Install-For $first
    Write-Host 'PASS se puede preparar con Scout abierto'
    Close-Scout $open

    Install-For $second
    $open = Test-Connected $second
    if (-not $open.Connected) { throw 'La otra copia no quedo conectada con el auxiliar.' }
    Write-Host 'PASS la otra copia queda conectada'
    # Si el auxiliar se cierra, Scout lo llama otra vez.
    $health = Join-Path $env:LOCALAPPDATA 'Scout\shortcut-health-v1.json'
    Get-Process Scout.KeyBridge -ErrorAction Stop | Stop-Process -Force
    Start-Sleep -Seconds 1
    Remove-Item -LiteralPath $health -ErrorAction SilentlyContinue
    for ($i = 0; $i -lt 60 -and -not (Test-Path -LiteralPath $health); $i++) { Start-Sleep -Seconds 1 }
    if (-not (Test-Path -LiteralPath $health)) { throw 'Scout no volvio a llamar al auxiliar que se cerro.' }
    Write-Host 'PASS Scout vuelve a llamar al auxiliar que se cerro'
    Close-Scout $open

    $task = @(Get-ScheduledTask -TaskName 'Scout Keyboard Bridge*')[0].TaskName
    $open = Test-Connected $second $task
    if (-not $open.Connected) { throw 'Scout dejo de llamar al auxiliar que tardo en empezar.' }
    Write-Host 'PASS Scout insiste hasta que el auxiliar empieza'
    Close-Scout $open
}
finally {
    Get-ChildItem $helpers -Directory -ErrorAction SilentlyContinue | Where-Object Name -NotMatch '\.' | ForEach-Object {
        Start-Process (Join-Path $_.FullName 'Scout.KeyBridge.exe') -ArgumentList '--remove' -Wait
    }
}
