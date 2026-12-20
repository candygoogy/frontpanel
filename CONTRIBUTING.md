# Working on Frontpanel

Frontpanel is preparing a Windows x64 beta. Please focus on reproducible bugs, documentation and tests during the feature freeze. Discuss changes to the saved design format or exported app behavior before starting a large patch.

## Build and test

Use Windows x64, a stable [.NET 10 x64 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) compatible with [global.json](global.json), and access to NuGet. Run these commands from the repository root.

```powershell
dotnet restore Frontpanel.slnx
dotnet build Frontpanel.slnx -c Release --no-restore
dotnet test Frontpanel.slnx -c Release --no-build
```

The tests include headless editor interactions, child processes, a self-contained Windows publish, and a separate build of exported source. Allow time for a second NuGet restore during publishing. The suite uses a test executable and Windows tools. FFmpeg is optional for manual testing.

## Where to make a change

- [Core](src/Frontpanel.Core) parses commands, validates designs and assembles arguments.
- [Desktop](src/Frontpanel.Desktop) contains Studio and controls shared with generated apps.
- [Runtime](src/Frontpanel.Runtime) launches tools and collects output.
- [Export](src/Frontpanel.Export) generates source, tests and ZIPs. When updating dependencies, check the [central versions](Directory.Packages.props), [generated project templates](src/Frontpanel.Export/Templates) and their dependency notices together.

For a bug fix, include a regression test when practical. Describe the original behavior, the change and the checks you ran. For UI changes, use a small example with fictional paths and no personal data. Follow the [security policy](SECURITY.md) for sensitive reports.

## Optional Windows packaging

Use PowerShell 7.3 or later and Inno Setup 6 with `ISCC.exe` on PATH, or pass its full path with `-Compiler`. Use a new version directory for each run. This example builds local, unsigned packages.

```powershell
pwsh -File .\packaging\windows\build.ps1 -Version 0.23.0
```

The installer, portable ZIP and SHA-256 manifest appear in `artifacts/windows/0.23.0/`. The [distribution checks](packaging/windows/Release.Tests.ps1) use Pester 5. The [beta test script](packaging/windows/Test-Beta.ps1) requires a separately assembled kit. Its installer and desktop checks belong on a disposable Windows account.
