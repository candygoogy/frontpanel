# Third-party dependencies

The app targets .NET 10. The project files pin the direct dependencies below. NuGet restores their binaries and transitive dependencies when you build.

| Component | Version | Publisher | License |
| --- | --- | --- | --- |
| [Avalonia](https://www.nuget.org/packages/Avalonia/12.2.2), [Avalonia.Desktop](https://www.nuget.org/packages/Avalonia.Desktop/12.2.2), [Avalonia.Themes.Fluent](https://www.nuget.org/packages/Avalonia.Themes.Fluent/12.2.2) | 12.2.2 | Avalonia Team | MIT |
| [Microsoft.NET.Test.Sdk](https://www.nuget.org/packages/Microsoft.NET.Test.Sdk/18.13.0) | 18.13.0 | Microsoft | MIT |
| [MSTest.TestAdapter](https://www.nuget.org/packages/MSTest.TestAdapter/4.5.3), [MSTest.TestFramework](https://www.nuget.org/packages/MSTest.TestFramework/4.5.3) | 4.5.3 | Microsoft | MIT |

DM Sans is bundled in [App/Assets](App/Assets). Copyright 2014 The DM Sans Project Authors. See the included [SIL Open Font License 1.1](App/Assets/OFL.txt).

The command-line tool is supplied separately and has its own license. Review package notices and licenses for any binaries you redistribute.
