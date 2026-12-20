#Requires -Version 5.1
<#
.SYNOPSIS
Check a trusted, extracted Frontpanel beta kit on a disposable Windows x64 machine.
.DESCRIPTION
Run with 64-bit Windows PowerShell. Verifies both Studio packages and the sample
export, then checks startup, bundled runtime and shutdown using a temporary profile.
-TestInstaller checks fresh installation, payload parity and removal without shortcuts.
-TestUpgrade adds a second cycle with the older installer and sample design in the kit.
-TestDesktop exercises native Save, Open and folder selection with Windows PowerShell 5.1.
With -TestInstaller or -TestUpgrade it also tests the fresh install's Start menu shortcut.
Use a disposable interactive desktop. Dialogs can update Windows shell history.
Only use trusted kits on disposable accounts. Checksums detect damaged copies.
#>
[CmdletBinding()]
param([switch]$TestInstaller, [switch]$TestUpgrade, [switch]$TestDesktop)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne 'Win32NT' -or ![Environment]::Is64BitProcess) { throw 'Use 64-bit Windows PowerShell.' }
if ($TestDesktop -and $PSVersionTable.PSEdition -ne 'Desktop') { throw 'Use Windows PowerShell 5.1 for -TestDesktop.' }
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

    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr hwnd, uint message, IntPtr w, string value, uint flags, uint ms, out IntPtr result);

    public static bool Choose(uint processId, IntPtr dialog, IntPtr entry, string path) {
        uint owner;
        IntPtr result;
        GetWindowThreadProcessId(dialog, out owner);
        if (owner != processId) return false;
        GetWindowThreadProcessId(entry, out owner);
        // Set the file name, then submit IDOK to this dialog only.
        return owner == processId && SendMessageTimeoutW(entry, 0x000C, IntPtr.Zero, path, 2, 3000, out result) != IntPtr.Zero
            && result != IntPtr.Zero && Confirm(processId, dialog);
    }

    public static bool Confirm(uint processId, IntPtr dialog) {
        uint owner;
        GetWindowThreadProcessId(dialog, out owner);
        return owner == processId && PostMessageW(dialog, 0x0111, new IntPtr(1), IntPtr.Zero);
    }

    public static bool Check(uint processId, string expected, bool close) {
        return Find(processId, expected, close) != IntPtr.Zero;
    }

    public static IntPtr Find(uint processId, string expected, bool close) {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr window, IntPtr context) {
            uint owner;
            GetWindowThreadProcessId(window, out owner);
            if (owner != processId || !IsWindowVisible(window)) return true;
            var text = new StringBuilder(160);
            GetWindowText(window, text, text.Capacity);
            if (text.ToString() != expected) return true;
            if (!close || PostMessageW(window, 0x0010, IntPtr.Zero, IntPtr.Zero)) found = window;
            return false;
        }, IntPtr.Zero);
        return found;
    }
}
'@
}

function Wait-StudioWindow([int]$ProcessId, [string]$Title) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Milliseconds 100
        $handle = [FrontpanelWindow]::Find($ProcessId, $Title, $false)
        if ($clock.Elapsed.TotalSeconds -gt 20) { throw "Window did not appear: $Title" }
    } until ($handle -ne [IntPtr]::Zero)
    [Windows.Automation.AutomationElement]::FromHandle($handle)
}

function Wait-StudioControl($Window, [string]$Id) {
    $property = [Windows.Automation.AutomationElement]::AutomationIdProperty
    if ($Id -eq 'PickerPath') {
        # The Windows shell exposes different edit IDs for Save, Open and folder selection.
        $ids = [Windows.Automation.OrCondition]::new(
            [Windows.Automation.PropertyCondition]::new($property, '1001'),
            [Windows.Automation.PropertyCondition]::new($property, '1148'),
            [Windows.Automation.PropertyCondition]::new($property, '1152'))
        $edit = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::ClassNameProperty, 'Edit')
        $condition = [Windows.Automation.AndCondition]::new($ids, $edit)
    } else {
        $condition = [Windows.Automation.PropertyCondition]::new($property, $Id)
    }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Milliseconds 100
        $control = $Window.FindFirst('Descendants', $condition)
        if ($clock.Elapsed.TotalSeconds -gt 15) { throw "Missing or disabled control: $Id" }
    } until ($control -and $control.Current.IsEnabled -and !$control.Current.IsOffscreen)
    $control
}

