<#
.SYNOPSIS
    Builds the speech runtime archive pinned as "whisper" in semantic/runtime-lock.json.

.DESCRIPTION
    whisper.cpp publishes no Windows Vulkan binary (only CPU, BLAS and CUDA). Scout's
    speech decoder must use any GPU vendor and fall back to CPU, so it is built here from
    the same release Scout used before (b5454) with the official release flags plus
    GGML_VULKAN=ON. /Brepro makes the PE files depend on the sources and toolchain only,
    and the build always runs in one fixed folder (the DLLs embed source and PDB paths),
    so a rebuild with the same inputs reproduces the archive hash.

    Requires Visual Studio 2022 Build Tools (C++), Git and the LunarG Vulkan SDK.
    The archive holds Release/whisper-cli.exe, whisper.dll, every ggml*.dll, the
    whisper.cpp licence and BUILD-INFO.txt.

.EXAMPLE
    pwsh tools/Build-WhisperVulkan.ps1 -Output C:\ScoutBuilds\inputs
#>
param(
    [Parameter(Mandatory)][string]$Output,
    [string]$VulkanSdk = $env:VULKAN_SDK
)
$ErrorActionPreference = 'Stop'
$Tag = 'b5454'
$Commit = 'd1be6fde11ac6e0407606b4e42fe72d34add8037'
$ArchiveName = 'whisper-b5454-vulkan-x64.zip'
# Fixed: the binaries embed this path, so it is part of the reproducible input.
$WorkRoot = 'C:\ScoutBuilds\whisper-vulkan-build'

if (-not $VulkanSdk -or -not (Test-Path (Join-Path $VulkanSdk 'Bin\glslc.exe'))) { throw 'Vulkan SDK not found: pass -VulkanSdk or set VULKAN_SDK.' }
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath | Select-Object -First 1
if (-not $vs) { throw 'Visual Studio 2022 C++ build tools not found.' }
$cmake = Get-ChildItem (Join-Path $vs 'Common7\IDE\CommonExtensions\Microsoft\CMake') -Recurse -Filter cmake.exe | Select-Object -First 1
if (-not $cmake) { throw 'CMake from Visual Studio not found.' }

$source = Join-Path $WorkRoot 'source'
$build = Join-Path $WorkRoot 'build'
# The folder belongs to this script; a previous build's tree is replaced.
if (Test-Path $WorkRoot) { Remove-Item -Recurse -Force $WorkRoot }
New-Item -ItemType Directory -Force $WorkRoot | Out-Null
git clone --quiet --branch $Tag --depth 1 https://github.com/ggml-org/whisper.cpp $source
$head = git -C $source rev-parse HEAD
if ($head -ne $Commit) { throw "Tag $Tag resolves to $head, expected $Commit." }

$env:VULKAN_SDK = $VulkanSdk
$env:PATH = (Join-Path $VulkanSdk 'Bin') + ';' + $env:PATH
& $cmake.FullName -S $source -B $build -G 'Visual Studio 17 2022' -A x64 `
    -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=ON -DWHISPER_SDL2=OFF -DGGML_NATIVE=OFF `
    -DGGML_BACKEND_DL=ON -DGGML_CPU_ALL_VARIANTS=ON -DGGML_VULKAN=ON -DWHISPER_BUILD_TESTS=OFF `
    '-DCMAKE_C_FLAGS=/Brepro' '-DCMAKE_CXX_FLAGS=/Brepro /EHsc' `
    '-DCMAKE_SHARED_LINKER_FLAGS=/Brepro' '-DCMAKE_EXE_LINKER_FLAGS=/Brepro' '-DCMAKE_MODULE_LINKER_FLAGS=/Brepro'
if ($LASTEXITCODE -ne 0) { throw 'CMake configure failed.' }
& $cmake.FullName --build $build --config Release -j ([Environment]::ProcessorCount)
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }

$bin = Join-Path $build 'bin\Release'
$stage = Join-Path $WorkRoot 'stage\Release'
New-Item -ItemType Directory -Force $stage | Out-Null
$files = @(Get-Item (Join-Path $bin 'whisper-cli.exe'), (Join-Path $bin 'whisper.dll')) + @(Get-ChildItem $bin -Filter 'ggml*.dll')
if (-not ($files.Name -contains 'ggml-vulkan.dll')) { throw 'The build did not produce ggml-vulkan.dll.' }
foreach ($file in $files) { Copy-Item $file.FullName $stage }
Copy-Item (Join-Path $source 'LICENSE') (Join-Path $stage 'LICENSE-whisper.cpp.txt')
$sdkVersion = Split-Path $VulkanSdk -Leaf
$msvc = (Get-ChildItem (Join-Path $vs 'VC\Tools\MSVC') | Sort-Object Name | Select-Object -Last 1).Name
Set-Content -Encoding utf8 (Join-Path $stage 'BUILD-INFO.txt') @(
    "whisper.cpp $Tag ($Commit) https://github.com/ggml-org/whisper.cpp",
    "Vulkan SDK $sdkVersion; MSVC $msvc; Visual Studio 17 2022 x64 Release; /Brepro",
    'GGML_VULKAN=ON GGML_BACKEND_DL=ON GGML_CPU_ALL_VARIANTS=ON GGML_NATIVE=OFF BUILD_SHARED_LIBS=ON WHISPER_SDL2=OFF')

# Deterministic archive: sorted entries, fixed timestamp, so its hash depends on bytes only.
Add-Type -AssemblyName System.IO.Compression
New-Item -ItemType Directory -Force $Output | Out-Null
$archive = Join-Path $Output $ArchiveName
if (Test-Path $archive) { throw "Archive already exists: $archive" }
$stream = [IO.File]::Open($archive, 'CreateNew')
try {
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in Get-ChildItem $stage | Sort-Object Name) {
            $entry = $zip.CreateEntry('Release/' + $file.Name, [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(2026, 10, 6, 0, 0, 0, [TimeSpan]::Zero)
            $writer = $entry.Open(); try { $bytes = [IO.File]::ReadAllBytes($file.FullName); $writer.Write($bytes, 0, $bytes.Length) } finally { $writer.Dispose() }
        }
    } finally { $zip.Dispose() }
} finally { $stream.Dispose() }
$hash = (Get-FileHash $archive -Algorithm SHA256).Hash.ToLowerInvariant()
"$ArchiveName $hash"
