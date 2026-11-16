param([Parameter(Mandatory=$true)][string]$OutputDirectory,[string]$RustcPath='C:/Work/tools/rust/rustup/toolchains/1.97.1-x86_64-pc-windows-msvc/bin/rustc.exe',[string]$Revision,[string]$Version='0.13.12-alpha.20261116',[string]$ArtifactsPath)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$out=[IO.Path]::GetFullPath($OutputDirectory)
if(-not $ArtifactsPath){$ArtifactsPath=Join-Path $root ('.evaluation/keyboard-build-'+[Guid]::NewGuid().ToString('N'))}
if(-not $Revision){$Revision=& git -C $root rev-parse HEAD;if($LASTEXITCODE -ne 0){throw 'Indica la revisiÃ³n de origen.'}}
if((Test-Path -LiteralPath $out) -and @(Get-ChildItem -LiteralPath $out -Force).Count){throw 'Usa una carpeta nueva y vacÃ­a.'}
New-Item -ItemType Directory -Path $out -Force | Out-Null
& dotnet publish (Join-Path $root 'src/Scout.KeyBridge/Scout.KeyBridge.csproj') --artifacts-path (Join-Path (Split-Path $out) 'keyboard-build-artifacts') --artifacts-path $ArtifactsPath -c Release -r win-x64 --self-contained true -p:DebugType=None "-p:Version=$Version" "-p:SourceRevisionId=$Revision" -o $out
if($LASTEXITCODE -ne 0){throw 'FallÃ³ la publicaciÃ³n del auxiliar.'}
$sysroot=& $RustcPath --print sysroot
if($LASTEXITCODE -ne 0){throw 'Falta el compilador Rust.'}
$linker=Join-Path $sysroot 'lib/rustlib/x86_64-pc-windows-msvc/bin/rust-lld.exe'
& $RustcPath (Join-Path $root 'src/Scout.KeyBridge/launcher.rs') -C opt-level=z -C panic=abort -C "linker=$linker" -C link-arg=/ENTRY:mainCRTStartup -C link-arg=/SUBSYSTEM:WINDOWS -C link-arg=/NODEFAULTLIB -C link-arg=/DEBUG:NONE -o (Join-Path $out 'Scout.KeyBridge.Launch.exe')
if($LASTEXITCODE -ne 0){throw 'FallÃ³ el lanzador nativo.'}
$files=[ordered]@{}
Get-ChildItem -LiteralPath $out -File -Recurse | Sort-Object FullName | ForEach-Object {
    $name=[IO.Path]::GetRelativePath($out,$_.FullName)
    $files[$name]=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
}
$files | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $out 'bridge-files.json') -Encoding utf8
Write-Output ('Paquete del auxiliar: '+$files.Count+' archivos; '+$out)
