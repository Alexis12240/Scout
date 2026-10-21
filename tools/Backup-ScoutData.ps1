param([string]$Source=(Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'Scout'))
$ErrorActionPreference='Stop'
$scoutActive=@(Get-CimInstance Win32_Process -Filter "Name='Scout.exe' OR Name='llama-server.exe' OR Name='python.exe' OR Name='pythonw.exe'" | Where-Object { $_.Name -eq 'Scout.exe' -or $_.CommandLine -like '*embedding_worker.py*' -or $_.ExecutablePath -like '*\Scout\semantic-runtime\*' -and $_.CommandLine -notlike '*compare_embedding_backends.py*' })
if($scoutActive.Count -gt 0){throw 'Cierra Scout y su motor antes del respaldo.'}
$scoutStamp=[TimeZoneInfo]::ConvertTimeBySystemTimeZoneId([DateTime]::UtcNow,'Eastern Standard Time (Mexico)').ToString('yyyy-MM-dd_HHmmss')
$scoutRoot=Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$scoutDestination=Join-Path (Join-Path $scoutRoot 'backups') $scoutStamp
if(Test-Path -LiteralPath $scoutDestination){throw 'El destino ya existe.'}
$scoutFiles=@(Get-ChildItem -LiteralPath $Source -File | Where-Object { $_.Name -like '*.sqlite*' -or $_.Name -like 'settings.json*' })
foreach($scoutRequired in @('settings.json','index.sqlite','semantic.sqlite')){if($scoutFiles.Name -notcontains $scoutRequired){throw "Falta $scoutRequired"}}
New-Item -ItemType Directory -Path $scoutDestination | Out-Null
# Hold every database and existing WAL against writes throughout the copy.
# If any writer still owns one of these files, fail instead of copying a live DB.
$scoutLocks=[System.Collections.Generic.List[System.IO.FileStream]]::new()
try {
foreach($scoutFile in $scoutFiles){$scoutLocks.Add([System.IO.File]::Open($scoutFile.FullName,[System.IO.FileMode]::Open,[System.IO.FileAccess]::Read,[System.IO.FileShare]::Read))}
$scoutManifest=foreach($scoutFile in $scoutFiles){
    $scoutTarget=Join-Path $scoutDestination $scoutFile.Name
    Copy-Item -LiteralPath $scoutFile.FullName -Destination $scoutTarget
    $scoutHash=(Get-FileHash -LiteralPath $scoutFile.FullName -Algorithm SHA256).Hash
    if((Get-FileHash -LiteralPath $scoutTarget -Algorithm SHA256).Hash -ne $scoutHash){throw "Copia incorrecta: $($scoutFile.Name)"}
    [PSCustomObject]@{Name=$scoutFile.Name;Bytes=$scoutFile.Length;SHA256=$scoutHash}
}
$scoutManifest | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $scoutDestination 'manifest.json') -Encoding utf8
} finally {foreach($scoutLock in $scoutLocks){$scoutLock.Dispose()}}
Write-Output "Respaldo verificado: $scoutDestination"
