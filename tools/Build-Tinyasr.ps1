param([Parameter(Mandatory)][string]$Target)
# El motor que escribe mientras se habla (native/tinyasr, Apache 2.0). No tiene dependencias, asi que no usa la red, pero
# a diferencia de scout_identity necesita el enlazador de Visual C++. Quien no lo tenga compila Scout sin el; en GitHub falla.
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../native/tinyasr'))
$previous = $env:RUSTFLAGS
try {
    $cargo = (Get-Command cargo.exe -ErrorAction SilentlyContinue).Source
    if (-not $cargo) { $cargo = Join-Path $env:USERPROFILE '.cargo/bin/cargo.exe' }
    if (-not (Test-Path -LiteralPath $cargo)) { throw 'Rust/Cargo no disponible.' }
    # Sin la biblioteca de Visual C++ aparte: no viene en todas las computadoras.
    $env:RUSTFLAGS = '-C target-feature=+crt-static'
    # Con 'Stop', PowerShell 5 toma por error lo que cargo cuenta por la salida de errores.
    $ErrorActionPreference = 'Continue'
    & $cargo rustc --manifest-path (Join-Path $root 'Cargo.toml') --target-dir $Target --release --offline --locked --features c-api --crate-type cdylib 2>&1 | ForEach-Object { "$_" }
    $failed = $LASTEXITCODE -ne 0
    $ErrorActionPreference = 'Stop'
    if ($failed) { throw 'TinyASR no compilo.' }
}
catch {
    if ($env:CI) { throw }
    Write-Output "warning SCOUT1001: $($_.Exception.Message) Scout se compila sin TinyASR."
}
finally { $env:RUSTFLAGS = $previous }
exit 0
