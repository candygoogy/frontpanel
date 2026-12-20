#Requires -Version 5.1
<#
.SYNOPSIS
Check a trusted, extracted Frontpanel beta kit on a disposable Windows x64 machine.
.DESCRIPTION
Run with 64-bit Windows PowerShell. Verifies both Studio packages and the sample
export, then checks startup, bundled runtime and shutdown using a temporary profile.
-TestInstaller also installs and uninstalls Studio without creating shortcuts.
#>
[CmdletBinding()]
param([switch]$TestInstaller)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne 'Win32NT' -or ![Environment]::Is64BitProcess) { throw 'Use 64-bit Windows PowerShell.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem

# Some renderers create additional top-level windows before the main one.
if (!('FrontpanelWindow' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class FrontpanelWindow {
    private delegate bool Visit(IntPtr hwnd, IntPtr context);
    [DllImport("user32.dll")] private static extern bool EnumWindows(Visit callback, IntPtr context);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int length);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hwnd, uint message, IntPtr w, IntPtr l);

    public static bool Check(uint processId, string expected, bool close) {
        bool found = false;
        EnumWindows(delegate(IntPtr window, IntPtr context) {
            uint owner;
            GetWindowThreadProcessId(window, out owner);
            if (owner != processId || !IsWindowVisible(window)) return true;
            var text = new StringBuilder(160);
            GetWindowText(window, text, text.Capacity);
            if (text.ToString() != expected) return true;
            found = !close || PostMessageW(window, 0x0010, IntPtr.Zero, IntPtr.Zero);
            return false;
        }, IntPtr.Zero);
        return found;
    }
}
'@
}

function Test-BundledRuntime([string]$Folder, [string]$Title) {
    $launch = [Diagnostics.ProcessStartInfo]::new((Join-Path $Folder "$Title.exe"))
    $launch.WorkingDirectory = $Folder
    $launch.UseShellExecute = $false
    $launch.CreateNoWindow = $true
    $app = [Diagnostics.Process]::Start($launch)
    try {
        $clock = [Diagnostics.Stopwatch]::StartNew()
        do {
            Start-Sleep -Milliseconds 100
            $app.Refresh()
            if ($app.HasExited -or $clock.Elapsed.TotalSeconds -gt 30) { throw "$Title did not open." }
        } until ([FrontpanelWindow]::Check($app.Id, $Title, $false))
        $runtime = $app.Modules | Where-Object ModuleName -EQ 'coreclr.dll'
        if ($runtime.FileName -ne (Join-Path $Folder 'coreclr.dll')) { throw "$Title loaded an external runtime." }
        if (![FrontpanelWindow]::Check($app.Id, $Title, $true) -or !$app.WaitForExit(15000) -or $app.ExitCode -ne 0) {
            throw "$Title did not close normally."
        }
        Write-Output "PASS  $Title opened, used its bundled runtime and closed."
    }
    finally {
        if (!$app.HasExited) { $app.Kill(); $app.WaitForExit() }
        $app.Dispose()
    }
}

function Invoke-TestSetup([string]$File, [string]$Options) {
    $arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART $Options"
    $process = Start-Process -FilePath $File -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode -ne 0) { throw "Setup failed with exit code $($process.ExitCode)." }
}

function Test-Installation([string]$Setup, [string]$Folder) {
    $key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\FrontpanelStudio_is1'
    if (Test-Path -LiteralPath $key) { throw 'Studio is already installed. Use a fresh test account.' }
    Invoke-TestSetup $Setup ('/SP- /NOICONS /NOCLOSEAPPLICATIONS /DIR="' + $Folder + '"')
    if ((Get-ItemProperty -LiteralPath $key).InstallLocation.TrimEnd('\') -ne $Folder) {
        throw 'Unexpected installation directory. Check the test account.'
    }
    try { Test-BundledRuntime $Folder 'Frontpanel Studio' }
    finally { Invoke-TestSetup (Join-Path $Folder 'unins000.exe') '' }
    if ((Test-Path -LiteralPath $key) -or (Test-Path -LiteralPath (Join-Path $Folder 'Frontpanel Studio.exe'))) {
        throw 'Studio was not fully uninstalled.'
    }
    Write-Output 'PASS  Per-user install and removal.'
}

$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'SHA256SUMS.txt')
$archives = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter 'Frontpanel-Studio-*-win-x64-portable.zip')
if ($archives.Count -ne 1) { throw 'Expected one portable Studio ZIP.' }
$studio = $archives[0].Name
$setup = $studio.Replace('-portable.zip', '-setup.exe')
foreach ($name in $studio, $setup, 'Video Compressor.zip') {
    $hash = (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot $name) -Algorithm SHA256).Hash
    if ($manifest -notcontains "$hash  $name") { throw "Checksum mismatch for $name." }
}
Write-Output "PASS  Three checksums verified for $studio and its companion files."

$root = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$work = Join-Path $root ("Frontpanel test " + [guid]::NewGuid().ToString('N'))
$previous = @{}
[void][IO.Directory]::CreateDirectory($work)
try {
    foreach ($name in 'FRONTPANEL_DATA_HOME','DOTNET_ROOT','DOTNET_ROOT_X64','PATH') {
        $previous[$name] = [Environment]::GetEnvironmentVariable($name)
    }
    $env:FRONTPANEL_DATA_HOME = Join-Path $work 'Profile'
    $env:DOTNET_ROOT = $env:DOTNET_ROOT_X64 = Join-Path $work 'No SDK'
    $env:PATH = [Environment]::SystemDirectory
    $portable = Join-Path $work 'Portable'
    $example = Join-Path $work 'Example'
    [IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $PSScriptRoot $studio), $portable)
    [IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $PSScriptRoot 'Video Compressor.zip'), $example)
    Test-BundledRuntime $portable 'Frontpanel Studio'
    Test-BundledRuntime $example 'Video Compressor'
    if ($TestInstaller) { Test-Installation (Join-Path $PSScriptRoot $setup) (Join-Path $work 'Installed') }
}
finally {
    foreach ($name in $previous.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name]) }
    # Keep a failed installation intact so its uninstaller remains usable.
    $uninstaller = Join-Path $work 'Installed\unins000.exe'
    for ($i = 0; $i -lt 30 -and (Test-Path -LiteralPath $uninstaller); $i++) {
        Start-Sleep -Milliseconds 100
    }
    if (Test-Path -LiteralPath $uninstaller) {
        Write-Warning "Uninstall did not finish. Preserved the test directory at $work."
    } elseif ([IO.Path]::GetDirectoryName($work) -eq $root.TrimEnd('\')) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
