param([int]$Need=20,[int]$Max=1200)
# Entrada fisica segun vigia.exe; GetLastInputInfo no sirve en este equipo (hora en el futuro). Sin vigia no se prueba nada.
$f=Join-Path $PSScriptRoot 'humano.txt';$w=[Diagnostics.Stopwatch]::StartNew();$calm=[Diagnostics.Stopwatch]::StartNew();$prev=$null
while($true){
 if(-not(Test-Path $f) -or ((Get-Date)-(Get-Item $f).LastWriteTime).TotalSeconds -gt 3){Write-Output 'SIN VIGIA';exit 2}
 $r=((Get-Content $f -Raw -EA 0) -split ' ')[1];if($r -and $r -ne $prev){if($prev -ne $null){$calm.Restart()};$prev=$r}
 if($calm.Elapsed.TotalSeconds -ge $Need){exit 0};if($w.Elapsed.TotalSeconds -gt $Max){exit 1};Start-Sleep -Milliseconds 300}
