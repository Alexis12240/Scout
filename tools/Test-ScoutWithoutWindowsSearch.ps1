$ErrorActionPreference='Stop'
$repoRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$output=Join-Path $repoRoot ('.evaluation/without-wsearch-'+(Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $output | Out-Null
$service=Get-Service -Name WSearch -ErrorAction SilentlyContinue
$initial=if($service){$service.Status.ToString()}else{'NotInstalled'}
$report=[ordered]@{schema=1;initial=$initial;stopped_observed=$false;test_exit=$null;restored=$false;startup_type_changed=$false}
Push-Location $repoRoot
try {
    if($service -and $service.Status -ne 'Stopped'){
        Stop-Service -Name WSearch -ErrorAction Stop
        $service.WaitForStatus('Stopped',[TimeSpan]::FromSeconds(30))
    }
    $observed=Get-Service -Name WSearch -ErrorAction SilentlyContinue
    if($observed -and $observed.Status -ne 'Stopped'){throw 'Windows Search no está detenido.'}
    $report.stopped_observed=$true
    & dotnet run --project tests/Scout.Startup.Checks -c Release --no-build --no-restore 2>&1 | Out-File -LiteralPath (Join-Path $output 'startup.log') -Encoding utf8
    $report.test_exit=$LASTEXITCODE
    $observed=Get-Service -Name WSearch -ErrorAction SilentlyContinue
    $report['service_still_stopped_after_test']=(-not $observed -or $observed.Status -eq 'Stopped')
    if($report.test_exit -ne 0 -or -not $report['service_still_stopped_after_test']){throw 'La prueba sin servicio no pasó.'}
} catch {$report['error']=$_.Exception.Message;throw}
finally {
    try {
        if($initial -eq 'Running'){
            $current=Get-Service WSearch
            if($current.Status -ne 'Running'){Start-Service -Name WSearch -ErrorAction Stop;$current.WaitForStatus('Running',[TimeSpan]::FromSeconds(30))}
            $report.restored=((Get-Service WSearch).Status -eq 'Running')
        } else {$report.restored=$true}
    } finally {
        $report | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $output 'result.json') -Encoding utf8
        Pop-Location
        Write-Output ('Evidence: '+$output)
    }
}
if(-not $report.restored){throw 'Restauración del estado original pendiente.'}
Write-Output 'PASS búsqueda WPF con Windows Search detenido; estado original restaurado.'
