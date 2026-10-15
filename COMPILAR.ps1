$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) { throw 'Instala .NET SDK 10: https://dotnet.microsoft.com/download/dotnet/10.0' }
    dotnet run --project tests/Scout.Checks -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Fallaron las pruebas.' }
    dotnet run --project tests/Scout.Index.Checks -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Fallaron las pruebas incrementales.' }
    dotnet run --project tests/Scout.Storage.Checks -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Fallaron las pruebas de almacenamiento.' }
    dotnet run --project tests/Scout.Layout.Checks -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Falló la medición WPF del menú.' }
    dotnet publish src/Scout.App/Scout.App.csproj -c Release -r win-x64 --self-contained false -o app
    if ($LASTEXITCODE -ne 0) { throw 'Falló la compilación.' }
    Write-Host 'Ejecutable listo en app\Scout.exe'
} finally { Pop-Location }
