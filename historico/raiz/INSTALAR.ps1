param([switch]$NoLaunch,[switch]$PrerequisitesOnly)
# Instala Scout en el perfil actual; no modifica tus proyectos ni inicia con Windows.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'PROGRESO_INSTALACION.ps1')
. (Join-Path $PSScriptRoot 'COMPROBAR_REQUISITOS.ps1')
try {
    if ($PrerequisitesOnly) {
        $logRoot = Join-Path $env:LOCALAPPDATA 'Scout\setup-logs'
        New-Item -ItemType Directory -Path $logRoot -Force | Out-Null
        Start-Transcript -Path (Join-Path $logRoot ('requisitos-' + [Guid]::NewGuid().ToString('N') + '.log')) | Out-Null
    }
    if (-not [Environment]::Is64BitOperatingSystem) { throw 'Este paquete requiere Windows de 64 bits.' }
    Write-ScoutStage 1 'Comprobando requisitos'
    $packageRoot = $PSScriptRoot
    $appSource = Join-Path $packageRoot 'app'
    if (-not $PrerequisitesOnly -and -not (Test-Path (Join-Path $appSource 'Scout.exe'))) { throw 'Falta app\Scout.exe. Extrae todo el ZIP antes de instalar.' }
    if (Get-Process -Name Scout -ErrorAction SilentlyContinue) { throw 'Cierra Scout desde su icono de bandeja antes de instalar.' }
    $hasDesktopRuntime = Test-ScoutDesktopRuntime
    Write-ScoutStage 2 'Preparando .NET Desktop Runtime'
    if (-not $hasDesktopRuntime) {
        if (-not (Get-Command winget.exe -ErrorAction SilentlyContinue)) { throw 'Instala .NET Desktop Runtime 10 x64 desde https://dotnet.microsoft.com/download/dotnet/10.0 y vuelve a ejecutar este archivo.' }
        Write-Host 'Instalando .NET Desktop Runtime 10 x64...'
        & winget.exe install --id Microsoft.DotNet.DesktopRuntime.10 --exact --architecture x64 --silent --accept-package-agreements --accept-source-agreements
        $installExitCode = $LASTEXITCODE
        Confirm-ScoutRequirement -Check { Test-ScoutDesktopRuntime } -InstallerExitCode $installExitCode -Name '.NET Desktop Runtime 10 x64'
        Write-Output '.NET Desktop Runtime 10 x64 comprobado.'
    }
    $hasWebView = Test-ScoutWebView
    Write-ScoutStage 3 'Preparando WebView2'
    if (-not $hasWebView) {
        if (-not (Get-Command winget.exe -ErrorAction SilentlyContinue)) { throw 'Instala WebView2 Evergreen Runtime desde https://developer.microsoft.com/microsoft-edge/webview2/ y vuelve a ejecutar este archivo.' }
        Write-Host 'Instalando WebView2 Runtime...'
        & winget.exe install --id Microsoft.EdgeWebView2Runtime --exact --silent --accept-package-agreements --accept-source-agreements
        $installExitCode = $LASTEXITCODE
        Confirm-ScoutRequirement -Check { Test-ScoutWebView } -InstallerExitCode $installExitCode -Name 'WebView2 Runtime'
        Write-Output 'WebView2 Runtime comprobado.'
    }
    if ($PrerequisitesOnly) { Write-Output 'Requisitos listos.'; exit 0 }
    Write-ScoutStage 4 'Copiando Scout'
    $destination = Join-Path $env:LOCALAPPDATA 'Programs\Scout'
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    Copy-Item (Join-Path $appSource '*') $destination -Recurse -Force
    Write-ScoutStage 5 'Actualizando accesos directos'
    $shell = New-Object -ComObject WScript.Shell
    foreach ($shortcutPath in @((Join-Path ([Environment]::GetFolderPath('Desktop')) 'Scout.lnk'),(Join-Path ([Environment]::GetFolderPath('Programs')) 'Scout.lnk'))) {
        $shortcut = $shell.CreateShortcut($shortcutPath)
        $shortcut.TargetPath = Join-Path $destination 'Scout.exe'
        $shortcut.WorkingDirectory = $destination
        $shortcut.IconLocation = (Join-Path $destination 'Scout.exe') + ",0"
        $shortcut.Save()
    }
    # Actualiza los iconos de accesos existentes tras instalar una nueva versión.
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class ScoutInstallerShell {
    [DllImport("shell32.dll")] public static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);
}
'@
    [ScoutInstallerShell]::SHChangeNotify(0x08000000, 0, [IntPtr]::Zero, [IntPtr]::Zero)
    Write-Host "Scout instalado en $destination"
    Write-ScoutStage 6 'Scout instalado'
    if (-not $NoLaunch) { Start-Process (Join-Path $destination 'Scout.exe') }
    exit 0
} catch {
    Write-Host "ERROR: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
