#Requires -Version 7.0
<#
.SYNOPSIS
    Compila Scout una vez y ejecuta las suites locales de tests/ con un resumen.

.DESCRIPTION
    1. Compila Scout.slnx una sola vez (Scout.Core se compila una vez para todos)
       y, después y en serie, los proyectos que la solución excluye de su
       compilación. Nunca lanza dos compilaciones a la vez.
    2. Ejecuta cada suite (tests/<Suite>) desde su binario ya compilado, con la
       raíz del repositorio como carpeta de trabajo, guarda un log por suite y
       continúa tras un fallo.
    3. Muestra una tabla resumen y termina con código 1 si algo falló.

    No toca %LOCALAPPDATA%\Scout, la instalación, servicios ni procesos de Scout
    en ejecución: las suites que lo harían, que necesitan datos personales,
    modelos, GPU o elevación, o que instalan ganchos globales, quedan fuera de
    la ejecución por defecto (ver $SuiteRules y docs/DESARROLLO_LOCAL.md).

.EXAMPLE
    pwsh tools/Run-ScoutChecks.ps1
.EXAMPLE
    pwsh tools/Run-ScoutChecks.ps1 -Filter Pdf -IncludeDesktop
.EXAMPLE
    pwsh tools/Run-ScoutChecks.ps1 -BuildOnly
