param(
    [string]$OutputDirectory,
    [string]$Version='0.12.0-integration',
    [switch]$FrameworkDependent,
    [string]$NativeLibrary
)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (-not $OutputDirectory) { $OutputDirectory=Join-Path $root ('candidates/setup-'+(Get-Date -Format 'yyyyMMdd-HHmmss')) }
$out=[IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path -LiteralPath $out) -and @(Get-ChildItem -LiteralPath $out -Force).Count) { throw 'Usa una carpeta de salida nueva y vacía; no se sobrescriben entregas anteriores.' }
New-Item -ItemType Directory -Path $out -Force | Out-Null
$selfContained=if ($FrameworkDependent) { 'false' } else { 'true' }
$payload=Join-Path $out 'payload'
$setup=Join-Path $out 'setup'
Push-Location $root
try {
    if (-not $NativeLibrary) {
        & (Join-Path $PSScriptRoot 'Build-ScoutNative.ps1')
        if ($LASTEXITCODE -ne 0) { throw 'Falló el componente nativo.' }
        $NativeLibrary=Join-Path $root 'native/scout_identity/target/release/scout_identity.dll'
    }
    if (-not (Test-Path -LiteralPath $NativeLibrary)) { throw 'Falta scout_identity.dll de esta compilación.' }
    foreach ($entry in @(@('src/Scout.App/Scout.App.csproj',$payload),@('src/Scout.Ntfs.Service/Scout.Ntfs.Service.csproj',(Join-Path $payload 'ntfs-service')),@('src/Scout.Setup/Scout.Setup.csproj',$setup))) {
        & dotnet publish $entry[0] -c Release -r win-x64 --self-contained $selfContained -p:ScoutNativeEnabled=false -p:EnableWindowsTargeting=true -o $entry[1]
        if ($LASTEXITCODE -ne 0) { throw ('Falló la publicación de '+$entry[0]) }
    }
    Copy-Item -LiteralPath $NativeLibrary -Destination (Join-Path $payload 'scout_identity.dll')
    Copy-Item -LiteralPath $NativeLibrary -Destination (Join-Path $payload 'ntfs-service/scout_identity.dll')
    & dotnet run --project tools/Scout.Package -c Release -- create $payload $Version
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo preparar el manifiesto del paquete.' }
    & dotnet run --project tools/Scout.Package -c Release -- verify $payload
    if ($LASTEXITCODE -ne 0) { throw 'Falló la verificación completa del paquete.' }
    '@echo off', 'start "" "%~dp0setup\Scout.Setup.exe" --payload "%~dp0payload"' | Set-Content -LiteralPath (Join-Path $out 'INSTALAR.cmd') -Encoding Ascii
    @'
Scout — candidata de integración Windows x64
Abrir INSTALAR.cmd. El panel utiliza el payload verificado de esta carpeta.
La instalación conserva índices, modelos y preferencias en la carpeta de datos de Scout.
La preparación NTFS puede solicitar UAC; la interfaz de Scout no se eleva.
Los modelos y motores semánticos existentes se conservan; no se descargan automáticamente.
No es una release firmada ni una aceptación Windows: comprobar UAC, accesos, reinicio y uso real.
'@ | Set-Content -LiteralPath (Join-Path $out 'LEEME.txt') -Encoding UTF8
    Write-Output ('Panel y payload verificado: '+$out)
} finally { Pop-Location }
