param([ValidateSet("Ninguna","Scout","Semantica","Comprobar","Gpu")][string]$Operacion="Ninguna")
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase
[xml]$view = @'
<Window xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Title="Scout · Instalacion" Width="700" Height="610" WindowStartupLocation="CenterScreen" Background="#202126" Foreground="#EEF0F6" FontFamily="Segoe UI Variable Text, Segoe UI">
<Window.Resources><Style TargetType="Button"><Setter Property="Margin" Value="4"/><Setter Property="Padding" Value="14,9"/><Setter Property="Background" Value="#363C4C"/><Setter Property="Foreground" Value="#EEF0F6"/><Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button"><Border x:Name="Chrome" Background="{TemplateBinding Background}" CornerRadius="6" Padding="{TemplateBinding Padding}"><ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/></Border><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Chrome" Property="Background" Value="#475772"/></Trigger><Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Chrome" Property="Background" Value="#475772"/></Trigger><Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.4"/></Trigger></ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style></Window.Resources>
<Grid Margin="26"><Grid.RowDefinitions><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="Auto"/><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
<StackPanel><TextBlock Text="Scout" FontSize="28" FontWeight="SemiBold"/><TextBlock Text="Preparar y comprobar componentes opcionales" Foreground="#A8B3C8" Margin="0,5,0,18"/></StackPanel>
<WrapPanel Grid.Row="1"><Button x:Name="AppButton" Content="Instalar / actualizar Scout"/><Button x:Name="SemanticButton" Content="Preparar / comprobar semantica"/><Button x:Name="VerifyButton" Content="Comprobar semantica"/><Button x:Name="GpuButton" Content="Preparar GPU NVIDIA" Visibility="Collapsed"/></WrapPanel>
<StackPanel Grid.Row="2" Margin="0,14,0,10"><WrapPanel VerticalAlignment="Center"><TextBlock Text="Motor semantico" VerticalAlignment="Center" Margin="0,0,10,0"/><ComboBox x:Name="Backend" Width="170" SelectedIndex="0"><ComboBoxItem Content="CPU"/><ComboBoxItem Content="NVIDIA (CUDA)"/></ComboBox><CheckBox x:Name="Repair" Content="Reparar si esta dañado" VerticalAlignment="Center" Margin="16,0,0,0"/></WrapPanel><TextBlock Text="Se comprueba lo instalado y se reutiliza todo componente compatible." Foreground="#A8B3C8" Margin="0,10,0,0" TextWrapping="Wrap"/><TextBlock x:Name="Status" Text="Elige una operacion. La semantica es opcional." Margin="0,14,0,0" TextWrapping="Wrap"/></StackPanel>
<ProgressBar Foreground="#6AB7FF" Background="#303744" Grid.Row="3" x:Name="Progress" Height="8" Minimum="0" Maximum="6" Value="0"/>
<TextBlock Grid.Row="4" x:Name="Stage" Text="Se conservan tus carpetas, favoritos e indices. Cierra Scout desde su bandeja antes de actualizar." Foreground="#A8B3C8" Margin="0,12,0,14" TextWrapping="Wrap"/>
<Expander Grid.Row="5" Header="Detalles tecnicos y registro"><TextBox x:Name="Log" IsReadOnly="True" TextWrapping="Wrap" VerticalScrollBarVisibility="Auto" Background="#191A1E" Foreground="#B8C6DD" FontFamily="Consolas" FontSize="11"/></Expander>
<StackPanel Grid.Row="6" Orientation="Horizontal" HorizontalAlignment="Right"><Button x:Name="OpenButton" Content="Abrir Scout" IsEnabled="False"/><Button x:Name="CloseButton" Content="Cerrar"/></StackPanel>
</Grid></Window>
'@
$reader = New-Object System.Xml.XmlNodeReader $view
$window = [Windows.Markup.XamlReader]::Load($reader)
$controls = @{}
foreach ($name in @('AppButton','SemanticButton','VerifyButton','GpuButton','Status','Progress','Stage','Log','OpenButton','CloseButton','Backend','Repair')) { $controls[$name] = $window.FindName($name) }
$canInstallApp = Test-Path (Join-Path $PSScriptRoot 'app\Scout.exe')
$controls.AppButton.Visibility = if ($canInstallApp) { 'Visible' } else { 'Collapsed' }
# Conserva el backend existente al abrir el preparador; no cambia CUDA por CPU
# solo por usar el acceso genérico «Preparar semántica».
$installedVersion = Join-Path $env:LOCALAPPDATA 'Scout\semantic-runtime\.venv\Lib\site-packages\torch\version.py'
if (Test-Path -LiteralPath $installedVersion) {
    $versionText = Get-Content -LiteralPath $installedVersion -Raw
    if ($versionText -match '(?m)^cuda(?:\s*:\s*[^=]+)?\s*=\s*[''"]') { $controls.Backend.SelectedIndex = 1 }
}
$script:running = $null
$script:outputPath = ''
$script:errorPath = ''
$setupRoot = $PSScriptRoot
$timer = New-Object Windows.Threading.DispatcherTimer
$timer.Interval = [TimeSpan]::FromMilliseconds(500)
function Start-Operation([string]$filename, [bool]$appInstall) {
    if ($script:running -and -not $script:running.HasExited) { return }
    $logRoot = Join-Path $env:LOCALAPPDATA 'Scout\setup-logs'
    New-Item -ItemType Directory -Path $logRoot -Force | Out-Null
    $sessionName = [Guid]::NewGuid().ToString('N')
    $script:outputPath = Join-Path $logRoot ($sessionName + '.log')
    $script:errorPath = Join-Path $logRoot ($sessionName + '.err')
    $script:resultPath = Join-Path $logRoot ($sessionName + '.result.json')
    $script:stagePath = Join-Path $logRoot ($sessionName + '.stage.json')
    $script:installingApp = $appInstall
    $script:stageNumber = 0
    $controls.Progress.Value = 0
    $controls.Status.Text = 'Iniciando...'
    $controls.Stage.Text = 'Las dependencias pueden requerir autorizacion de Windows. No cierres esta ventana durante la instalacion.'
    foreach ($key in @('AppButton','SemanticButton','VerifyButton','GpuButton','OpenButton','CloseButton','Backend','Repair')) { $controls[$key].IsEnabled = $false }
    $script:operationName = switch ($filename) {
        'INSTALAR.ps1' { 'Scout' }
        'INSTALAR_SEMANTICA.ps1' { 'Semantica' }
        'VERIFICAR_SEMANTICA.ps1' { 'Comprobar' }
        'INSTALAR_GPU.ps1' { 'Gpu' }
        default { throw 'Operacion desconocida.' }
    }
    $backend = if ($filename -eq 'INSTALAR_GPU.ps1' -or $controls.Backend.SelectedIndex -eq 1) { 'CUDA' } else { 'CPU' }
    $repair = if ($controls.Repair.IsChecked) { ' -Repair' } else { '' }
    $arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + (Join-Path $setupRoot 'EJECUTAR_OPERACION.ps1') + '" -Operacion ' + $script:operationName + ' -Resultado "' + $script:resultPath + '" -Progreso "' + $script:stagePath + '" -Backend ' + $backend + $repair
    try {
        $script:running = Start-Process -FilePath (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') -ArgumentList $arguments -WindowStyle Hidden -RedirectStandardOutput $script:outputPath -RedirectStandardError $script:errorPath -PassThru
        $timer.Start()
    } catch {
        $controls.Status.Text = 'No se pudo iniciar: ' + $_.Exception.Message
        foreach ($key in @('AppButton','SemanticButton','VerifyButton','GpuButton','CloseButton')) { $controls[$key].IsEnabled = $true }
            if ($controls.Backend) { $controls.Backend.IsEnabled = $true; $controls.Repair.IsEnabled = $true }
    }
}
$timer.Add_Tick({
    try {
        $output = if (Test-Path $script:outputPath) { Get-Content -LiteralPath $script:outputPath -Tail 180 -ErrorAction SilentlyContinue } else { '' }
        $errors = if (Test-Path $script:errorPath) { Get-Content -LiteralPath $script:errorPath -Tail 180 -ErrorAction SilentlyContinue } else { '' }
        $output = $output -join [Environment]::NewLine
        $errors = $errors -join [Environment]::NewLine
        $controls.Log.Text = ($output + "`r`n" + $errors)
        $controls.Log.ScrollToEnd()
        $matches = [regex]::Matches($output, 'SCOUT_STAGE\|(\d+)\|([^\r\n]+)')
        if ($matches.Count -gt 0) {
            $last = $matches[$matches.Count - 1]
            $script:stageNumber = [int]$last.Groups[1].Value
            $controls.Progress.Value = [Math]::Max(0, $script:stageNumber - 1)
            $controls.Status.Text = $last.Groups[2].Value
        }
        if ($script:stagePath -and (Test-Path -LiteralPath $script:stagePath)) {
            try {
                $stage = Get-Content -LiteralPath $script:stagePath -Raw | ConvertFrom-Json
                if ($stage.Stage -ge 1 -and $stage.Stage -le 6) {
                    $script:stageNumber = [int]$stage.Stage
                    $controls.Progress.Value = [Math]::Max(0, $script:stageNumber - 1)
                    $controls.Status.Text = [string]$stage.Message
                }
            } catch { } # Un cambio de etapa no debe interrumpir el asistente.
        }
        $controls.Stage.Text = 'Etapa ' + $script:stageNumber + '/6. La barra representa etapas completadas; las descargas pueden tardar.'
        if ($script:running.HasExited) {
            $script:running.WaitForExit()
            $timer.Stop()
            $result = $null
            if (Test-Path -LiteralPath $script:resultPath) {
                try { $result = Get-Content -LiteralPath $script:resultPath -Raw | ConvertFrom-Json } catch { $result = $null }
            }
            if ($null -ne $result -and $result.Operation -eq $script:operationName -and $null -ne $result.ExitCode -and $result.ExitCode -eq 0) {
                $controls.Progress.Value = 6
                $controls.Status.Text = 'Operacion completada.'
                $controls.Stage.Text = 'Registro: ' + $script:outputPath
            } else {
                $reason = if ($null -ne $result -and $result.Message) { [string]$result.Message } else { 'El proceso termino sin confirmar su resultado. Abre Detalles tecnicos.' }
                $controls.Status.Text = $reason
                $controls.Stage.Text = 'Registros: ' + $script:outputPath + ' y ' + $script:errorPath
                $controls.Log.Text += "`r`n" + $reason
            }
            foreach ($key in @('AppButton','SemanticButton','VerifyButton','GpuButton','CloseButton')) { $controls[$key].IsEnabled = $true }
            if ($controls.Backend) { $controls.Backend.IsEnabled = $true; $controls.Repair.IsEnabled = $true }
            $controls.OpenButton.IsEnabled = Test-Path (Join-Path $env:LOCALAPPDATA 'Programs\Scout\Scout.exe')
            $script:running.Dispose()
            $script:running = $null
        }
    } catch { $controls.Stage.Text = 'Esperando al proceso de instalacion...' }
})
$controls.AppButton.Add_Click({ Start-Operation 'INSTALAR.ps1' $true })
$controls.SemanticButton.Add_Click({ Start-Operation 'INSTALAR_SEMANTICA.ps1' $false })
$controls.VerifyButton.Add_Click({ Start-Operation 'VERIFICAR_SEMANTICA.ps1' $false })
$controls.GpuButton.Add_Click({ Start-Operation 'INSTALAR_GPU.ps1' $false })
$controls.OpenButton.Add_Click({ Start-Process (Join-Path $env:LOCALAPPDATA 'Programs\Scout\Scout.exe') })
$controls.CloseButton.Add_Click({ $window.Close() })
$window.Add_Closing({ param($sender,$eventArgs) if ($script:running -and -not $script:running.HasExited) { $eventArgs.Cancel = $true; $controls.Stage.Text = 'Espera a que termine la operacion. No se interrumpen instaladores de dependencias en curso.' } })
$window.Add_Closed({ $timer.Stop() })
$window.Add_Loaded({
    if ($Operacion -eq 'Scout') { Start-Operation 'INSTALAR.ps1' $true }
    elseif ($Operacion -eq 'Semantica') { Start-Operation 'INSTALAR_SEMANTICA.ps1' $false }
    elseif ($Operacion -eq 'Gpu') { $controls.Backend.SelectedIndex = 1; Start-Operation 'INSTALAR_GPU.ps1' $false }
    elseif ($Operacion -eq 'Comprobar') { Start-Operation 'VERIFICAR_SEMANTICA.ps1' $false }
})
$window.ShowDialog() | Out-Null
