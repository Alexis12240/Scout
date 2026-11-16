# Detección independiente del bitness del proceso que abrió el instalador.
function Get-ScoutDotNetRoots {
    $roots = New-Object 'System.Collections.Generic.List[string]'
    foreach ($name in @('DOTNET_ROOT_X64','ProgramW6432','ProgramFiles')) {
        $value = [Environment]::GetEnvironmentVariable($name)
        if ($value) {
            if ($name -ne 'DOTNET_ROOT_X64') { $value = Join-Path $value 'dotnet' }
            $roots.Add($value)
        }
    }
    try {
        $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine,[Microsoft.Win32.RegistryView]::Registry64)
        try {
            $key = $base.OpenSubKey('SOFTWARE\dotnet\Setup\InstalledVersions\x64')
            if ($key) { try { $value = $key.GetValue('InstallLocation'); if ($value) { $roots.Add([string]$value) } } finally { $key.Dispose() } }
        } finally { $base.Dispose() }
    } catch { }
    return @($roots | Select-Object -Unique)
}
function Test-ScoutX64Host {
    param([string]$Path)
    try {
        $stream = [IO.File]::OpenRead($Path)
        try {
            $reader = New-Object IO.BinaryReader($stream)
            if ($reader.ReadUInt16() -ne 0x5A4D) { return $false }
            $stream.Position = 0x3C; $offset = $reader.ReadUInt32()
            if ($offset -gt $stream.Length - 6) { return $false }
            $stream.Position = $offset
            return $reader.ReadUInt32() -eq 0x4550 -and $reader.ReadUInt16() -eq 0x8664
        } finally { $stream.Dispose() }
    } catch { return $false }
}
function Test-ScoutRuntimeList {
    param([string[]]$Lines)
    return [bool]@($Lines | Where-Object { $_ -match '^Microsoft\.WindowsDesktop\.App 10\.\d+\.\d+\s+\[' }).Count
}
function Get-ScoutRuntimeLines {
    param([string]$HostPath)
    try { $lines = @(& $HostPath --list-runtimes 2>$null); if ($LASTEXITCODE -eq 0) { return $lines } } catch { }
    return @()
}
function Test-ScoutDesktopRuntime {
    param([string[]]$RootCandidates = (Get-ScoutDotNetRoots))
    foreach ($root in $RootCandidates) {
        $hostPath = Join-Path $root 'dotnet.exe'
        if ((Test-ScoutX64Host $hostPath) -and (Test-ScoutRuntimeList @(Get-ScoutRuntimeLines $hostPath))) { return $true }
    }
    return $false
}
function Test-ScoutWebView {
    foreach ($view in @([Microsoft.Win32.RegistryView]::Registry64,[Microsoft.Win32.RegistryView]::Registry32)) {
        foreach ($hive in @([Microsoft.Win32.RegistryHive]::LocalMachine,[Microsoft.Win32.RegistryHive]::CurrentUser)) {
            try {
                $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey($hive,$view)
                try {
                    $clients = $base.OpenSubKey('SOFTWARE\Microsoft\EdgeUpdate\Clients')
                    if (-not $clients) { continue }
                    try {
                        foreach ($name in $clients.GetSubKeyNames()) {
                            $key = $clients.OpenSubKey($name)
                            if ($key) {
                                try {
                                    $version = [string]$key.GetValue('pv')
                                    if ($key.GetValue('name') -like '*WebView2*' -and $version -match '^\d+\.\d+\.\d+\.\d+$' -and $version -ne '0.0.0.0') { return $true }
                                } finally { $key.Dispose() }
                            }
                        }
                    } finally { $clients.Dispose() }
                } finally { $base.Dispose() }
            } catch { }
        }
    }
    return $false
}
function Confirm-ScoutRequirement {
    param([scriptblock]$Check,[int]$InstallerExitCode,[string]$Name)
    # El estado real decide: WinGet puede devolver "sin actualizaciones" con código no cero.
    if (-not (& $Check)) { throw ($Name + ' sigue sin detectarse después de comprobar la instalación. Código de WinGet: ' + $InstallerExitCode + '. Revisa el registro del instalador.') }
}
