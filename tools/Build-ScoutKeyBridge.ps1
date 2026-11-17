param([Parameter(Mandatory=$true)][string]$OutputDirectory,[string]$RustcPath,[string]$Revision,[string]$Version,[string]$ArtifactsPath)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
if(-not $Version){
    [xml]$csproj=Get-Content -LiteralPath (Join-Path $root 'src/Scout.KeyBridge/Scout.KeyBridge.csproj') -Raw
    $Version=$csproj.Project.PropertyGroup.Version
    if(-not $Version){$Version='0.13.12-alpha.20261116'}
}
if(-not $RustcPath){
    $rustcCmd=Get-Command rustc.exe -ErrorAction SilentlyContinue
    if($rustcCmd){$RustcPath=$rustcCmd.Source}
    if(-not $RustcPath -and $env:CARGO_HOME){$c=Join-Path $env:CARGO_HOME 'bin/rustc.exe';if(Test-Path -LiteralPath $c){$RustcPath=$c}}
    if(-not $RustcPath -and $env:USERPROFILE){$c=Join-Path $env:USERPROFILE '.cargo/bin/rustc.exe';if(Test-Path -LiteralPath $c){$RustcPath=$c}}
    if(-not $RustcPath -and (Test-Path -LiteralPath 'C:/Work/tools/rust/rustup/toolchains')){
        $RustcPath=Get-ChildItem -LiteralPath 'C:/Work/tools/rust/rustup/toolchains' -Directory -ErrorAction SilentlyContinue |
            Sort-Object Name -Descending |
            ForEach-Object {Join-Path $_.FullName 'bin/rustc.exe'} |
            Where-Object {Test-Path -LiteralPath $_} |
            Select-Object -First 1
    }
    if(-not $RustcPath){throw 'Rust/rustc no disponible. Instale el toolchain MSVC o indique -RustcPath.'}
}
elseif(-not (Test-Path -LiteralPath $RustcPath)){throw "No se encontro rustc en: $RustcPath"}
$out=[IO.Path]::GetFullPath($OutputDirectory)
if(-not $ArtifactsPath){$ArtifactsPath=Join-Path $root ('.evaluation/keyboard-build-'+[Guid]::NewGuid().ToString('N'))}
if(-not $Revision){$Revision=& git -C $root rev-parse HEAD;if($LASTEXITCODE -ne 0){throw 'Indica la revision de origen.'}}
if((Test-Path -LiteralPath $out) -and @(Get-ChildItem -LiteralPath $out -Force).Count){throw 'Usa una carpeta nueva y vacia.'}
New-Item -ItemType Directory -Path $out -Force | Out-Null
& dotnet publish (Join-Path $root 'src/Scout.KeyBridge/Scout.KeyBridge.csproj') --artifacts-path $ArtifactsPath -c Release -r win-x64 --self-contained true -p:DebugType=None "-p:Version=$Version" "-p:SourceRevisionId=$Revision" -o $out
if($LASTEXITCODE -ne 0){throw 'Fallo la publicacion del auxiliar.'}
$sysroot=& $RustcPath --print sysroot
if($LASTEXITCODE -ne 0){throw 'Falta el compilador Rust.'}
$linker=Join-Path $sysroot 'lib/rustlib/x86_64-pc-windows-msvc/bin/rust-lld.exe'
if(-not (Test-Path -LiteralPath $linker)){throw 'Falta rust-lld del toolchain x64 MSVC.'}
# Icon and description for Task Manager. rc.exe comes with the Windows SDK; without it the
# launcher still builds, only without its icon.
$launcherResourceArgs=@()
$rc=Get-ChildItem 'C:/Program Files (x86)/Windows Kits/10/bin' -Recurse -Filter rc.exe -ErrorAction SilentlyContinue | Where-Object {$_.Directory.Name -eq 'x64'} | Sort-Object FullName | Select-Object -Last 1
if($rc){
    New-Item -ItemType Directory -Path $ArtifactsPath -Force | Out-Null
    $res=Join-Path $ArtifactsPath 'launcher.res'
    Push-Location (Join-Path $root 'src/Scout.KeyBridge');try{& $rc.FullName /nologo /fo $res launcher.rc}finally{Pop-Location}
    if($LASTEXITCODE -ne 0){throw 'Fallo el recurso del lanzador nativo.'}
    $launcherResourceArgs=@('-C',"link-arg=$res")
}else{Write-Warning 'rc.exe no disponible: el lanzador nativo se compila sin icono.'}
& $RustcPath (Join-Path $root 'src/Scout.KeyBridge/launcher.rs') -C opt-level=z -C panic=abort -C "linker=$linker" -C link-arg=/ENTRY:mainCRTStartup -C link-arg=/SUBSYSTEM:WINDOWS -C link-arg=/NODEFAULTLIB -C link-arg=/DEBUG:NONE @launcherResourceArgs -o (Join-Path $out 'Scout.KeyBridge.Launch.exe')
if($LASTEXITCODE -ne 0){throw 'Fallo el lanzador nativo.'}
$files=[ordered]@{}
Get-ChildItem -LiteralPath $out -File -Recurse | Sort-Object FullName | ForEach-Object {
    $name=[IO.Path]::GetRelativePath($out,$_.FullName)
    $files[$name]=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
}
$files | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $out 'bridge-files.json') -Encoding utf8
Write-Output ('Paquete del auxiliar: '+$files.Count+' archivos; '+$out)