#>
[CmdletBinding()]
param(
    # Patrón de nombre de suite (comodines de -like). Sin comodines se busca como subcadena.
    [string]$Filter = '*',
    # Solo compila; no ejecuta ninguna suite.
    [switch]$BuildOnly,
    # Reutiliza la compilación anterior (no compila nada).
    [switch]$NoBuild,
    # Ejecuta también las suites WPF/Win32 que crean ventanas en el escritorio.
    [switch]$IncludeDesktop,
    # Ejecuta también las pruebas Python tests/test_*.py.
    [switch]$IncludePython,
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    # Deja de ejecutar suites tras el primer fallo.
    [switch]$StopOnFirstFailure,
    # Carpeta de logs. Por defecto .evaluation/checks/<fecha> (ignorada por git).
    [string]$LogDirectory,
    # Tiempo máximo por suite, en segundos.
    [ValidateRange(10, 7200)]
    [int]$TimeoutSeconds = 600
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$RepoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$SolutionPath = Join-Path $RepoRoot 'Scout.slnx'
$FailureStates = @('FALLO', 'TIEMPO', 'NO COMPILA')
# Ruta de Python resuelta bajo demanda ('' = no disponible).
$script:PythonPath = $null

# Excepciones a la regla general «compilar y ejecutar sin argumentos».
# Category:
#   Run       se ejecuta por defecto (Args opcionales; {python} = Python local).
#   Desktop   crea ventanas en el escritorio; solo con -IncludeDesktop.
#   BuildOnly solo se compila: necesita argumentos con datos personales,
#             modelos/GPU o rutas de evaluación, o no es una suite.
#   Manual    solo se compila: ejecutarla puede interferir con el Scout del
#             usuario; se lanza a mano con Scout cerrado.
$SuiteRules = [ordered]@{
    'Scout.ActionPanel.Checks'        = @{ Category = 'Desktop'; Reason = 'WPF: abre una ventana para medir el panel de acciones.' }
    'Scout.Backend.Benchmarks'        = @{ Category = 'BuildOnly'; Reason = 'Benchmark, no es una suite: exige una ruta JSON de salida.' }
    'Scout.Hook.Checks'               = @{ Category = 'Manual'; Reason = 'Instala un gancho de teclado global real; ejecutar a mano con Scout cerrado.' }
    'Scout.Html.Checks'               = @{ Category = 'Desktop'; Reason = 'WPF + WebView2: muestra ventanas de vista previa.' }
    'Scout.Identity.Checks'           = @{ Category = 'Run'; Args = @('--require-rust'); Reason = 'Exige que la identidad pase por la DLL Rust compilada.' }
    'Scout.KeyBridge.Checks'          = @{ Category = 'Desktop'; Reason = 'Crea ventanas Win32 con nombres del canal de activación de Scout.' }
    'Scout.KeyBridge.LauncherFixture' = @{ Category = 'BuildOnly'; Reason = 'Fixture auxiliar, no es una suite.' }
    'Scout.Layout.Checks'             = @{ Category = 'Desktop'; Reason = 'WPF: abre ventanas para medir el diseño.' }
    'Scout.Material.Checks'           = @{ Category = 'Desktop'; Reason = 'WPF: abre ventanas con material de fondo.' }
    'Scout.Migration.Checks'          = @{ Category = 'BuildOnly'; Reason = 'Exige una copia de index.sqlite personal y un destino en .evaluation.' }
    'Scout.Multimodal.Checks'         = @{ Category = 'BuildOnly'; Reason = 'Exige fixtures multimedia y media-tools.json del runtime nativo.' }
    'Scout.Navigation.Checks'         = @{ Category = 'Desktop'; Reason = 'WPF. Hoy no compila en la base (stub desfasado frente a InternalPages.cs).' }
    'Scout.Pdf.Layout.Checks'         = @{ Category = 'Desktop'; Reason = 'WPF: renderiza la vista PDF en una ventana.' }
    'Scout.Pdf.Refresh.Checks'        = @{ Category = 'BuildOnly'; Reason = 'Exige --diagnose/--repair sobre datos de evaluación y modelo.' }
    'Scout.Preferences.Checks'        = @{ Category = 'Desktop'; Reason = 'WPF: abre Preferencias y escribe capturas en docs/qa-local-*.' }
    'Scout.Quality.Checks'            = @{ Category = 'BuildOnly'; Reason = 'Exige --evaluate con copia de datos personales y modelo.' }
    'Scout.Section1.Checks'           = @{ Category = 'BuildOnly'; Reason = 'Exige hardware/energía real, llama-server y GGUF en .evaluation.' }
    'Scout.Semantic.Checks'           = @{ Category = 'BuildOnly'; Reason = 'Exige un Python con el módulo semántico opcional (ML).' }
    'Scout.Setup.Ui.Checks'           = @{ Category = 'Desktop'; Reason = 'WPF: muestra el panel de instalación.' }
    'Scout.Startup.Checks'            = @{ Category = 'Manual'; Reason = 'Arranca la app WPF completa (perfil aislado); ejecutar a mano con Scout cerrado.' }
    'Scout.Theme.Checks'              = @{ Category = 'Desktop'; Reason = 'WPF: abre ventanas por tema y color.' }
    'Scout.Worker.Checks'             = @{ Category = 'Run'; Args = @('{python}'); Reason = 'Recibe la ruta de Python (fixture sin dependencias de ML).' }
}

function Write-Info([string]$Message) {
    Write-Host $Message
}

function Resolve-LogDirectory {
    if ($LogDirectory) {
        return [IO.Path]::GetFullPath($LogDirectory, (Get-Location).Path)
    }
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    return Join-Path $RepoRoot ".evaluation/checks/$stamp"
}

function Test-NameMatch([string]$Name) {
    $pattern = if ($Filter -match '[\*\?\[]') { $Filter } else { "*$Filter*" }
    return $Name -like $pattern
}

function Get-Suites {
    $folders = Get-ChildItem -LiteralPath (Join-Path $RepoRoot 'tests') -Directory | Sort-Object Name
    foreach ($folder in $folders) {
        $project = Join-Path $folder.FullName ($folder.Name + '.csproj')
        if (-not (Test-Path -LiteralPath $project)) {
            continue
        }
        $rule = $SuiteRules[$folder.Name]
        $category = if ($rule) { $rule.Category } else { 'Run' }
        $arguments = if ($rule -and $rule.ContainsKey('Args')) { [string[]]$rule.Args } else { [string[]]@() }
        $reason = if ($rule) { $rule.Reason } else { '' }
        [pscustomobject]@{
            Name      = $folder.Name
            Project   = $project
            Category  = $category
            Arguments = $arguments
            Reason    = $reason
        }
    }
}

function Get-SolutionExcludedProjects {
    # Proyectos con <Build Project="false" /> en Scout.slnx: se compilan aparte.
    [xml]$solution = Get-Content -LiteralPath $SolutionPath -Raw
    foreach ($node in $solution.SelectNodes('//Project[Build[@Project="false"]]')) {
        Join-Path $RepoRoot $node.Path
    }
}

function Invoke-LoggedProcess {
    param(
        [string]$FilePath,
        [string[]]$Arguments,
        [string]$LogPath,
        [int]$Timeout
    )
    $start = [Diagnostics.ProcessStartInfo]::new($FilePath)
    foreach ($argument in $Arguments) {
        $start.ArgumentList.Add($argument)
    }
    $start.WorkingDirectory = $RepoRoot
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
    $start.StandardErrorEncoding = [Text.UTF8Encoding]::new($false)
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $process = [Diagnostics.Process]::Start($start)
    # Lectura asíncrona de ambos flujos para que ninguno bloquee al hijo.
    $stdout = $process.StandardOutput.ReadToEndAsync()
    $stderr = $process.StandardError.ReadToEndAsync()
    $timedOut = -not $process.WaitForExit($Timeout * 1000)
    if ($timedOut) {
        # Solo el árbol que lanzó este corredor; nunca procesos ajenos.
        $process.Kill($true)
    }
    $process.WaitForExit()
    $clock.Stop()
    $output = $stdout.GetAwaiter().GetResult()
    $errors = $stderr.GetAwaiter().GetResult()
    $text = "# $FilePath $($Arguments -join ' ')`n# cwd: $RepoRoot`n" + $output
    if ($errors) {
        $text += "`n--- stderr ---`n" + $errors
    }
    if ($timedOut) {
        $text += "`n--- Tiempo agotado tras $Timeout s; proceso detenido. ---`n"
    }
    Set-Content -LiteralPath $LogPath -Value $text -Encoding utf8NoBOM
    return [pscustomobject]@{
        ExitCode = if ($timedOut) { -1 } else { $process.ExitCode }
        TimedOut = $timedOut
        Output   = $output
        Errors   = $errors
        Seconds  = $clock.Elapsed.TotalSeconds
    }
}

function Get-BuildSummary([string]$Text) {
    $warnings = 0
    $errors = 0
    if ($Text -match '(?m)^\s*(\d+) Warning\(s\)') {
        $warnings = [int]$Matches[1]
    }
    if ($Text -match '(?m)^\s*(\d+) Error\(s\)') {
        $errors = [int]$Matches[1]
    }
    # MSBuild escribe «Proyecto -> salida» solo para los proyectos que compilan.
    $built = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($line in $Text -split "`r?`n") {
        if ($line -match '^\s*([\w\.]+) -> ') {
            $null = $built.Add($Matches[1])
        }
    }
    return [pscustomobject]@{ Warnings = $warnings; Errors = $errors; Built = $built }
}

function Invoke-Build([string]$Target, [string]$LogName) {
    $arguments = @('build', $Target, '-c', $Configuration, '-nologo', '-tl:off', '-clp:ForceNoAlign')
    $result = Invoke-LoggedProcess -FilePath 'dotnet' -Arguments $arguments -LogPath (Join-Path $script:Logs $LogName) -Timeout 3600
    $summary = Get-BuildSummary ($result.Output + "`n" + $result.Errors)
    return [pscustomobject]@{
        Succeeded = ($result.ExitCode -eq 0)
        Seconds   = $result.Seconds
        Warnings  = $summary.Warnings
        Errors    = $summary.Errors
        Built     = $summary.Built
        Log       = $LogName
    }
}

function Find-SuiteExecutable($Suite) {
    $bin = Join-Path (Split-Path $Suite.Project) "bin/$Configuration"
    if (-not (Test-Path -LiteralPath $bin)) {
        return $null
    }
    $candidates = Get-ChildItem -LiteralPath $bin -Directory | ForEach-Object { Join-Path $_.FullName ($Suite.Name + '.dll') } | Where-Object { Test-Path -LiteralPath $_ }
    $dll = $candidates | Sort-Object { (Get-Item -LiteralPath $_).LastWriteTimeUtc } -Descending | Select-Object -First 1
    if (-not $dll) {
        return $null
    }
    # El apphost conserva Environment.ProcessPath; algunas suites se relanzan a sí mismas.
    $exe = [IO.Path]::ChangeExtension($dll, '.exe')
    if (Test-Path -LiteralPath $exe) {
        return [pscustomobject]@{ FilePath = $exe; Prefix = [string[]]@() }
    }
    return [pscustomobject]@{ FilePath = 'dotnet'; Prefix = [string[]]@($dll) }
}

function Get-PythonPath {
    if ($null -ne $script:PythonPath) {
        return $script:PythonPath
    }
    $script:PythonPath = ''
    foreach ($candidate in @('python', 'py')) {
        $command = Get-Command $candidate -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
        if (-not $command) {
            continue
        }
        $resolved = & $command.Source -c 'import sys; print(sys.executable)' 2>$null
        if ($LASTEXITCODE -eq 0 -and $resolved) {
            $script:PythonPath = ([string]$resolved).Trim()
            break
        }
    }
    return $script:PythonPath
}

function New-Result($Name, $Kind, $Status, $Passes, $Seconds, $Detail, $Log) {
    [pscustomobject]@{
        Suite    = $Name
        Tipo     = $Kind
        Estado   = $Status
        PASS     = $Passes
        Segundos = [math]::Round($Seconds, 1)
        Detalle  = $Detail
        Log      = $Log
    }
}

function Get-ShortLine([string]$Text, [string]$Prefer) {
    $lines = @($Text -split "`r?`n" | Where-Object { $_.Trim() })
    if ($lines.Count -eq 0) {
        return ''
    }
    $line = $lines[-1]
    if ($Prefer) {
        $preferred = @($lines | Where-Object { $_ -match $Prefer })
        if ($preferred.Count -gt 0) {
            $line = $preferred[0]
        }
    }
    $line = $line.Trim()
    if ($line.Length -gt 160) {
        $line = $line.Substring(0, 160) + '...'
    }
    return $line
}

function Invoke-Suite($Suite) {
    $logName = $Suite.Name + '.log'
    $executable = Find-SuiteExecutable $Suite
    if (-not $executable) {
        return New-Result $Suite.Name $Suite.Category 'NO COMPILA' 0 0 'No se encontró el binario compilado.' ''
    }
    $arguments = [Collections.Generic.List[string]]::new()
    $arguments.AddRange($executable.Prefix)
    foreach ($argument in $Suite.Arguments) {
        if ($argument -eq '{python}') {
            $python = Get-PythonPath
            if (-not $python) {
                return New-Result $Suite.Name $Suite.Category 'OMITIDA' 0 0 'Python no disponible en PATH.' ''
            }
            $argument = $python
        }
        $arguments.Add($argument)
    }
    $run = Invoke-LoggedProcess -FilePath $executable.FilePath -Arguments $arguments.ToArray() -LogPath (Join-Path $script:Logs $logName) -Timeout $TimeoutSeconds
    $passes = ([regex]::Matches($run.Output, '(?m)^PASS ')).Count
    if ($run.TimedOut) {
        return New-Result $Suite.Name $Suite.Category 'TIEMPO' $passes $run.Seconds "Superó $TimeoutSeconds s." $logName
    }
    if ($run.ExitCode -ne 0) {
        $detail = Get-ShortLine ($run.Output + "`n" + $run.Errors) 'Exception'
        return New-Result $Suite.Name $Suite.Category 'FALLO' $passes $run.Seconds "Código $($run.ExitCode): $detail" $logName
    }
    return New-Result $Suite.Name $Suite.Category 'OK' $passes $run.Seconds (Get-ShortLine $run.Output) $logName
}

function Invoke-PythonTest([IO.FileInfo]$File) {
    $python = Get-PythonPath
    $name = 'python:' + $File.BaseName
    if (-not $python) {
        return New-Result $name 'Python' 'OMITIDA' 0 0 'Python no disponible en PATH.' ''
    }
    $logName = 'python-' + $File.BaseName + '.log'
    $arguments = @('-m', 'unittest', 'discover', '-s', 'tests', '-p', $File.Name, '-v')
    $run = Invoke-LoggedProcess -FilePath $python -Arguments $arguments -LogPath (Join-Path $script:Logs $logName) -Timeout $TimeoutSeconds
    # unittest -v escribe en stderr una línea «... ok» por prueba superada.
    $passes = ([regex]::Matches($run.Errors, '(?m)\.\.\. ok\s*$')).Count
    $status = 'FALLO'
    if ($run.TimedOut) {
        $status = 'TIEMPO'
    }
    elseif ($run.ExitCode -eq 0) {
        $status = 'OK'
    }
    return New-Result $name 'Python' $status $passes $run.Seconds (Get-ShortLine $run.Errors) $logName
}

function Write-Summary($Results, $Build, [TimeSpan]$Elapsed) {
    Write-Info ''
    Write-Info 'Resumen'
    Write-Info '-------'
    $Results | Format-Table Suite, Tipo, Estado, PASS, Segundos, Detalle -AutoSize -Wrap | Out-String -Width 220 | Write-Host
    $groups = $Results | Group-Object Estado | Sort-Object Name | ForEach-Object { "$($_.Name): $($_.Count)" }
    Write-Info ('Totales: ' + ($groups -join ', '))
    if ($Build) {
        Write-Info ("Compilación: {0} aviso(s), {1} error(es), {2:N1} s (log: {3})" -f $Build.Warnings, $Build.Errors, $Build.Seconds, $Build.Log)
    }
    Write-Info ("Tiempo total: {0:hh\:mm\:ss}" -f $Elapsed)
    Write-Info "Logs: $script:Logs"
}

function Save-Summary($Results, $Build, [TimeSpan]$Elapsed) {
    $buildReport = $null
    if ($Build) {
        $buildReport = [ordered]@{ Succeeded = $Build.Succeeded; Warnings = $Build.Warnings; Errors = $Build.Errors; Seconds = [math]::Round($Build.Seconds, 1) }
    }
    $report = [ordered]@{
        CapturedAt     = (Get-Date).ToString('o')
        Configuration  = $Configuration
        Filter         = $Filter
        IncludeDesktop = [bool]$IncludeDesktop
        IncludePython  = [bool]$IncludePython
        BuildOnly      = [bool]$BuildOnly
        Dotnet         = (& dotnet --version)
        Build          = $buildReport
        ElapsedSeconds = [math]::Round($Elapsed.TotalSeconds, 1)
        Results        = $Results
    }
    $report | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $script:Logs 'summary.json') -Encoding utf8NoBOM
}

