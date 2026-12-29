<#
.SYNOPSIS
  Mide en que gasta procesador Scout oculto cuando ya no tiene archivos por leer. Perfil aparte y archivos inventados.
  Solo para comparar en la nube. Archivo en ASCII a proposito.
#>
param([Parameter(Mandatory)][string]$Scout, [string]$Name = 'work', [int]$Files = 3000, [switch]$Shown, [string]$Extension = '.txt', [switch]$Saving, [int]$Minutes = 15, [string]$Out = 'out/memory')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
$exe = (Resolve-Path -LiteralPath $Scout).Path
New-Item -ItemType Directory -Force $Out | Out-Null
$root = Join-Path ([IO.Path]::GetTempPath()) ('scout-work-' + [guid]::NewGuid().ToString('N'))
$library = Join-Path $env:RUNNER_TEMP 'scout-work-library'
New-Item -ItemType Directory -Force $root, $library | Out-Null
for ($i = 0; $i -lt $Files; $i++) {
    $folder = Join-Path $library ('carpeta ' + [math]::Floor($i / 100))
    if ($i % 100 -eq 0) { New-Item -ItemType Directory -Force $folder | Out-Null }
    [IO.File]::WriteAllText((Join-Path $folder "documento inventado $i$Extension"), "Texto inventado numero $i para medir el trabajo con Scout oculto.")
}
$version = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion.Split('+')[0]
@{ IdentityVersion = 1; OnboardingCompleted = $true; LastSeenVersion = $version; Roots = @($library) } | ConvertTo-Json | Set-Content (Join-Path $root 'settings.json') -Encoding ascii
$process = Start-Process $exe -ArgumentList '--data-directory', ('"' + $root + '"'), '--background' -PassThru
try {
    if ($Shown) {
        Start-Sleep 60
        Start-Process $exe -ArgumentList '--data-directory', ('"' + $root + '"') -Wait
        Start-Sleep 3; [Windows.Forms.SendKeys]::SendWait('documento 12'); Start-Sleep 4
        1..3 | ForEach-Object { [Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep 1 }
    }
    $before = 0
    foreach ($minute in 1..$Minutes) {
        foreach ($half in 1..2) {
            # Como un programa que guarda: un archivo nuevo ocupa el lugar del anterior.
            if ($Saving -and $minute -gt $Minutes / 2) { $mine = Join-Path $library 'carpeta 0\documento que se guarda.bin'; [IO.File]::WriteAllText("$mine.tmp", (Get-Date).Ticks); Move-Item "$mine.tmp" $mine -Force }
            Start-Sleep 30
        }
        $process.Refresh(); $now = $process.TotalProcessorTime.TotalSeconds
        Write-Host ("{0} minute {1}: {2:F1} s of processor, {3:F0} MB private, {4:F0} MB in use" -f $Name, $minute, ($now - $before), ($process.PrivateMemorySize64 / 1MB), ($process.WorkingSet64 / 1MB)); $before = $now
    }
    if (-not $Saving) {
    $trace = Join-Path $Out "$Name.nettrace"
    dotnet-trace collect -p $process.Id --profile dotnet-sampled-thread-time --duration 00:01:00 -o $trace | Out-Null
    dotnet-trace report $trace topN -n 40 | Tee-Object (Join-Path $Out "$Name-exclusive.txt") | Write-Host
    dotnet-trace report $trace topN -n 90 --inclusive | Tee-Object (Join-Path $Out "$Name-inclusive.txt") | Write-Host
    }
    foreach ($thread in ($process.Threads | Sort-Object { $_.TotalProcessorTime } -Descending | Select-Object -First 8)) { Write-Host ("thread {0}: {1:F1} s" -f $thread.Id, $thread.TotalProcessorTime.TotalSeconds) }
}
finally { if (-not $process.HasExited) { $process.Kill($true) } }
