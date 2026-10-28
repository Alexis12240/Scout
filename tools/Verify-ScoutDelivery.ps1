param([string]$Directory=$PSScriptRoot)
$ErrorActionPreference='Stop'
try {
    $deliveryRoot=[IO.Path]::GetFullPath($Directory).TrimEnd('\')
    $prefix=$deliveryRoot+'\'
    $manifest=Join-Path $deliveryRoot 'SHA256SUMS.txt'
    $expected=@{}
    foreach($line in [IO.File]::ReadLines($manifest)) {
        if($line -notmatch '^([A-Fa-f0-9]{64})  (.+)$') { throw 'Formato de inventario inválido.' }
        $hash=$Matches[1];$relative=$Matches[2]
        if($relative.Contains(':') -or ($relative -split '[/\\]') -contains '..') { throw 'Ruta fuera del paquete.' }
        $file=[IO.Path]::GetFullPath((Join-Path $deliveryRoot $relative))
        if(-not $file.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase) -or $expected.ContainsKey($file)) { throw 'Ruta ambigua o fuera del paquete.' }
        $expected[$file]=$hash
    }
    $pending=[Collections.Generic.Stack[string]]::new();$pending.Push($deliveryRoot);$count=0
    while($pending.Count) {
        $folder=$pending.Pop()
        if((Get-Item -LiteralPath $folder -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'El paquete atraviesa un enlace.' }
        foreach($item in Get-ChildItem -LiteralPath $folder -Force) {
            if($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'El paquete contiene un enlace.' }
            if($item.PSIsContainer) { $pending.Push($item.FullName);continue }
            if($item.FullName -eq $manifest) { continue }
            if(-not $expected.ContainsKey($item.FullName)) { throw ('Archivo no inventariado: '+$item.Name) }
            if((Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash -ne $expected[$item.FullName]) { throw ('Archivo alterado: '+$item.Name) }
            $count++
        }
    }
    if($count -ne $expected.Count) { throw 'Faltan archivos del paquete.' }
    Write-Output ('Scout: '+$count+' archivos verificados correctamente. No se instaló ni modificó Scout.')
    exit 0
} catch {
    Write-Error ('No se pudo verificar la entrega: '+$_.Exception.Message)
    exit 1
}
