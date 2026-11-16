param([Parameter(Mandatory)][string]$Source,[Parameter(Mandatory)][string]$Destination,[switch]$Evaluation)
$ErrorActionPreference = 'Stop'
$sourceRoot = [IO.Path]::GetFullPath($Source).TrimEnd('\')
$installRoot = [IO.Path]::GetFullPath($Destination).TrimEnd('\')
if ($sourceRoot -eq $installRoot -or $installRoot -eq [IO.Path]::GetPathRoot($installRoot).TrimEnd('\')) { throw 'Destino de instalación inválido.' }
if (-not (Test-Path -LiteralPath (Join-Path $sourceRoot 'Scout.exe'))) { throw 'Payload incompleto.' }
$requirements = Join-Path $PSScriptRoot 'COMPROBAR_REQUISITOS.ps1'
if (-not (Test-Path -LiteralPath $requirements)) { $requirements = Join-Path $PSScriptRoot '../COMPROBAR_REQUISITOS.ps1' }
. $requirements
if (-not (Test-ScoutDesktopRuntime)) { throw 'Instala .NET Desktop Runtime 10 x64 antes de continuar: https://dotnet.microsoft.com/download/dotnet/10.0' }
$running = @(Get-Process Scout -ErrorAction SilentlyContinue)
if ($running.Count) { throw 'Cierra Scout desde Salir de Scout, incluidas otras candidatas, antes de instalar. Así no se vuelve a activar una versión antigua.' }
for ($ancestor = $installRoot; $ancestor; $ancestor = [IO.Path]::GetDirectoryName($ancestor)) {
    if ((Test-Path -LiteralPath $ancestor) -and ((Get-Item -LiteralPath $ancestor).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'No se instala a través de enlaces.' }
}
$payload = @(Get-ChildItem -LiteralPath $sourceRoot -Recurse -File)
if (-not $payload.Count) { throw 'Payload vacío.' }
$rollbackRoot = Join-Path $installRoot '.rollback-core01'
$changes = [Collections.Generic.List[object]]::new()
function Get-ContentHash([string]$Path) {
    $stream=[IO.File]::OpenRead($Path)
    $algorithm=[Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($algorithm.ComputeHash($stream)) }
    finally { $algorithm.Dispose();$stream.Dispose() }
}
try {
    foreach ($file in $payload) {
        if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Payload con enlaces no permitido.' }
        $relative = $file.FullName.Substring($sourceRoot.Length).TrimStart('\')
        $target = [IO.Path]::GetFullPath((Join-Path $installRoot $relative))
        $backup = [IO.Path]::GetFullPath((Join-Path $rollbackRoot $relative))
        if (-not $target.StartsWith($installRoot + '\',[StringComparison]::OrdinalIgnoreCase) -or -not $backup.StartsWith($rollbackRoot + '\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Ruta fuera de la instalación.' }
        for ($part = [IO.Path]::GetDirectoryName($target); $part -and $part.StartsWith($installRoot,[StringComparison]::OrdinalIgnoreCase); $part = [IO.Path]::GetDirectoryName($part)) {
            if ((Test-Path -LiteralPath $part) -and ((Get-Item -LiteralPath $part).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Destino con enlaces no permitido.' }
        }
        $existed = Test-Path -LiteralPath $target
        if ($existed) {
            New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($backup)) -Force | Out-Null
            Copy-Item -LiteralPath $target -Destination $backup -Force
        }
        New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($target)) -Force | Out-Null
        $changes.Add([pscustomobject]@{Target=$target;Backup=$backup;Existed=$existed})
        Copy-Item -LiteralPath $file.FullName -Destination $target -Force
        if ((Get-ContentHash $file.FullName) -ne (Get-ContentHash $target)) { throw 'Verificación del archivo copiado falló.' }
    }
} catch {
    for ($i=$changes.Count-1;$i -ge 0;$i--) {
        $change=$changes[$i]
        if ($change.Existed) { Copy-Item -LiteralPath $change.Backup -Destination $change.Target -Force }
        elseif (Test-Path -LiteralPath $change.Target) { Remove-Item -LiteralPath $change.Target -Force }
    }
    throw
}
$changes | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $installRoot 'core01-install-files.json') -Encoding UTF8
Write-Output "CORE01 verificado en $installRoot; preferencias, modelos e índices conservados."
