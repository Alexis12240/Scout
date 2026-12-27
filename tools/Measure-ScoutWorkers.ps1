<#
.SYNOPSIS
  Mide los procesos auxiliares de Scout recien abiertos, sin motor ni modelo cargado.
.DESCRIPTION
  Abre cada uno, espera a que quede en reposo y muestra su memoria privada y si cargo WPF.
  Archivo en ASCII a proposito: Windows PowerShell 5.1 lee mal UTF-8 sin BOM.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Scout,
    # Falla si un proceso auxiliar vuelve a cargar la interfaz.
    [switch]$RequireLight
)
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $Scout).Path
$workers = [ordered]@{
    'dictado'   = @('--dictation-worker')
    'busqueda'  = @('--native-embedding-worker')
    'imagenes'  = @('--media-visual-worker', '--server')
    'texto-ocr' = @('--media-ocr-worker', '--server')
}
$running = foreach ($name in $workers.Keys) {
    $info = [System.Diagnostics.ProcessStartInfo]::new($exe)
    $info.UseShellExecute = $false; $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true; $info.RedirectStandardOutput = $true; $info.RedirectStandardError = $true
    foreach ($argument in $workers[$name]) { $info.ArgumentList.Add($argument) }
    [pscustomobject]@{ Name = $name; Process = [System.Diagnostics.Process]::Start($info) }
}
try {
    Start-Sleep -Seconds 10
    $rows = foreach ($worker in $running) {
        $process = $worker.Process; $process.Refresh()
        if ($process.HasExited) { throw "$($worker.Name) se cerro solo (codigo $($process.ExitCode))." }
        [pscustomobject]@{
            Proceso    = $worker.Name
            PrivadaMiB = [math]::Round($process.PrivateMemorySize64 / 1MB, 1)
            EnUsoMiB   = [math]::Round($process.WorkingSet64 / 1MB, 1)
            CpuMs      = [math]::Round($process.TotalProcessorTime.TotalMilliseconds)
            Modulos    = $process.Modules.Count
            CargaWpf   = [bool]($process.Modules | Where-Object { $_.ModuleName -like 'PresentationFramework*' })
        }
    }
    $rows | Format-Table -AutoSize | Out-String | Write-Host
    if ($RequireLight -and ($rows | Where-Object CargaWpf)) { throw 'Un proceso auxiliar carga la interfaz de Scout.' }
    # El dictado espera 30 s su primer mensaje y despues deberia cerrarse solo.
    $dictation = $running[0].Process
    $closed = $dictation.WaitForExit(27000)
    Write-Host "El proceso de dictado sin uso se cierra solo a los 30 s: $closed"
}
finally {
    foreach ($worker in $running) {
        if (-not $worker.Process.HasExited) { $worker.Process.StandardInput.Close() }
        if (-not $worker.Process.WaitForExit(5000)) { $worker.Process.Kill($true) }
        $worker.Process.Dispose()
    }
}
