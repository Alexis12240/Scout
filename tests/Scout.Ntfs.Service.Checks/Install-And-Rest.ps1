<#
.SYNOPSIS
  Instala el componente NTFS como lo hace el instalador y mira que solo este abierto cuando se usa.
.DESCRIPTION
  Solo para la maquina desechable de GitHub Actions: necesita administrador, crea un servicio de
  Windows y escribe en Program Files. Archivo en ASCII a proposito: Windows PowerShell 5.1 lee mal
  UTF-8 sin BOM.
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Esta prueba instala un servicio: solo corre en GitHub Actions.' }

$install = Join-Path $env:RUNNER_TEMP 'scout-ntfs-instalado'
$component = Join-Path $install 'ntfs-service'
dotnet publish src/Scout.Ntfs.Service/Scout.Ntfs.Service.csproj -c Release -r win-x64 --self-contained true -o $component
if ($LASTEXITCODE -ne 0) { throw 'No se compilo el componente.' }
dotnet build tests/Scout.Core01.Checks -c Release
if ($LASTEXITCODE -ne 0) { throw 'No se compilaron las comprobaciones.' }

$files = @(Get-ChildItem $component -Recurse -File | ForEach-Object {
    [ordered]@{
        Path   = $_.FullName.Substring($install.Length + 1).Replace('\', '/')
        Length = $_.Length
        Sha256 = (Get-FileHash $_.FullName -Algorithm SHA256).Hash
    }
})
[ordered]@{
    SchemaVersion = 1; Product = 'Scout'; State = 'committed'
    Manifest = [ordered]@{ SchemaVersion = 1; Product = 'Scout'; Version = '0.0.0-prueba'; Files = $files }
} | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $install '.scout-installation.json') -Encoding utf8

$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$exe = Join-Path $component 'Scout.Ntfs.Service.exe'
function Prepare([string]$what) {
    $run = Start-Process $exe -ArgumentList $what, $sid -PassThru -Wait
    if ($run.ExitCode -ne 0) { throw "El componente respondio $($run.ExitCode) a $what." }
}
function Component { Get-CimInstance Win32_Service -Filter "Name LIKE 'ScoutNtfs%'" }
function Wait-Rest {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while ((Component).State -ne 'Stopped') {
        if ($watch.Elapsed.TotalSeconds -gt 200) { throw 'El componente sigue abierto sin que nadie lo use.' }
        Start-Sleep -Seconds 2
    }
    if ((Component).ExitCode -ne 0) { throw "El componente termino con error $((Component).ExitCode)." }
    if (Get-Process Scout.Ntfs.Service -ErrorAction SilentlyContinue) { throw 'Queda un proceso del componente.' }
    Write-Host "PASS sin uso se cierra solo ($([int]$watch.Elapsed.TotalSeconds) s)"
}

# En el disco de Windows, que siempre es NTFS.
$listed = Join-Path $env:SystemDrive\ 'scout-ntfs-carpeta'
Get-Volume | Format-Table DriveLetter, FileSystem, DriveType | Out-String | Write-Host
New-Item -ItemType Directory -Force $listed | Out-Null
1..20 | ForEach-Object { Set-Content (Join-Path $listed "archivo-$_.txt") $_ }
try {
    Prepare '--install'
    $service = Component
    if ($service.StartMode -ne 'Manual' -or $service.State -ne 'Running') { throw "Quedo $($service.StartMode) y $($service.State)." }
    Write-Host 'PASS ya no empieza con Windows'
    dotnet run --project tests/Scout.Core01.Checks -c Release --no-build -- --broker $listed
    if ($LASTEXITCODE -ne 0) { throw 'El componente no respondio.' }
    Wait-Rest

    # Con una lista a medias, Scout lo despierta y la termina.
    dotnet run --project tests/Scout.Core01.Checks -c Release --no-build -- --mft $listed (Join-Path $env:RUNNER_TEMP 'scout-mft.sqlite')
    if ($LASTEXITCODE -ne 0) { throw 'La lista del disco no siguio.' }
    if ((Component).State -ne 'Running') { throw 'Nadie desperto el componente.' }
    Write-Host 'PASS vuelve cuando hay algo que leer'

    # Uno de antes, automatico: volver a prepararlo lo cambia.
    sc.exe config (Component).Name start= auto | Out-Null
    Prepare '--install'
    if ((Component).StartMode -ne 'Manual') { throw 'La actualizacion lo dejo automatico.' }
    Write-Host 'PASS actualizarlo quita el inicio automatico'
}
finally {
    Prepare '--remove'
}
if (Component) { throw 'El servicio no se quito.' }
Write-Host 'PASS se quita entero'
