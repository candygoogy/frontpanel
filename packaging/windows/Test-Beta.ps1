#Requires -Version 5.1
<#
.SYNOPSIS
Check a trusted, extracted Frontpanel beta kit on a disposable Windows x64 machine.
.DESCRIPTION
Run with 64-bit Windows PowerShell. Verifies both Studio packages and the sample
export, then checks startup, bundled runtime and shutdown using a temporary profile.
-TestInstaller checks fresh installation, payload parity and removal without shortcuts.
-TestUpgrade adds a second cycle with the older installer and sample design in the kit.
Only use trusted kits on disposable accounts. Checksums detect damaged copies.
#>
[CmdletBinding()]
param([switch]$TestInstaller, [switch]$TestUpgrade)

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

function Invoke-TestSetup([string]$File, [string]$Options, [int]$ExpectedExit = 0) {
    $arguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART $Options"
    $process = Start-Process -FilePath $File -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
    if ($process.ExitCode -ne $ExpectedExit) { throw "Expected setup exit $ExpectedExit, got $($process.ExitCode) for $File." }
}

$registration = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\FrontpanelStudio_is1'

function Assert-Installation([string]$Folder, [string]$Setup) {
    $installed = Get-ItemProperty -LiteralPath $registration
    $expected = (Get-Item -LiteralPath $Setup).VersionInfo.FileVersion.Trim()
    $launcher = Join-Path $Folder 'Frontpanel Studio.exe'
    if ($installed.InstallLocation.TrimEnd('\') -ne $Folder -or
        $installed.UninstallString.Trim('"') -ne (Join-Path $Folder 'unins000.exe') -or
        "$($installed.DisplayVersion).0" -ne $expected -or
        (Get-Item -LiteralPath $launcher).VersionInfo.FileVersion.Trim() -ne $expected) {
        throw "Unexpected registration or launcher for Studio $expected."
    }
    Write-Output "PASS  Registered Studio $expected in the test folder."
}

function Test-InstalledPayload([string]$Folder, [string]$Portable) {
    $files = @(Get-ChildItem -LiteralPath $Portable -File -Recurse -Force)
    foreach ($file in $files) {
        $path = Join-Path $Folder $file.FullName.Substring($Portable.Length + 1)
        if ((Get-FileHash -LiteralPath $file.FullName).Hash -ne (Get-FileHash -LiteralPath $path).Hash) {
            throw "Installed file differs from the portable build: $path"
        }
    }
    Write-Output "PASS  All $($files.Count) portable files match the installed payload."
}

function Test-OccupiedFolder([string]$Setup, [string]$Folder, [string]$Portable) {
    # These filenames alone are not proof that this is a registered installation.
    [void][IO.Directory]::CreateDirectory($Folder)
    Copy-Item -LiteralPath (Join-Path $Portable 'Frontpanel Studio.exe') -Destination $Folder
    $markers = 'Frontpanel.Desktop.dll','unins000.dat','unins000.exe'
    foreach ($marker in $markers) { [IO.File]::WriteAllText((Join-Path $Folder $marker), 'keep') }
    # Inno Setup exit 7 means the Preparing to Install check rejected the target.
    Invoke-TestSetup $Setup ('/SP- /NOICONS /NOCLOSEAPPLICATIONS /DIR="' + $Folder + '"') -ExpectedExit 7
    foreach ($marker in $markers) {
        if ([IO.File]::ReadAllText((Join-Path $Folder $marker)) -ne 'keep') { throw "Setup changed $marker." }
    }
    if (Test-Path -LiteralPath $registration) { throw 'Unexpected installation in occupied folder.' }
    Write-Output 'PASS  Rejected a nonempty folder with lookalike files.'
}

function Test-Installation([string]$Setup, [string]$Folder, [string]$Portable, [string]$PreviousSetup) {
    if (Test-Path -LiteralPath $registration) { throw 'Studio is already installed. Use a fresh test account.' }
    $options = '/SP- /NOICONS /NOCLOSEAPPLICATIONS /DIR="' + $Folder + '"'
    $first = if ($PreviousSetup) { $PreviousSetup } else { $Setup }
    Invoke-TestSetup $first $options
    Assert-Installation $Folder $first
    try {
        if ($PreviousSetup) {
            $design = Join-Path $Folder 'video-compressor.frontpanel.json'
            Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'video-compressor.frontpanel.json') -Destination $design
            $recent = Join-Path $env:FRONTPANEL_DATA_HOME 'recent.json'
            [void][IO.Directory]::CreateDirectory($env:FRONTPANEL_DATA_HOME)
            [IO.File]::WriteAllText($recent, (ConvertTo-Json -InputObject @($design)))
            $before = Get-FileHash -LiteralPath $design,$recent
            Test-BundledRuntime $Folder 'Frontpanel Studio'
            Invoke-TestSetup $Setup $options
            Assert-Installation $Folder $Setup
            Invoke-TestSetup $PreviousSetup $options -ExpectedExit 7
            Assert-Installation $Folder $Setup
            Write-Output 'PASS  In-place upgrade and downgrade refusal.'
        }
        Test-InstalledPayload $Folder $Portable
        Test-BundledRuntime $Folder 'Frontpanel Studio'
    }
    finally {
        if ((Get-ItemProperty -LiteralPath $registration).InstallLocation.TrimEnd('\') -ne $Folder) {
            throw 'Unexpected installation path. Check the test account before removal.'
        }
        Invoke-TestSetup (Join-Path $Folder 'unins000.exe') ''
    }
    if (Test-Path -LiteralPath $registration) { throw 'Studio registration remains after uninstall.' }
    foreach ($file in Get-ChildItem -LiteralPath $Portable -File -Recurse -Force) {
        $path = Join-Path $Folder $file.FullName.Substring($Portable.Length + 1)
        if (Test-Path -LiteralPath $path) { throw "Installed file remains after uninstall: $path" }
    }
    if ($PreviousSetup) {
        foreach ($file in $before) {
            if ((Get-FileHash -LiteralPath $file.Path).Hash -ne $file.Hash) { throw "Changed user file: $($file.Path)" }
        }
        Write-Output 'PASS  The design and recent list survived upgrade and uninstall unchanged.'
    }
    Write-Output 'PASS  Per-user install and removal.'
}

$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'SHA256SUMS.txt')
$archives = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter 'Frontpanel-Studio-*-win-x64-portable.zip')
if ($archives.Count -ne 1) { throw 'Expected one portable Studio ZIP.' }
$studio = $archives[0].Name
$setup = $studio.Replace('-portable.zip', '-setup.exe')
$files = @($studio, $setup, 'Video Compressor.zip')
if ($TestUpgrade) {
    $older = @(Get-ChildItem -LiteralPath $PSScriptRoot -File -Filter 'Frontpanel-Studio-*-win-x64-setup.exe' |
        Where-Object Name -NE $setup)
    if ($older.Count -ne 1) { throw 'Expected one previous Studio installer for upgrade testing.' }
    $files += $older[0].Name, 'video-compressor.frontpanel.json'
}
foreach ($name in $files) {
    $hash = (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot $name) -Algorithm SHA256).Hash
    if ($manifest -notcontains "$hash  $name") { throw "Checksum mismatch for $name." }
}
if ($TestUpgrade) {
    $current = (Get-Item -LiteralPath (Join-Path $PSScriptRoot $setup)).VersionInfo
    $previousInfo = $older[0].VersionInfo
    if ($previousInfo.ProductName.Trim() -ne 'Frontpanel Studio' -or
        [version]$previousInfo.FileVersion -ge [version]$current.FileVersion) { throw 'Expected an older Studio version.' }
}
Write-Output "PASS  $($files.Count) checksums verified for $studio and its companion files."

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
    if ($TestInstaller -or $TestUpgrade) {
        if (Test-Path -LiteralPath $registration) { throw 'Studio is already installed. Use a fresh test account.' }
        $installer = Join-Path $PSScriptRoot $setup
        Test-OccupiedFolder -Setup $installer -Folder (Join-Path $work 'Occupied') -Portable $portable
        Test-Installation -Setup $installer -Folder (Join-Path $work 'Installed') -Portable $portable
        if ($TestUpgrade) {
            Test-Installation -Setup $installer -Folder (Join-Path $work 'Upgraded') -Portable $portable -PreviousSetup $older[0].FullName
        }
    }
}
finally {
    foreach ($name in $previous.Keys) { [Environment]::SetEnvironmentVariable($name, $previous[$name]) }
    # Keep a failed installation intact so its uninstaller remains usable.
    $pending = @('Installed\unins000.exe', 'Upgraded\unins000.exe') | ForEach-Object { Join-Path $work $_ }
    for ($i = 0; $i -lt 30; $i++) {
        if ((Test-Path -LiteralPath $pending) -notcontains $true) { break }
        Start-Sleep -Milliseconds 100
    }
    $location = Get-ItemPropertyValue -LiteralPath $registration -Name InstallLocation -ErrorAction SilentlyContinue
    if ((Test-Path -LiteralPath $pending) -contains $true -or ($location -and $location.StartsWith($work, [StringComparison]::OrdinalIgnoreCase))) {
        Write-Warning "Uninstall did not finish. Preserved the test directory at $work."
    } elseif ([IO.Path]::GetDirectoryName($work) -eq $root.TrimEnd('\')) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
