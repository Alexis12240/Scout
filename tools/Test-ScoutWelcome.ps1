<#
.SYNOPSIS
  Abre Scout de verdad, como quien lo instala o lo actualiza, y comprueba que saluda una sola vez.
.DESCRIPTION
  Usa cuatro perfiles aparte, que borra al terminar. No toca %LOCALAPPDATA%\Scout.
  Archivo en ASCII a proposito: Windows PowerShell 5.1 lee mal UTF-8 sin BOM.
.EXAMPLE
  .\tools\Test-ScoutWelcome.ps1 -Scout out\preview\Scout.exe
#>
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Scout)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$exe = (Resolve-Path -LiteralPath $Scout).Path
$root = Join-Path ([IO.Path]::GetTempPath()) ('scout-welcome-' + [guid]::NewGuid().ToString('N'))

# Wizard: el recorrido. Greeting: el saludo. Los botones se buscan por su nombre interno, igual en cualquier idioma.
$cases = @(
    @{ Name = 'clean install'; Expect = 'SkipButton'; Settings = $null; Build = $null }
    @{ Name = 'from 0.13.55'; Expect = 'SkipButton'; Settings = @{ IdentityVersion = 1 }; Build = $null }
    @{ Name = 'from the version before'; Expect = 'GreetingStart'; Settings = @{ IdentityVersion = 1; OnboardingCompleted = $true; LastSeenVersion = '0.13.99' }; Build = $null }
    @{ Name = 'another download of the same version'; Expect = 'GreetingStart'; Settings = @{ IdentityVersion = 1; OnboardingCompleted = $true; LastSeenVersion = '{current}' }; Build = 'another' }
)

function Find-Control($process, [string]$id) {
    $mine = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
    $named = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    foreach ($window in [Windows.Automation.AutomationElement]::RootElement.FindAll('Children', $mine)) {
        $found = $window.FindFirst('Descendants', $named)
        if ($found -and -not $found.Current.IsOffscreen) { return $found }
    }
}
function Wait-Control($process, [string]$id, [int]$seconds = 40) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    while ($clock.Elapsed.TotalSeconds -lt $seconds) {
        if ($process.HasExited) { throw "Scout se cerro solo (codigo $($process.ExitCode))." }
        $found = Find-Control $process $id
        if ($found) { return $found }
        Start-Sleep -Milliseconds 300
    }
}
function Open-Scout($case) { $case.Process = Start-Process $exe -ArgumentList '--data-directory', ('"' + $case.Data + '"') -PassThru }
function Close-Scout($case) {
    Start-Process $exe -ArgumentList '--data-directory', ('"' + $case.Data + '"'), '--exit' -Wait
    if (-not $case.Process.WaitForExit(60000)) { throw "$($case.Name): Scout no atendio --exit." }
}

try {
    $current = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion.Split('+')[0]
    $number = 0
    foreach ($case in $cases) {
        $case.Data = Join-Path $root ('p' + $number++)
        New-Item -ItemType Directory -Force $case.Data | Out-Null
        if ($case.Settings) { ($case.Settings | ConvertTo-Json).Replace('{current}', $current) | Set-Content (Join-Path $case.Data 'settings.json') -Encoding ascii }
        if ($case.Build) { Set-Content (Join-Path $case.Data 'greeted-build') $case.Build -Encoding ascii }
        Open-Scout $case
    }
    foreach ($case in $cases) {
        $button = Wait-Control $case.Process $case.Expect
        if (-not $button) { throw "$($case.Name): no salio al abrir Scout ($($case.Expect))." }
        $button.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
        if (-not (Wait-Control $case.Process 'QueryBox')) { throw "$($case.Name): al cerrarlo no quedo el buscador." }
        Write-Host "PASS $($case.Name): sale al abrir Scout por primera vez"
        Close-Scout $case
    }
    foreach ($case in $cases) { Open-Scout $case }
    foreach ($case in $cases) { if (-not (Wait-Control $case.Process 'QueryBox')) { throw "$($case.Name): la segunda vez no abrio el buscador." } }
    Start-Sleep -Seconds 4
    foreach ($case in $cases) {
        foreach ($id in 'SkipButton', 'GreetingStart') { if (Find-Control $case.Process $id) { throw "$($case.Name): volvio a salir la segunda vez ($id)." } }
        Write-Host "PASS $($case.Name): no se repite"
        Close-Scout $case
    }
}
finally {
    foreach ($case in $cases) { if ($case.Process -and -not $case.Process.HasExited) { $case.Process.Kill() } }
    Start-Sleep -Milliseconds 500
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
}
