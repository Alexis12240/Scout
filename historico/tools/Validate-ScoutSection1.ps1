param([string]$OutputDirectory)
$ErrorActionPreference='Stop'
$repoRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if(-not $OutputDirectory){$OutputDirectory=Join-Path $repoRoot ('.evaluation/section1-'+(Get-Date -Format 'yyyyMMdd-HHmmss'))}
$OutputDirectory=[IO.Path]::GetFullPath($OutputDirectory)
$evaluationRoot=[IO.Path]::GetFullPath((Join-Path $repoRoot '.evaluation'))+[IO.Path]::DirectorySeparatorChar
if(-not $OutputDirectory.StartsWith($evaluationRoot,[StringComparison]::OrdinalIgnoreCase)){throw 'El informe debe quedar dentro de .evaluation.'}
if(Test-Path -LiteralPath $OutputDirectory){throw 'Se requiere un directorio de evidencia nuevo.'}
New-Item -ItemType Directory -Path $OutputDirectory | Out-Null
& (Join-Path $PSScriptRoot 'Build-ScoutNative.ps1') 2>&1 | Out-File -LiteralPath (Join-Path $OutputDirectory 'native-build.log') -Encoding utf8
$checks=@(
    @{Name='Native';Args=@()},
    @{Name='Startup';Args=@()},
    @{Name='Identity';Args=@('--require-rust')},
    @{Name='Requirements';Args=@()},
    @{Name='Hybrid';Args=@()},
    @{Name='Jobs';Args=@()},
    @{Name='Scheduling';Args=@()},
    @{Name='Device';Args=@()},
    @{Name='Engine';Args=@()},
    @{Name='Batch';Args=@()},
    @{Name='Cache';Args=@()},
    @{Name='Pipeline';Args=@()},
    @{Name='Retrieval';Args=@()},
    @{Name='Metadata';Args=@()},
    @{Name='Pdf.Content';Args=@()},
    @{Name='Changes';Args=@()},
    @{Name='Security';Args=@()},
    @{Name='Extraction';Args=@()},
    @{Name='MediaIsolation';Args=@('--app-exe',(Join-Path $repoRoot 'src/Scout.App/bin/Release/net10.0-windows10.0.19041.0/Scout.exe'))}
)
$results=@()
Push-Location $repoRoot
try {
    foreach($check in $checks){
        $log=Join-Path $OutputDirectory ($check.Name+'.log')
        $watch=[Diagnostics.Stopwatch]::StartNew()
        $arguments=@('run','--project',('tests/Scout.'+$check.Name+'.Checks'),'-c','Release','--no-restore','-p:NuGetAudit=false','-p:UseSharedCompilation=false','--')+$check.Args
        & dotnet @arguments 2>&1 | Out-File -LiteralPath $log -Encoding utf8
        $code=$LASTEXITCODE
        $text=Get-Content -LiteralPath $log -Raw
        $passed=[regex]::Matches($text,'(?m)^PASS ').Count
        $summary=[regex]::Match($text,'(?m)^(?:PASS )?(\d+)(?:/\d+)? checks(?: passed|; parent)')
        $assertions=if($summary.Success){[int]$summary.Groups[1].Value}else{$null}
        $row=[ordered]@{suite=$check.Name;exit_code=$code;pass_lines=$passed;asserted_checks=$assertions;elapsed_ms=$watch.ElapsedMilliseconds;log=[IO.Path]::GetFileName($log)}
        $results+= $row
        $row | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $OutputDirectory ($check.Name+'.json')) -Encoding utf8
        Write-Output ($check.Name+': exit='+$code+', PASS='+$passed)
    }
} finally {Pop-Location}
@{schema=1;generated_utc=[DateTime]::UtcNow.ToString('o');scope='Fresh automated fixtures only; not physical power loss, UI acceptance, energy or multimodal quality';results=$results} | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'results.json') -Encoding utf8
Write-Output ('Evidence: '+$OutputDirectory)
if(@($results | Where-Object {$_.exit_code -ne 0}).Count -gt 0){throw 'Una o más suites fallaron; revisar results.json.'}
