$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$candidate = Join-Path $repoRoot 'candidates/core01'
$executable = Join-Path $candidate 'Scout.exe'
$running = @(Get-Process Scout -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $executable })
if ($running.Count) { throw 'Cierra la candidata desde Salir de Scout y espera a sus workers antes de compilar.' }
Push-Location $repoRoot
try {
    & dotnet publish src/Scout.App/Scout.App.csproj -c Release -r win-x64 --self-contained false -o $candidate
    if ($LASTEXITCODE -ne 0) { throw 'Falló la publicación de CORE01.' }
    & dotnet publish src/Scout.Ntfs.Service/Scout.Ntfs.Service.csproj -c Release -r win-x64 --self-contained false -o (Join-Path $candidate 'ntfs-service')
    if ($LASTEXITCODE -ne 0) { throw 'Falló la publicación del servicio NTFS.' }
    Write-Host "Candidata actualizada: $executable"
} finally { Pop-Location }
