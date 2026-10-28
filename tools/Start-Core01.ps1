$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$executable = Join-Path $repoRoot 'candidates/core01/Scout.exe'
$dataDirectory = Join-Path $repoRoot '.evaluation/core01-data'
if (-not (Test-Path -LiteralPath $executable)) { throw 'Compila primero con tools/Build-Core01.ps1.' }
if (-not (Test-Path -LiteralPath (Join-Path $dataDirectory 'settings.json'))) { throw 'Falta el perfil aislado CORE01; no se iniciará con datos cotidianos.' }
Start-Process -FilePath $executable -ArgumentList @('--data-directory', ('"' + $dataDirectory + '"'), '--show-in-taskbar') -WorkingDirectory $repoRoot -WindowStyle Hidden
