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

# Copy upstream notices for the packages that actually shipped, including native dependencies.
function Write-DependencyNotice([string]$Payload, [string]$AssetsFile) {
    $assets = Get-Content -Raw -LiteralPath $AssetsFile | ConvertFrom-Json -AsHashtable
    $deps = Get-Content -Raw -LiteralPath (Join-Path $Payload 'Frontpanel.Desktop.deps.json') | ConvertFrom-Json -AsHashtable
    $notices = [IO.Directory]::CreateDirectory((Join-Path $Payload 'Notices')).FullName
    $mit = [Collections.Generic.List[string]]::new()
    foreach ($entry in $deps.libraries.GetEnumerator()) {
        $package = $entry.Value
        if ($package.type -eq 'project') { continue }
        $relative = if ($package.type -eq 'runtimepack') {
            $entry.Key.Substring('runtimepack.'.Length)
        } else { $package.path }
        $folder = $assets.packageFolders.Keys | ForEach-Object { Join-Path $_ $relative } |
            Where-Object { Test-Path -LiteralPath $_ -PathType Container } | Select-Object -First 1
        if (!$folder) { throw "Missing package: $relative" }
        $name = $relative.Replace('/', '-')
        $files = @(Get-ChildItem -LiteralPath $folder -File | Where-Object Name -Match '^(license|third-party-notices)(\.txt)?$')
        foreach ($file in $files) {
            $target = Join-Path $notices "$name-$($file.BaseName).txt"
            Copy-Item -LiteralPath $file.FullName -Destination $target
            if ($package.type -eq 'runtimepack' -and $file.BaseName -eq 'LICENSE') {
                $runtimeLicense = $target
            }
        }
        if ($files.Count -gt 0 -and $files.BaseName -contains 'LICENSE') { continue }
        $spec = Get-ChildItem -LiteralPath $folder -Filter '*.nuspec' -File
        $meta = ([xml](Get-Content -Raw -LiteralPath $spec.FullName)).package.metadata
        if ($meta.license.InnerText -ne 'MIT' -or !$meta.copyright) { throw "Review license for $name" }
        $mit.Add("$($entry.Key)  $($meta.copyright)")
    }
    $terms = Get-Content -Raw -LiteralPath $runtimeLicense
    if (!$terms.Contains('The MIT License (MIT)')) { throw 'Review runtime license terms.' }
    Set-Content -LiteralPath (Join-Path $notices 'MIT.txt') -Encoding utf8 -Value @(
        'The following packages also use the MIT license.'
        $mit
        ''
        $terms
    )
}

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
    Write-DependencyNotice $payload (Join-Path $work 'obj\Frontpanel.Desktop\project.assets.json')
    foreach ($file in 'Frontpanel Studio.exe','Frontpanel.Desktop.dll','Frontpanel.Export.dll','coreclr.dll',
                      'hostfxr.dll','libSkiaSharp.dll','libHarfBuzzSharp.dll','Assets\OFL.txt','Notices\MIT.txt') {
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
