param([string]$CargoPath)
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if (-not $CargoPath) {
    $cargoCommand = Get-Command cargo.exe -ErrorAction SilentlyContinue
    if ($cargoCommand) { $CargoPath = $cargoCommand.Source }
    elseif (Test-Path -LiteralPath 'C:/Work/tools/rust/rustup/toolchains/1.97.1-x86_64-pc-windows-msvc/bin/cargo.exe') {
        $CargoPath = 'C:/Work/tools/rust/rustup/toolchains/1.97.1-x86_64-pc-windows-msvc/bin/cargo.exe'
    } else { throw 'Rust/Cargo no disponible. Instale el toolchain MSVC o indique -CargoPath.' }
}
$previousRustc = $env:RUSTC
try {
    $siblingRustc = Join-Path (Split-Path $CargoPath) 'rustc.exe'
    if (Test-Path -LiteralPath $siblingRustc) { $env:RUSTC = $siblingRustc }
    elseif (-not $env:RUSTC) { $env:RUSTC = (Get-Command rustc.exe -ErrorAction Stop).Source }
    $sysroot = & $env:RUSTC --print sysroot
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo localizar el toolchain Rust.' }
    $linker = Join-Path $sysroot 'lib/rustlib/x86_64-pc-windows-msvc/bin/rust-lld.exe'
    if (-not (Test-Path -LiteralPath $linker)) { throw 'Falta rust-lld del toolchain x64 MSVC.' }
    # no_std + raw-dylib: no CRT, SDK import libraries, registry or network needed.
    & $CargoPath rustc --manifest-path (Join-Path $repoRoot 'native/scout_identity/Cargo.toml') --target-dir (Join-Path $repoRoot 'native/scout_identity/target') --release --offline --locked -- -C "linker=$linker" -C 'link-arg=/NOENTRY' -C 'link-arg=/NODEFAULTLIB'
    if ($LASTEXITCODE -ne 0) { throw "Rust build failed: $LASTEXITCODE" }
} finally { $env:RUSTC = $previousRustc }
