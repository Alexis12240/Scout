param([string]$Out,[int]$Secs=24)
$names=@{};Get-Process | % {$names[[string]$_.Id]=$_.Name}
$sw=[Diagnostics.Stopwatch]::StartNew()
while($sw.Elapsed.TotalSeconds -lt $Secs){
 try{
  $s=(Get-Counter '\GPU Engine(*engtype_3D)\Utilization Percentage' -ErrorAction Stop).CounterSamples | ? {$_.CookedValue -gt 0.5}
  $t=[Diagnostics.Stopwatch]::GetTimestamp()
  foreach($x in $s){if($x.InstanceName -match 'pid_(\d+)_luid_(\S+?)_phys'){
   $id=$matches[1];$luid=$matches[2];$n=$names[$id];if(-not $n){$n=(Get-Process -Id $id -EA 0).Name}
   "$t $n $id $luid $([math]::Round($x.CookedValue,1))" | Add-Content $Out}}
 }catch{}
}
