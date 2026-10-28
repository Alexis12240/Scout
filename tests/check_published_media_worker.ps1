param(
 [string]$Executable = 'C:/Work/active/Scout/Scout-dev/app/Scout.exe',
 [string]$Fixtures = 'C:/Work/active/Scout/Scout-dev/.evaluation/multimodal-current/fixtures',
 [string]$Output = 'C:/Work/active/Scout/Scout-dev/.evaluation/pipeline-current/published-worker',
 [string]$AdditionalPdf = ''
)
$ErrorActionPreference='Stop'
$run=Join-Path $Output ([guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $run -Force | Out-Null
$inputs=@('photo.jpg','mixed.pdf');if($AdditionalPdf){$inputs+= $AdditionalPdf}
$results=foreach($inputFile in $inputs){
 $name=[IO.Path]::GetFileName($inputFile)
 $work=Join-Path $run $name
 New-Item -ItemType Directory -Path $work | Out-Null
 $source=Get-Item -LiteralPath $(if([IO.Path]::IsPathFullyQualified($inputFile)){$inputFile}else{Join-Path $Fixtures $inputFile})
 $originalHash=(Get-FileHash -LiteralPath $source.FullName -Algorithm SHA256).Hash
 $request=Join-Path $work 'request.json'
 $response=Join-Path $work 'response.json'
 @{Path=$source.FullName;Bytes=$source.Length;Stamp=$source.LastWriteTimeUtc.Ticks;Page=0;MaxPixels=20000000} |
  ConvertTo-Json | Set-Content -LiteralPath $request -Encoding utf8
 $watch=[Diagnostics.Stopwatch]::StartNew()
 $process=Start-Process -FilePath $Executable -ArgumentList @('--media-visual-worker',"`"$request`"","`"$response`"") -WorkingDirectory $work -WindowStyle Hidden -PassThru
 try {
  if(!$process.WaitForExit(20000)){throw "El lector publicado se bloqueó: $name"}
  if($process.ExitCode -ne 0){throw "El lector publicado falló: $name ($($process.ExitCode))"}
  $reply=Get-Content -LiteralPath $response -Raw | ConvertFrom-Json
  if($reply.Total -lt 1 -or $reply.Width -lt 1 -or $reply.Height -lt 1 -or !(Test-Path -LiteralPath (Join-Path $work 'image.png'))){throw 'Respuesta visual incompleta'}
  if((Get-FileHash -LiteralPath $source.FullName -Algorithm SHA256).Hash -ne $originalHash){throw 'El original cambió durante la prueba'}
  [pscustomobject]@{file=$name;original_unchanged=$true;exit_code=$process.ExitCode;milliseconds=$watch.ElapsedMilliseconds;reply=$reply}
 } finally {if(!$process.HasExited){$process.Kill($true)};$process.Dispose()}
}
$results | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $run 'result.json') -Encoding utf8
$results | ConvertTo-Json -Depth 4