function Enter-RunnerLock {
    # Impide dos corredores (y por tanto dos compilaciones) sobre el mismo árbol.
    $folder = Join-Path $RepoRoot '.evaluation/checks'
    New-Item -ItemType Directory -Force -Path $folder | Out-Null
    $path = Join-Path $folder '.runner.lock'
    try {
        return [IO.File]::Open($path, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    }
    catch {
        throw "Ya hay otro Run-ScoutChecks en curso sobre este repositorio ($path)."
    }
}

function Test-AnyFailure($Results) {
    return @($Results | Where-Object { $_.Estado -in $FailureStates }).Count -gt 0
}

function Get-SkipReason($Suite) {
    switch ($Suite.Category) {
        'BuildOnly' { return $Suite.Reason }
        'Manual' { return $Suite.Reason }
        'Desktop' {
            if (-not $IncludeDesktop) {
                return 'Usa -IncludeDesktop. ' + $Suite.Reason
            }
        }
    }
    return $null
}

function Invoke-Main {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $script:Logs = Resolve-LogDirectory
    New-Item -ItemType Directory -Force -Path $script:Logs | Out-Null
    $suites = @(Get-Suites | Where-Object { Test-NameMatch $_.Name })
    $excluded = @(Get-SolutionExcludedProjects | ForEach-Object { [IO.Path]::GetFileNameWithoutExtension($_) })
    $results = [Collections.Generic.List[object]]::new()
    $build = $null
    $built = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)

    Write-Info "Scout: $($suites.Count) suite(s) seleccionadas, configuración $Configuration."
    Write-Info "Logs: $script:Logs"

    if (-not $NoBuild) {
        Write-Info 'Compilando Scout.slnx (una sola vez para todas las suites)...'
        $build = Invoke-Build $SolutionPath 'build.log'
        $built.UnionWith($build.Built)
        $status = if ($build.Succeeded) { 'OK' } else { 'FALLO' }
        $results.Add((New-Result 'Scout.slnx' 'Compilación' $status 0 $build.Seconds "$($build.Built.Count) proyectos; $($build.Warnings) aviso(s), $($build.Errors) error(es)" 'build.log'))
        Write-Info ("  {0}: {1} proyecto(s), {2} aviso(s), {3} error(es), {4:N1} s" -f $status, $build.Built.Count, $build.Warnings, $build.Errors, $build.Seconds)
        foreach ($name in $excluded) {
            if (-not ($suites | Where-Object Name -eq $name)) {
                continue
            }
            Write-Info "Compilando aparte $name (excluido de la compilación de la solución)..."
            $single = Invoke-Build (Join-Path $RepoRoot "tests/$name/$name.csproj") "build-$name.log"
            $built.UnionWith($single.Built)
        }
    }

    foreach ($suite in $suites) {
        $buildLog = if ($suite.Name -in $excluded) { "build-$($suite.Name).log" } else { 'build.log' }
        if (-not ($NoBuild -or $built.Contains($suite.Name))) {
            $results.Add((New-Result $suite.Name $suite.Category 'NO COMPILA' 0 0 'Errores de compilación: ver log.' $buildLog))
            Write-Info "  NO COMPILA $($suite.Name)"
            continue
        }
        if ($BuildOnly) {
            $results.Add((New-Result $suite.Name $suite.Category 'COMPILADA' 0 0 $suite.Reason $buildLog))
            continue
        }
        $skipReason = Get-SkipReason $suite
        if ($skipReason) {
            $results.Add((New-Result $suite.Name $suite.Category 'OMITIDA' 0 0 $skipReason ''))
            continue
        }
        if ($StopOnFirstFailure -and (Test-AnyFailure $results)) {
            $results.Add((New-Result $suite.Name $suite.Category 'OMITIDA' 0 0 'Detenido por -StopOnFirstFailure.' ''))
            continue
        }
        $result = Invoke-Suite $suite
        $results.Add($result)
        Write-Info ("  {0,-10} {1} ({2} PASS, {3:N1} s)" -f $result.Estado, $suite.Name, $result.PASS, $result.Segundos)
    }

    if ($IncludePython -and -not $BuildOnly) {
        $files = Get-ChildItem -LiteralPath (Join-Path $RepoRoot 'tests') -Filter 'test_*.py' | Sort-Object Name
        foreach ($file in $files) {
            if (-not ((Test-NameMatch $file.BaseName) -or (Test-NameMatch ('python:' + $file.BaseName)))) {
                continue
            }
            if ($StopOnFirstFailure -and (Test-AnyFailure $results)) {
                $results.Add((New-Result ('python:' + $file.BaseName) 'Python' 'OMITIDA' 0 0 'Detenido por -StopOnFirstFailure.' ''))
                continue
            }
            $result = Invoke-PythonTest $file
            $results.Add($result)
            Write-Info ("  {0,-10} {1} ({2} ok, {3:N1} s)" -f $result.Estado, $result.Suite, $result.PASS, $result.Segundos)
        }
    }

    $clock.Stop()
    Write-Summary $results $build $clock.Elapsed
    Save-Summary $results $build $clock.Elapsed
    $failed = @($results | Where-Object { $_.Estado -in $FailureStates })
    if ($failed.Count -gt 0) {
        Write-Info "Resultado: $($failed.Count) elemento(s) con fallo."
        return 1
    }
    Write-Info 'Resultado: todo lo ejecutado ha pasado.'
    return 0
}

function Set-ConsoleEncoding([Text.Encoding]$Encoding) {
    # Sin consola (host redirigido) no hay página de códigos que cambiar.
    try {
        [Console]::OutputEncoding = $Encoding
    }
    catch {
        Write-Verbose 'Consola sin página de códigos configurable.'
    }
}

$previousEncoding = [Console]::OutputEncoding
$lock = $null
$exitCode = 1
try {
    # Los hijos heredan la página de códigos de la consola: UTF-8 conserva los
    # diagnósticos en español en los logs.
    Set-ConsoleEncoding ([Text.UTF8Encoding]::new($false))
    $lock = Enter-RunnerLock
    $exitCode = Invoke-Main
}
finally {
    if ($lock) {
        $lock.Dispose()
    }
    Set-ConsoleEncoding $previousEncoding
}
exit $exitCode