function Invoke-StudioButton($Window, [string]$Id) {
    $control = Wait-StudioControl $Window $Id
    $control.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Invoke-PickerSelection([int]$ProcessId, [string]$Title, [string]$Path) {
    $dialog = Wait-StudioWindow $ProcessId $Title
    $entry = Wait-StudioControl $dialog 'PickerPath'
    if (![FrontpanelWindow]::Choose($ProcessId, $dialog.Current.NativeWindowHandle, $entry.Current.NativeWindowHandle, $Path)) {
        throw "Cannot choose a path in $Title."
    }
    # A folder path may navigate first. Confirm only after the address bar shows our directory.
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $confirmed = $false
    while ([FrontpanelWindow]::Find($ProcessId, $Title, $false) -ne [IntPtr]::Zero) {
        if ($clock.Elapsed.TotalSeconds -gt 15) { throw "Dialog did not close: $Title" }
        if ($Title -eq 'Choose parent folder' -and !$confirmed) {
            $bars = $dialog.FindAll('Descendants', [Windows.Automation.PropertyCondition]::new(
                [Windows.Automation.AutomationElement]::ClassNameProperty, 'ToolbarWindow32'))
            foreach ($bar in $bars) {
                if ($bar.Current.Name.EndsWith($Path, [StringComparison]::OrdinalIgnoreCase)) {
                    $confirmed = [FrontpanelWindow]::Confirm($ProcessId, $dialog.Current.NativeWindowHandle)
                    break
                }
            }
        }
        Start-Sleep -Milliseconds 100
    }
}

function Test-StudioDesktop([string]$Launcher, [string]$WorkFolder) {
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
    $name = "Video $([char]0xe9).frontpanel.json"
    $design = Join-Path $WorkFolder $name
    $separator = [char]0xb7
    foreach ($action in 'Save','Open') {
        $app = [Diagnostics.Process]::Start($Launcher)
        try {
            $main = Wait-StudioWindow $app.Id 'Frontpanel Studio'
            if ($action -eq 'Save') {
                Invoke-StudioButton $main 'TryExample'
                Invoke-StudioButton $main 'SaveButton'
                Invoke-PickerSelection -ProcessId $app.Id -Title 'Save portable design' -Path $design
            } else {
                Invoke-StudioButton $main 'OpenDesign'
                Invoke-PickerSelection -ProcessId $app.Id -Title 'Open design' -Path $design
            }
            $main = Wait-StudioWindow $app.Id "$name $separator Frontpanel Studio"
            if ((Get-Content -Raw -LiteralPath $design -Encoding UTF8 | ConvertFrom-Json).tool -ne 'ffmpeg') { throw 'Incorrect design.' }
            Write-Output "PASS  $action through the native file picker."
            if ($action -eq 'Open') {
                Invoke-StudioButton $main 'ExportButton'
                $export = Wait-StudioWindow $app.Id 'Export desktop app'
                Invoke-StudioButton $export 'SourceMode'
                $export = Wait-StudioWindow $app.Id 'Export source project'
                Invoke-StudioButton $export 'Browse'
                Invoke-PickerSelection -ProcessId $app.Id -Title 'Choose parent folder' -Path $WorkFolder
                $destination = Wait-StudioControl $export 'Destination'
                if ($destination.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).Current.Value -ne $WorkFolder) {
                    throw 'Unexpected source destination.'
                }
                Invoke-StudioButton $export 'Publish'
                $clock = [Diagnostics.Stopwatch]::StartNew()
                do {
                    $status = (Wait-StudioControl $export 'Status').Current.Name
                    if ($clock.Elapsed.TotalSeconds -gt 20) { throw "Source export failed: $status" }
                } until ($status -like 'Exported AppSource.*')
                Invoke-StudioButton $export 'Cancel'
                $null = Wait-StudioControl $main 'ExportButton'
                foreach ($file in 'App\App.csproj','Tests\Tests.csproj','README.md') {
                    if (!(Test-Path -LiteralPath (Join-Path $WorkFolder "AppSource\$file"))) { throw "Missing source file $file." }
                }
                Write-Output 'PASS  Selected a parent folder and exported source.'
            }
            if (![FrontpanelWindow]::Check($app.Id, "$name $separator Frontpanel Studio", $true) -or
                !$app.WaitForExit(15000) -or $app.ExitCode -ne 0) {
                throw 'Studio did not close normally.'
            }
        } finally {
            if (!$app.HasExited) { $app.Kill(); $app.WaitForExit() }
            $app.Dispose()
        }
    }
}

