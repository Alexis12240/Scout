# Ensayo de la ventana con un micrófono virtual: baja los modelos, graba cuatro frases y pide el resultado.
param([string]$App, [string]$Voices, [string]$Shots)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing
New-Item -ItemType Directory -Force $Shots | Out-Null
$process = Start-Process $App -PassThru
$A = [System.Windows.Automation.AutomationElement]
function Window { $c = New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $process.Id); $A::RootElement.FindFirst('Children', $c) }
function Find([string]$start, [int]$seconds) {
  $until = (Get-Date).AddSeconds($seconds)
  while ((Get-Date) -lt $until) {
    if ($process.HasExited) { throw "La ventana se cerró ($($process.ExitCode))." }
    if ($w = Window) {
      $c = New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
      foreach ($b in $w.FindAll('Descendants', $c)) { if ($b.Current.Name.StartsWith($start)) { return $b } }
    }
    Start-Sleep -Milliseconds 100
  }
  Shot 'fallo'; throw "No salió el botón «$start»."
}
function Press([string]$start, [int]$seconds = 20) { (Find $start $seconds).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Shot([string]$name) {
  Start-Sleep -Milliseconds 300
  $r = (Window).Current.BoundingRectangle
  $image = New-Object System.Drawing.Bitmap([int]$r.Width, [int]$r.Height)
  [System.Drawing.Graphics]::FromImage($image).CopyFromScreen([int]$r.X, [int]$r.Y, 0, 0, $image.Size)
  $image.Save((Join-Path $Shots "$name.png"))
}
Find 'Bajarlos' 40 | Out-Null; Shot '1-modelos'; Press 'Bajarlos'
Find 'Empezar' 600 | Out-Null; Shot '2-inicio'; Press 'Empezar'
Find 'Entendido' 10 | Out-Null; Shot '3-parte'; Press 'Entendido'
foreach ($id in 'a1', 'a2', 'a4', 'a5') {
  Press 'Grabar'; Find 'Ya la dije' 15 | Out-Null
  $player = New-Object System.Media.SoundPlayer (Join-Path $Voices "$id.wav")
  if ($id -eq 'a2') { $player.Play(); Start-Sleep -Milliseconds 900; Shot '4-grabando'; Start-Sleep 3 } else { $player.PlaySync() }
  Press 'Ya la dije'
}
Find 'Grabar' 15 | Out-Null; Shot '5-frase'; Press 'Descansar'
Press 'Ver el resultado con'; Find 'Copiar el resultado' 400 | Out-Null; Shot '6-resultado'
$report = Get-Content (Join-Path (Split-Path $App) 'datos/grabaciones/resultado.txt') -Raw -Encoding utf8
$report
if ($report -notmatch 'SCOUT · 4 frases' -or $report -match 'NO SE PUDO PROBAR') { throw 'El resultado no está completo.' }
(Window).GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
if (-not $process.WaitForExit(20000)) { throw 'No se cerró.' }
if (Test-Path "$env:LOCALAPPDATA/Scout") { throw 'Escribió en la carpeta de Scout.' }
