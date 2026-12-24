<#
.SYNOPSIS
  Descarga la ultima vista previa compilada en GitHub Actions y la deja lista para abrir.
.DESCRIPTION
  La vista previa no trae modelos ni motores. Se enlazan (hard links) desde una sola
  copia local, asi que cada version ocupa solo los archivos de la app. Conserva las
  ultimas -Keep vistas previas y borra las anteriores, pero solo dentro de
  <Root>\nube y solo carpetas que este script marco como suyas.
  No instala Scout ni toca %LOCALAPPDATA%\Scout.
  Archivo en ASCII a proposito: Windows PowerShell 5.1 lee mal UTF-8 sin BOM.
.EXAMPLE
  .\tools\Get-ScoutPreview.ps1
.EXAMPLE
  .\tools\Get-ScoutPreview.ps1 -Branch feature/scout-0.14.0 -Keep 1
#>
[CmdletBinding()]
param(
    [string]$Branch,
    [string]$Root = 'C:\ScoutBuilds',
    [string]$Runtime = 'C:\ScoutBuilds\runtime-0.13.36',
    [ValidateRange(1, 50)][int]$Keep = 2,
    [string]$Repository = 'Alexis12240/Scout',
    # Carpeta ya descargada; omite GitHub.
    [string]$Source
)
$ErrorActionPreference = 'Stop'
$marker = 'scout-preview.json'

if (-not (Test-Path -LiteralPath (Join-Path $Runtime 'scout-runtime.json'))) {
    throw "No hay un runtime de Scout en $Runtime. Indica la carpeta con -Runtime."
}
$cloud = Join-Path $Root 'nube'
New-Item -ItemType Directory -Force $cloud | Out-Null
$stage = Join-Path $cloud ('.descarga-' + [guid]::NewGuid().ToString('N'))
try {
    if ($Source) {
        Copy-Item -LiteralPath $Source -Destination $stage -Recurse
    }
    else {
        $query = @('run', 'list', '-R', $Repository, '--workflow', 'preview.yml', '--status', 'success', '--limit', '1', '--json', 'databaseId', '--jq', '.[0].databaseId')
        if ($Branch) { $query += @('--branch', $Branch) }
        $run = & gh @query
        if ($LASTEXITCODE -ne 0) { throw 'gh no pudo consultar GitHub. Inicia sesion con: gh auth login' }
        if (-not $run) { throw 'No hay vistas previas compiladas.' }
        $download = "$stage-gh"
        & gh run download $run -R $Repository -D $download
        if ($LASTEXITCODE -ne 0) { throw "No se pudo descargar la vista previa $run (se borran a los 7 dias)." }
        # gh crea una subcarpeta por artefacto.
        $found = @(Get-ChildItem -LiteralPath $download -Recurse -Filter $marker)
        if ($found.Count -ne 1) { throw 'La descarga no contiene una vista previa reconocible.' }
        Move-Item -LiteralPath $found[0].DirectoryName -Destination $stage
    }

    $name = (Get-Content -LiteralPath (Join-Path $stage $marker) -Raw | ConvertFrom-Json).Name
    if ($name -notmatch '^scout-[0-9A-Za-z.\-]+$') { throw 'Nombre de vista previa no valido.' }
    $target = Join-Path $cloud $name
    if (Test-Path -LiteralPath $target) {
        Write-Host "Ya la tenias: $target"
    }
    else {
        $base = (Get-Item -LiteralPath $Runtime).FullName.TrimEnd('\')
        foreach ($file in Get-ChildItem -LiteralPath $base -Recurse -File -Force) {
            $link = Join-Path (Join-Path $stage 'runtime') $file.FullName.Substring($base.Length + 1)
            New-Item -ItemType Directory -Force (Split-Path $link) | Out-Null
            New-Item -ItemType HardLink -Path $link -Target $file.FullName | Out-Null
        }
        Move-Item -LiteralPath $stage -Destination $target
        # La antiguedad para la limpieza es la de descarga, no la de compilacion.
        (Get-Item -LiteralPath (Join-Path $target $marker)).LastWriteTimeUtc = [DateTime]::UtcNow
    }
}
finally {
    foreach ($leftover in $stage, "$stage-gh") {
        if (Test-Path -LiteralPath $leftover) { Remove-Item -LiteralPath $leftover -Recurse -Force }
    }
}

$running = @(Get-Process -Name Scout -ErrorAction SilentlyContinue | ForEach-Object { $_.Path })
$old = Get-ChildItem -LiteralPath $cloud -Directory |
    Where-Object { $_.FullName -ne $target -and (Test-Path -LiteralPath (Join-Path $_.FullName $marker)) } |
    Sort-Object { (Get-Item -LiteralPath (Join-Path $_.FullName $marker)).LastWriteTimeUtc } -Descending |
    Select-Object -Skip ($Keep - 1)
foreach ($folder in $old) {
    if ($running -contains (Join-Path $folder.FullName 'Scout.exe')) {
        Write-Host "Se conserva porque esta abierta: $($folder.FullName)"
        continue
    }
    Remove-Item -LiteralPath $folder.FullName -Recurse -Force
    Write-Host "Borrada: $($folder.FullName)"
}
Write-Host "Lista: $(Join-Path $target 'Scout.exe')"
