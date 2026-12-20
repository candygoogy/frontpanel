#Requires -Version 7.3
<#
.SYNOPSIS
Build the local Windows x64 installer, portable ZIP and SHA-256 manifest.
.EXAMPLE
pwsh -File .\packaging\windows\build.ps1 -Version 0.13.0 -Compiler 'D:\Tools\Inno Setup 6\ISCC.exe'
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^(0|[1-9]\d{0,4})\.(0|[1-9]\d{0,4})\.(0|[1-9]\d{0,4})\z')]
    [string]$Version,
    [string]$Compiler = $env:ISCC
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Build the Windows installer on Windows.' }
if (($Version.Split('.') | ForEach-Object { [int]$_ }) -gt 65534) { throw 'Version components must be below 65535.' }
if (!$Compiler) { $Compiler = (Get-Command ISCC.exe -CommandType Application).Source }
$Compiler = (Get-Item -LiteralPath $Compiler).FullName
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$artifacts = Join-Path $root 'artifacts\windows'
$destination = Join-Path $artifacts $Version
if (Test-Path -LiteralPath $destination) { throw "Release folder already exists: $destination" }

# Use the same dependency notices as Studio's standalone exports.
Add-Type -LiteralPath (Join-Path $root 'src\Frontpanel.Export\DependencyNotices.cs')

$work = [IO.Directory]::CreateDirectory((Join-Path $artifacts ([guid]::NewGuid().ToString('N')))).FullName
$payload = Join-Path $work 'payload'
$release = [IO.Directory]::CreateDirectory((Join-Path $work 'release')).FullName
$base = "Frontpanel-Studio-$Version-win-x64"
Push-Location -LiteralPath $root
try {
    dotnet publish 'src\Frontpanel.Desktop\Frontpanel.Desktop.csproj' -c Release -r win-x64 --self-contained true `
        --artifacts-path $work -o $payload "-p:Version=$Version" -p:DebugType=None -p:DebugSymbols=false
    if ($LASTEXITCODE) { throw "Studio publish failed ($LASTEXITCODE)." }

    Rename-Item -LiteralPath (Join-Path $payload 'Frontpanel.Desktop.exe') -NewName 'Frontpanel Studio.exe'
    Get-ChildItem -LiteralPath $payload -Recurse -File -Filter '*.pdb' | Remove-Item
    [Frontpanel.Export.DependencyNotices]::Write($payload, 'Frontpanel.Desktop',
        (Join-Path $work 'obj\Frontpanel.Desktop\project.assets.json'))
    foreach ($file in 'Frontpanel Studio.exe','Frontpanel.Desktop.dll','Frontpanel.Export.dll','coreclr.dll',
                      'hostfxr.dll','libSkiaSharp.dll','libHarfBuzzSharp.dll','Assets\OFL.txt','Notices\MIT.txt','LICENSE.txt') {
        if (!(Test-Path -LiteralPath (Join-Path $payload $file) -PathType Leaf)) { throw "Missing $file" }
    }
    $zip = Join-Path $release "$base-portable.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($payload, $zip)
    & $Compiler /Q "/DReleaseVersion=$Version" "/DPayload=$payload" "/O$release" "/F$base-setup" `
        (Join-Path $PSScriptRoot 'studio.iss')
    if ($LASTEXITCODE) { throw "Installer compilation failed ($LASTEXITCODE)." }

    $hashes = foreach ($path in $zip, (Join-Path $release "$base-setup.exe")) {
        $digest = Get-FileHash -LiteralPath $path -Algorithm SHA256
        "$($digest.Hash.ToLowerInvariant())  $([IO.Path]::GetFileName($path))"
    }
    Set-Content -LiteralPath (Join-Path $release 'SHA256SUMS.txt') -Encoding utf8 -Value $hashes
    [IO.Directory]::Move($release, $destination)
    Write-Output $destination
}
finally {
    Pop-Location
    if ([IO.Path]::GetDirectoryName($work) -eq $artifacts) {
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