function Test-BundledRuntime([string]$Folder, [string]$Title, [string]$Shortcut) {
    $exe = Join-Path $Folder "$Title.exe"
    $launch = [Diagnostics.ProcessStartInfo]::new($exe)
    $launch.WorkingDirectory = $Folder
    $launch.UseShellExecute = $false
    if ($Shortcut) {
        if (!(Test-Path -LiteralPath $Shortcut -PathType Leaf)) { throw 'Missing Start menu shortcut.' }
        $link = (New-Object -ComObject WScript.Shell).CreateShortcut($Shortcut)
        if ($link.TargetPath -ne $exe -or $link.WorkingDirectory -ne $Folder -or $link.Arguments) { throw 'Unexpected Start menu shortcut.' }
        $launch.FileName = $Shortcut
        $launch.UseShellExecute = $true
    }
    $launch.CreateNoWindow = $true
    $app = [Diagnostics.Process]::Start($launch)
    if (!$app) { throw "Expected a new process for $exe." }
    try {
        $clock = [Diagnostics.Stopwatch]::StartNew()
        do {
            Start-Sleep -Milliseconds 100
            $app.Refresh()
            if ($app.HasExited -or $clock.Elapsed.TotalSeconds -gt 30) { throw "$Title did not open." }
        } until ([FrontpanelWindow]::Check($app.Id, $Title, $false))
        if ($app.MainModule.FileName -ne $exe) { throw "Unexpected executable for $Title." }
        $runtime = $app.Modules | Where-Object ModuleName -EQ 'coreclr.dll'
        if ($runtime.FileName -ne (Join-Path $Folder 'coreclr.dll')) { throw "$Title loaded an external runtime." }
        if (![FrontpanelWindow]::Check($app.Id, $Title, $true) -or !$app.WaitForExit(15000) -or $app.ExitCode -ne 0) {
            throw "$Title did not close normally."
        }
        if ($Shortcut) { Write-Output 'PASS  Launched installed Studio from its Start menu shortcut.' }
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
    $options = '/SP- /NOCLOSEAPPLICATIONS /DIR="' + $Folder + '"'
    $shortcut = $null
    if ($TestDesktop -and !$PreviousSetup) {
        $shortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'Frontpanel Studio.lnk'
        if (Test-Path -LiteralPath $shortcut) { throw 'Existing shortcut. Use a fresh test account.' }
    } else {
        $options += ' /NOICONS'
    }
    $first = if ($PreviousSetup) { $PreviousSetup } else { $Setup }
    Invoke-TestSetup $first $options
    try {
        Assert-Installation $Folder $first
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
        Test-BundledRuntime $Folder 'Frontpanel Studio' -Shortcut $shortcut
    }
    finally {
        if ((Get-ItemProperty -LiteralPath $registration).InstallLocation.TrimEnd('\') -ne $Folder) {
            throw 'Unexpected installation path. Check the test account before removal.'
        }
        Invoke-TestSetup (Join-Path $Folder 'unins000.exe') ''
    }
    if (Test-Path -LiteralPath $registration) { throw 'Studio registration remains after uninstall.' }
    if ($shortcut -and (Test-Path -LiteralPath $shortcut)) { throw 'Start menu shortcut remains after uninstall.' }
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
    if ($TestDesktop) { Test-StudioDesktop -Launcher (Join-Path $portable 'Frontpanel Studio.exe') -WorkFolder $work }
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
