#Requires -Version 7.3
# Invoke-Pester -Container (New-PesterContainer -Path .\packaging\windows\Release.Tests.ps1 -Data @{ Version = '0.13.0' })
param([Parameter(Mandatory)][string]$Version)

Describe "Windows distribution $Version" {
    BeforeAll {
        $folder = Join-Path $PSScriptRoot "..\..\artifacts\windows\$Version"
        $base = "Frontpanel-Studio-$Version-win-x64"
        $zip = Join-Path $folder "$base-portable.zip"
        $setup = Join-Path $folder "$base-setup.exe"
        if (!(Test-Path -LiteralPath $setup)) { throw "Missing $setup" }
        $extract = Join-Path $TestDrive "Extracted release $([char]0xe9)"
        [IO.Compression.ZipFile]::ExtractToDirectory($zip, $extract)
    }

    It 'has exactly two deliverables covered by the checksum file' {
        @(Get-ChildItem -LiteralPath $folder -File).Count | Should -Be 3
        $lines = Get-Content -LiteralPath (Join-Path $folder 'SHA256SUMS.txt')
        $lines.Count | Should -Be 2
        foreach ($file in $zip, $setup) {
            $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
            $lines | Should -Contain "$hash  $([IO.Path]::GetFileName($file))"
        }
    }

    It 'gives Setup and the extracted launcher matching product metadata' {
        foreach ($file in $setup, (Join-Path $extract 'Frontpanel Studio.exe')) {
            $info = (Get-Item -LiteralPath $file).VersionInfo
            $info.ProductName.Trim() | Should -Be 'Frontpanel Studio'
            $info.FileVersion.Trim() | Should -Be "$Version.0"
        }
    }

    It 'includes a runtime, native rendering dependencies and notices' {
        $config = Get-Content -Raw -LiteralPath (Join-Path $extract 'Frontpanel.Desktop.runtimeconfig.json') | ConvertFrom-Json
        $config.runtimeOptions.includedFrameworks.name | Should -Contain 'Microsoft.NETCore.App'
        (Get-Content -Raw -LiteralPath (Join-Path $extract 'LICENSE.txt')).Trim() |
            Should -BeExactly (Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '..\..\LICENSE')).Trim()
        foreach ($file in 'coreclr.dll','hostfxr.dll','hostpolicy.dll','Frontpanel.Desktop.dll','Frontpanel.Export.dll',
                          'libSkiaSharp.dll','libHarfBuzzSharp.dll','Assets\OFL.txt','Notices\MIT.txt',
                          'Notices\Microsoft.NETCore.App.Runtime.win-x64-*-THIRD-PARTY-NOTICES.txt',
                          'Notices\skiasharp.nativeassets.win32-*-THIRD-PARTY-NOTICES.txt') {
            Join-Path $extract $file | Should -Exist
        }
    }

    It 'excludes debug symbols, tools, projects and local profile data' {
        $files = Get-ChildItem -LiteralPath $extract -File -Recurse
        $files.Name | Where-Object { $_ -match '\.(pdb|log|frontpanel\.json)$|^(ffmpeg|dotnet|ArgProbe)\.exe$' } |
            Should -BeNullOrEmpty
        $files | Where-Object { $_.Extension -eq '.json' -and $_.Name -notin
            'Frontpanel.Desktop.deps.json','Frontpanel.Desktop.runtimeconfig.json' } | Should -BeNullOrEmpty
    }
}
