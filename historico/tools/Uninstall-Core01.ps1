param([Parameter(Mandatory)][string]$Directory)
$ErrorActionPreference='Stop'
$installRoot=[IO.Path]::GetFullPath($Directory).TrimEnd('\')
if ($installRoot -eq [IO.Path]::GetPathRoot($installRoot).TrimEnd('\')) { throw 'Directorio inválido.' }
$manifest=Join-Path $installRoot 'core01-install-files.json'
if (-not (Test-Path -LiteralPath $manifest)) { throw 'Falta el manifiesto; no se borrarán archivos sin identificar.' }
if (@(Get-Process Scout -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $installRoot 'Scout.exe') }).Count) { throw 'Cierra Scout antes de desinstalar.' }
$files=@(Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json)
$targets=[Collections.Generic.List[string]]::new()
foreach ($file in $files) {
    $path=[IO.Path]::GetFullPath($file.Target)
    if (-not $path.StartsWith($installRoot+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'El manifiesto contiene una ruta externa.' }
    for ($part=[IO.Path]::GetDirectoryName($path);$part;$part=[IO.Path]::GetDirectoryName($part)) {
        if ((Test-Path -LiteralPath $part) -and ((Get-Item -LiteralPath $part).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'No se desinstala a través de enlaces.' }
    }
    $targets.Add($path)
}
# All resolved targets were checked before removing the first file. Never recurse
# into arbitrary folders or touch the separate Scout data/model directory.
foreach ($path in $targets) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force } }
Remove-Item -LiteralPath $manifest -Force
Write-Output 'Archivos del programa retirados; índices, modelos y respaldo de actualización conservados.'
