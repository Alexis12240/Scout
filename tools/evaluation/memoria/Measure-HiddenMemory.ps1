<#
.SYNOPSIS
  Mide de que se compone la memoria de Scout oculto, con un perfil aparte y archivos inventados.
.DESCRIPTION
  Solo para comparar en la nube. Archivo en ASCII a proposito.
#>
param([Parameter(Mandatory)][string]$Scout, [string]$Name = 'base', [hashtable]$Runtime = @{}, [int]$Files = 30000, [string]$Out = 'out/memory')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type @'
using System; using System.Collections.Generic; using System.Runtime.InteropServices;
public static class Regions {
  [StructLayout(LayoutKind.Sequential)] struct MBI { public IntPtr Base, Allocation; public uint AllocationProtect; public ushort Partition; public IntPtr Size; public uint State, Protect, Type; }
  [DllImport("kernel32.dll")] static extern IntPtr VirtualQueryEx(IntPtr p, IntPtr a, out MBI m, IntPtr n);
  public static SortedDictionary<string,double> Read(IntPtr process) {
    var sum = new SortedDictionary<string,double>(); var whole = new Dictionary<long,double>(); var kind = new Dictionary<long,string>();
    long at = 0; MBI m;
    while (VirtualQueryEx(process, (IntPtr)at, out m, (IntPtr)Marshal.SizeOf(typeof(MBI))) != IntPtr.Zero) {
      long size = (long)m.Size; if (size <= 0) break;
      if (m.State == 0x1000) {
        string type = m.Type == 0x20000 ? "private" : m.Type == 0x40000 ? "mapped" : "image";
        uint p = m.Protect;
        string use = (p & 0x400) != 0 ? "write-combine" : (p & 0xF0) != 0 ? "code" : (p & 0x0C) != 0 ? "read-write" : "read-only";
        string key = type + " " + use; double had; sum.TryGetValue(key, out had); sum[key] = had + size / 1048576.0;
        if (type == "private" && use == "read-write") { long a = (long)m.Allocation; whole.TryGetValue(a, out had); whole[a] = had + size / 1048576.0; }
      }
      at += size;
    }
    foreach (var w in whole) { string key = "blocks " + (w.Value < 1 ? "a <1" : w.Value < 8 ? "b 1-8" : w.Value < 32 ? "c 8-32" : "d >32") + " MB"; double had; sum.TryGetValue(key, out had); sum[key] = had + w.Value; }
    return sum;
  }
}
'@
$exe = (Resolve-Path -LiteralPath $Scout).Path
New-Item -ItemType Directory -Force $Out | Out-Null
$root = Join-Path ([IO.Path]::GetTempPath()) ('scout-memory-' + [guid]::NewGuid().ToString('N'))
$library = Join-Path $env:RUNNER_TEMP 'scout-memory-library'
if (-not (Test-Path $library)) {
    for ($i = 0; $i -lt $Files; $i++) {
        $folder = Join-Path $library ('carpeta ' + [math]::Floor($i / 100))
        if ($i % 100 -eq 0) { New-Item -ItemType Directory -Force $folder | Out-Null }
        [IO.File]::WriteAllText((Join-Path $folder "documento inventado $i.txt"), "Texto inventado numero $i para medir la memoria de una lista larga.")
    }
}
New-Item -ItemType Directory -Force $root | Out-Null
$version = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion.Split('+')[0]
@{ IdentityVersion = 1; OnboardingCompleted = $true; LastSeenVersion = $version; Roots = @($library) } | ConvertTo-Json | Set-Content (Join-Path $root 'settings.json') -Encoding ascii
$info = [Diagnostics.ProcessStartInfo]::new($exe); $info.UseShellExecute = $false
foreach ($part in '--data-directory', $root, '--background') { $info.ArgumentList.Add($part) }
foreach ($key in $Runtime.Keys) { $info.Environment[$key] = $Runtime[$key] }
$process = [Diagnostics.Process]::Start($info)
$rows = [ordered]@{}
function Read-Memory([string]$moment, [switch]$Deep) {
    $process.Refresh(); if ($process.HasExited) { throw "Scout se cerro ($($process.ExitCode))." }
    $row = [ordered]@{ PrivateMB = [math]::Round($process.PrivateMemorySize64 / 1MB); WorkingMB = [math]::Round($process.WorkingSet64 / 1MB); CpuS = [math]::Round($process.TotalProcessorTime.TotalSeconds, 1); Threads = $process.Threads.Count }
    if ($Deep) {
        foreach ($r in [Regions]::Read($process.Handle).GetEnumerator()) { $row[$r.Key] = [math]::Round($r.Value, 1) }
        $file = Join-Path $Out "$Name-$moment-counters.csv"
        dotnet-counters collect -p $process.Id --counters System.Runtime --format csv --duration 00:00:06 -o $file | Out-Null
        if (Test-Path $file) { Import-Csv $file | Where-Object 'Counter Name' -match 'gc\.|jit' | Group-Object 'Counter Name' | ForEach-Object { $row[$_.Name] = $_.Group[-1].'Mean/Increment' } }
    }
    $rows[$moment] = $row
    Write-Host "== $Name / $moment"; $row.GetEnumerator() | ForEach-Object { Write-Host ("   {0} = {1}" -f $_.Key, $_.Value) }
}
try {
    Start-Sleep 150; Read-Memory 'a-never-shown' -Deep
    foreach ($turn in 1..3) {
        Start-Process $exe -ArgumentList '--data-directory', ('"' + $root + '"') -Wait
        Start-Sleep 3
        [Windows.Forms.SendKeys]::SendWait('documento 12'); Start-Sleep 4
        if ($turn -eq 1) { Read-Memory 'b-searching' }
        [Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep 1; [Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep 1; [Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep 3
    }
    $process.Refresh(); Write-Host "   window handle after Esc: $($process.MainWindowHandle)"
    Read-Memory 'c-just-hidden'
    Start-Sleep 100; Read-Memory 'd-hidden-100s' -Deep
    Start-Sleep 200; Read-Memory 'e-hidden-5min' -Deep
    dotnet-gcdump collect -p $process.Id -o (Join-Path $Out "$Name.gcdump") | Out-Null
    Start-Sleep 5; Read-Memory 'f-after-collection' -Deep
    dotnet-gcdump report (Join-Path $Out "$Name.gcdump") | Select-Object -First 45 | Tee-Object (Join-Path $Out "$Name-types.txt") | Write-Host
}
finally {
    $rows | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $Out "$Name.json") -Encoding utf8
    if (-not $process.HasExited) { $process.Kill($true) }
}
