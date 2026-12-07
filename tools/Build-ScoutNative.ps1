param([string]$CargoPath)
$ErrorActionPreference = 'Stop'
$repoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
function Resolve-RustTool([string]$ExeName) {
    $cmd = Get-Command $ExeName -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    $candidates = [System.Collections.Generic.List[string]]::new()
    if ($env:CARGO_HOME) { $candidates.Add((Join-Path $env:CARGO_HOME "bin/$ExeName")) }
    if ($env:USERPROFILE) { $candidates.Add((Join-Path $env:USERPROFILE ".cargo/bin/$ExeName")) }
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    $rustupRoots = [System.Collections.Generic.List[string]]::new()
    if ($env:RUSTUP_HOME) { $rustupRoots.Add((Join-Path $env:RUSTUP_HOME 'toolchains')) }
    if ($env:USERPROFILE) { $rustupRoots.Add((Join-Path $env:USERPROFILE '.rustup/toolchains')) }
    foreach ($toolchainsRoot in $rustupRoots) {
        if (Test-Path -LiteralPath $toolchainsRoot) {
            $toolchainBin = Get-ChildItem -LiteralPath $toolchainsRoot -Directory -ErrorAction SilentlyContinue |
                Sort-Object Name -Descending |
                ForEach-Object { Join-Path $_.FullName "bin/$ExeName" } |
                Where-Object { Test-Path -LiteralPath $_ } |
                Select-Object -First 1
            if ($toolchainBin) { return $toolchainBin }
        }
    }
    return $null
}
if (-not $CargoPath) {
    $CargoPath = Resolve-RustTool 'cargo.exe'
    if (-not $CargoPath) { throw 'Rust/Cargo no disponible. Instale el toolchain MSVC o indique -CargoPath.' }
}
elseif (-not (Test-Path -LiteralPath $CargoPath)) {
    throw "No se encontro Cargo en: $CargoPath"
}
$previousRustc = $env:RUSTC
try {
    $siblingRustc = Join-Path (Split-Path $CargoPath) 'rustc.exe'
    if (Test-Path -LiteralPath $siblingRustc) { $env:RUSTC = $siblingRustc }
    elseif (-not $env:RUSTC) {
        $resolvedRustc = Resolve-RustTool 'rustc.exe'
        if (-not $resolvedRustc) { throw 'No se encontro rustc.exe en el toolchain.' }
        $env:RUSTC = $resolvedRustc
    }
    $sysroot = & $env:RUSTC --print sysroot
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo localizar el toolchain Rust.' }
    $linker = Join-Path $sysroot 'lib/rustlib/x86_64-pc-windows-msvc/bin/rust-lld.exe'
    if (-not (Test-Path -LiteralPath $linker)) { throw 'Falta rust-lld del toolchain x64 MSVC.' }
    # no_std + raw-dylib: no CRT, SDK import libraries, registry or network needed.
    & $CargoPath rustc --manifest-path (Join-Path $repoRoot 'native/scout_identity/Cargo.toml') --target-dir (Join-Path $repoRoot 'native/scout_identity/target') --release --offline --locked -- -C "linker=$linker" -C 'link-arg=/NOENTRY' -C 'link-arg=/NODEFAULTLIB'
    if ($LASTEXITCODE -ne 0) { throw "Rust build failed: $LASTEXITCODE" }
} finally { $env:RUSTC = $previousRustc }
