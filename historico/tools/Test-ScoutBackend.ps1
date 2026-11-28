param([string]$OutputDirectory)
$ErrorActionPreference='Stop'
$repoRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if(-not $OutputDirectory){$OutputDirectory=Join-Path $repoRoot '.evaluation/backend-consolidation'}
New-Item -ItemType Directory -Force $OutputDirectory | Out-Null
$suites=@('Scout.Backend.Checks','Scout.Documents.Checks','Scout.Pipeline.Checks','Scout.Llama.Checks','Scout.Hybrid.Checks','Scout.Retrieval.Checks','Scout.Jobs.Checks','Scout.Changes.Checks','Scout.Engine.Checks','Scout.Native.Checks','Scout.Security.Checks','Scout.Extraction.Checks','Scout.Index.Checks')
$results=@()
Push-Location $repoRoot
try {
    foreach($suite in $suites){
        $watch=[Diagnostics.Stopwatch]::StartNew()
        $log=Join-Path $OutputDirectory ($suite+'.log')
        & dotnet run --project (Join-Path 'tests' $suite) -c Release --no-restore *> $log
        $exit=$LASTEXITCODE
        $results += [pscustomobject]@{suite=$suite;exitCode=$exit;seconds=$watch.Elapsed.TotalSeconds;log=$log}
        Write-Output ("{0}: exit={1}, {2:F2}s" -f $suite,$exit,$watch.Elapsed.TotalSeconds)
    }
} finally {
    Pop-Location
    $results | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $OutputDirectory 'results.json') -Encoding utf8
}
if($results.Where({$_.exitCode -ne 0}).Count){throw 'Backend checks failed; see the individual logs.'}
