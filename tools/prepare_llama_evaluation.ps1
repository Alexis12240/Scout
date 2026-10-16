$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$scoutEvalRoot = Join-Path (Split-Path $PSScriptRoot -Parent) '.evaluation'
New-Item -ItemType Directory -Path $scoutEvalRoot -Force | Out-Null
$scoutAssets = @(
    @{ Name='llama-b11671-bin-win-vulkan-x64.zip'; Url='https://github.com/ggml-org/llama.cpp/releases/download/b11671/llama-b11671-bin-win-vulkan-x64.zip'; Hash='53758a131e48b51b284a41cec997a89446286b90340dd30f33f7e2532d1b7195' },
    @{ Name='embeddinggemma-2-Q8_0.gguf'; Url='https://huggingface.co/ggml-org/embeddinggemma-2-GGUF/resolve/bfcd298762cc34d0357ece5ebdd31791a3a374d8/embeddinggemma-2-Q8_0.gguf'; Hash='2188ac1deca4b77dffefd603c2776a9d76d9d74ec01841392982ebb840b09135' }
)
foreach ($scoutAsset in $scoutAssets) {
    $scoutDestination = Join-Path $scoutEvalRoot $scoutAsset.Name
    if (-not (Test-Path -LiteralPath $scoutDestination)) { Invoke-WebRequest -Uri $scoutAsset.Url -OutFile $scoutDestination }
    if ((Get-FileHash -LiteralPath $scoutDestination -Algorithm SHA256).Hash -ne $scoutAsset.Hash) { throw "Huella incorrecta: $($scoutAsset.Name)" }
    Write-Output "Verificado: $($scoutAsset.Name)"
}
$scoutNativeRoot = Join-Path $scoutEvalRoot 'llama-b11671-vulkan'
if (-not (Test-Path -LiteralPath $scoutNativeRoot)) {
    Expand-Archive -LiteralPath (Join-Path $scoutEvalRoot $scoutAssets[0].Name) -DestinationPath $scoutNativeRoot
}
$scoutAssets | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $scoutEvalRoot 'sources.json') -Encoding utf8
Get-ChildItem -LiteralPath $scoutNativeRoot -Filter llama-server.exe -Recurse | Select-Object -ExpandProperty FullName
