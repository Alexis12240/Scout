$ErrorActionPreference = 'Stop'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'COMPROBAR_REQUISITOS.ps1')
$temp = Join-Path ([IO.Path]::GetTempPath()) ('ScoutPrerequisites-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $temp | Out-Null
$script:checks = 0
function Assert([bool]$Condition,[string]$Message) {
    if (-not $Condition) { throw $Message }
    $script:checks++; Write-Output ('PASS ' + $Message)
}
function Write-HostFixture([string]$Directory,[int]$Machine) {
    New-Item -ItemType Directory $Directory | Out-Null
    $bytes = New-Object byte[] 160
    [BitConverter]::GetBytes([uint16]0x5A4D).CopyTo($bytes,0)
    [BitConverter]::GetBytes([uint32]128).CopyTo($bytes,60)
    [BitConverter]::GetBytes([uint32]0x4550).CopyTo($bytes,128)
    [BitConverter]::GetBytes([uint16]$Machine).CopyTo($bytes,132)
    [IO.File]::WriteAllBytes((Join-Path $Directory 'dotnet.exe'),$bytes)
}
try {
    Assert (Test-ScoutRuntimeList @('Microsoft.WindowsDesktop.App 10.0.13 [C:\Program Files\dotnet\shared\Microsoft.WindowsDesktop.App]')) 'Desktop Runtime10 stable accepted'
    Assert (-not (Test-ScoutRuntimeList @('Microsoft.NETCore.App 10.0.13 [C:\dotnet]'))) 'Core runtime alone is insufficient for WPF'
    Assert (-not (Test-ScoutRuntimeList @('Microsoft.WindowsDesktop.App 9.0.13 [C:\dotnet]'))) 'Wrong major runtime rejected'
    Assert (-not (Test-ScoutRuntimeList @('Microsoft.WindowsDesktop.App 10.0.0-preview.1 [C:\dotnet]'))) 'Preview does not satisfy stable app runtime'
    $x64 = Join-Path $temp 'native'; $x86 = Join-Path $temp 'x86'
    Write-HostFixture $x64 0x8664; Write-HostFixture $x86 0x14C
    Assert (Test-ScoutX64Host (Join-Path $x64 'dotnet.exe')) 'AMD64 host identified from actual PE header'
    Assert (-not (Test-ScoutX64Host (Join-Path $x86 'dotnet.exe'))) 'x86 host rejected even with desktop runtime listed'
    Assert (-not (Test-ScoutX64Host (Join-Path $temp 'missing.exe'))) 'Missing host rejected'
    $savedRuntimeFunction = ${function:Get-ScoutRuntimeLines}
    function Get-ScoutRuntimeLines { param([string]$HostPath) return @('Microsoft.WindowsDesktop.App 10.0.13 [C:\dotnet]') }
    Assert (Test-ScoutDesktopRuntime -RootCandidates @($x86,$x64)) 'Candidate scan skips x86 and finds native x64'
    Assert (-not (Test-ScoutDesktopRuntime -RootCandidates @($x86))) 'x86-only install is not accepted as x64'
    ${function:Get-ScoutRuntimeLines} = $savedRuntimeFunction
    Confirm-ScoutRequirement -Check { $true } -InstallerExitCode -1978335189 -Name 'fixture'
    Assert $true 'Installed requirement accepted after nonzero no-upgrade result'
    foreach ($code in @(0,1,-1978335189)) {
        $rejected = $false
        try { Confirm-ScoutRequirement -Check { $false } -InstallerExitCode $code -Name 'fixture' } catch { $rejected = $true }
        Assert $rejected ('Missing requirement rejected after installer exit ' + $code)
    }
    $oldNative=$env:ProgramW6432; $oldProgram=$env:ProgramFiles; $oldRoot=$env:DOTNET_ROOT_X64
    try {
        $env:ProgramW6432=Join-Path $temp 'Program Files';$env:ProgramFiles=Join-Path $temp 'Program Files (x86)';$env:DOTNET_ROOT_X64=$null
        $roots=@(Get-ScoutDotNetRoots)
        Assert ($roots -contains (Join-Path $env:ProgramW6432 'dotnet')) 'Native ProgramW6432 searched even from an x86 parent environment'
    } finally {$env:ProgramW6432=$oldNative;$env:ProgramFiles=$oldProgram;$env:DOTNET_ROOT_X64=$oldRoot}
    Write-Output ($script:checks.ToString() + ' prerequisite checks passed. Native Windows integration pending.')
} finally { Remove-Item -LiteralPath $temp -Recurse -Force }
