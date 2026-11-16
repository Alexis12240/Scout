param(
    [string]$OutputDirectory,
    [string]$Version='0.13.12-alpha.20261116',
    [switch]$FrameworkDependent,
    [string]$NativeLibrary,
    [string]$RuntimeBundle,
    [string]$ThirdPartyLicenses
)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (-not $OutputDirectory) { $OutputDirectory=Join-Path $root ('candidates/setup-'+(Get-Date -Format 'yyyyMMdd-HHmmss')) }
$out=[IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path -LiteralPath $out) -and @(Get-ChildItem -LiteralPath $out -Force).Count) { throw 'Usa una carpeta de salida nueva y vacÃ­a; no se sobrescriben entregas anteriores.' }
New-Item -ItemType Directory -Path $out -Force | Out-Null
$artifacts=Join-Path $out 'artifacts'
$selfContained=if ($FrameworkDependent) { 'false' } else { 'true' }
$payload=Join-Path $out 'payload'
$setup=Join-Path $out 'setup'
Push-Location $root
try {
    if (-not $NativeLibrary) {
        & (Join-Path $PSScriptRoot 'Build-ScoutNative.ps1')
        if ($LASTEXITCODE -ne 0) { throw 'FallÃ³ el componente nativo.' }
        $NativeLibrary=Join-Path $root 'native/scout_identity/target/release/scout_identity.dll'
    }
    if (-not (Test-Path -LiteralPath $NativeLibrary)) { throw 'Falta scout_identity.dll de esta compilaciÃ³n.' }
    foreach ($entry in @(@('src/Scout.App/Scout.App.csproj',$payload),@('src/Scout.Ntfs.Service/Scout.Ntfs.Service.csproj',(Join-Path $payload 'ntfs-service')),@('src/Scout.Setup/Scout.Setup.csproj',$setup))) {
        & dotnet publish $entry[0] --artifacts-path $artifacts -c Release -r win-x64 --self-contained $selfContained -p:ScoutNativeEnabled=false -p:EnableWindowsTargeting=true "-p:Version=$Version" -p:DebugType=None -o $entry[1]
        if ($LASTEXITCODE -ne 0) { throw ('FallÃ³ la publicaciÃ³n de '+$entry[0]) }
    }
    & (Join-Path $PSScriptRoot 'Build-ScoutKeyBridge.ps1') -OutputDirectory (Join-Path $payload 'keyboard') -Version $Version -ArtifactsPath (Join-Path $out 'keyboard-artifacts')
    if ($LASTEXITCODE -ne 0) { throw 'Fallo la integracion de teclado de Scout.' }
    Copy-Item -LiteralPath $NativeLibrary -Destination (Join-Path $payload 'scout_identity.dll')
    Copy-Item -LiteralPath $NativeLibrary -Destination (Join-Path $payload 'ntfs-service/scout_identity.dll')
    # Keep the uninstaller with the verified application, independent of the
    # downloaded ZIP. It relocates itself before removing owned binaries.
    $uninstall=Join-Path $payload 'uninstall'
    New-Item -ItemType Directory -Path $uninstall | Out-Null
    Get-ChildItem -LiteralPath $setup -Force | Copy-Item -Destination $uninstall -Recurse
    if ($RuntimeBundle) {
        $runtime=[IO.Path]::GetFullPath($RuntimeBundle)
        & python (Join-Path $PSScriptRoot 'Prepare-Core01Runtime.py') verify $runtime
        if ($LASTEXITCODE -ne 0) { throw 'El runtime no coincide con su inventario verificado.' }
        $inventory=Get-Content -LiteralPath (Join-Path $runtime 'runtime-inventory.json') -Raw | ConvertFrom-Json
        $runtimeLock=Get-Content -LiteralPath (Join-Path $root 'semantic/runtime-lock.json') -Raw | ConvertFrom-Json
        foreach($asset in $inventory.Sources.PSObject.Properties) {
            $pinned=$runtimeLock.Assets.($asset.Name)
            if (-not $pinned -or $asset.Value.Sha256 -ne $pinned.Sha256 -or $asset.Value.File -ne $pinned.File) { throw ('Runtime distinto del lock: '+$asset.Name) }
        }
        foreach($required in @('llama','model','projector','ffmpeg','ffprobe','poppler','whisper','speech_model')) {
            if (-not $inventory.Sources.$required) { throw ('Falta una dependencia de la instalaciÃ³n completa: '+$required) }
        }
        New-Item -ItemType Directory -Path (Join-Path $payload 'runtime') | Out-Null
        Get-ChildItem -LiteralPath $runtime -Force | Copy-Item -Destination (Join-Path $payload 'runtime') -Recurse
        Copy-Item -LiteralPath (Join-Path $root 'semantic/runtime-lock.json') -Destination (Join-Path $payload 'runtime-lock.json')
    }
    if ($ThirdPartyLicenses) {
        New-Item -ItemType Directory -Path (Join-Path $payload 'licenses') | Out-Null
        Get-ChildItem -LiteralPath $ThirdPartyLicenses -Force | Copy-Item -Destination (Join-Path $payload 'licenses') -Recurse
    }
    & dotnet run --project tools/Scout.Package --artifacts-path $artifacts -c Release -- create $payload $Version
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo preparar el manifiesto del paquete.' }
    & dotnet run --project tools/Scout.Package --artifacts-path $artifacts -c Release -- verify $payload
    if ($LASTEXITCODE -ne 0) { throw 'FallÃ³ la verificaciÃ³n completa del paquete.' }
    '@echo off', 'start "" "%~dp0setup\Scout.Setup.exe" --payload "%~dp0payload"' | Set-Content -LiteralPath (Join-Path $out 'INSTALAR.cmd') -Encoding Ascii
    @'
Scout â€” Windows x64
Abrir INSTALAR.cmd. El panel utiliza el payload verificado de esta carpeta.
La instalaciÃ³n conserva Ã­ndices, modelos y preferencias en la carpeta de datos de Scout.
La preparaciÃ³n NTFS puede solicitar UAC; la interfaz de Scout no se eleva.
Los modelos y motores semÃ¡nticos existentes se conservan; no se descargan automÃ¡ticamente.
Si este paquete incluye payload/runtime, sus modelos y motores fijados se instalan con Scout.
No es una release firmada ni una aceptaciÃ³n Windows: comprobar UAC, accesos, reinicio y uso real.
'@ | Set-Content -LiteralPath (Join-Path $out 'LEEME.txt') -Encoding UTF8
    Write-Output ('Panel y payload verificado: '+$out)
} finally { Pop-Location }
