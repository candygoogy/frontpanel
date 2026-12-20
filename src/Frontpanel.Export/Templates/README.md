# Desktop app

This folder contains a Windows desktop app written in C# and Avalonia, plus its tests. It builds independently of Frontpanel. Keep the whole folder together.

## Build and run

Install the [.NET 10 SDK for Windows x64](https://dotnet.microsoft.com/download/dotnet/10.0). Run these commands from the directory containing this file. The first restore needs access to NuGet unless you already have the packages cached.

```powershell
dotnet test Tests/Tests.csproj -c Release
dotnet build App/App.csproj -c Release
dotnet run --project App/App.csproj -c Release
```

The tests use sample values and never launch the command-line tool. To run the app's command, select **Locate tool** and choose a trusted executable on your computer. Fill in the form, then select **Command** to review or copy the arguments before selecting **Run**. The app starts the selected process directly with your permissions. It remembers the selection locally. **Stop** requests cancellation of the process tree.

## Change the form

| What to change | Where to edit |
| --- | --- |
| Windows product name and file description | [Product.cs](App/Product.cs) |
| Window and executable icon | [App.ico](App/Assets/App.ico) |
| Window title, theme and accent | [BuildArguments.cs](App/BuildArguments.cs) and [AccentPalette.cs](App/Runtime/AccentPalette.cs) |
| Window layout and controls | [MainWindow.axaml](App/MainWindow.axaml) |
| Field labels, options, ranges and ordered arguments | [BuildArguments.cs](App/BuildArguments.cs) |
| Typed properties and initial values | [FormViewModel.cs](App/FormViewModel.cs) |
| Control events, file pickers and responsive rows | [MainWindow.axaml.cs](App/MainWindow.axaml.cs) |
| Value validation and file checks | [ProjectValidation.cs](App/Runtime/ProjectValidation.cs) and [RunSession.cs](App/Runtime/RunSession.cs) |
| Expected arguments | [ArgumentTests.cs](Tests/ArgumentTests.cs) |

To rename a field, change its label in the corresponding `new Field(...)` declaration. Keep the ID unchanged so the argument bindings still work. The numbers in `Input1`, `Label1` and `Field1` refer to the first field in the declaration list, even if it appears elsewhere on screen.

Edit the `Arguments` list to change argument order. A literal contributes a fixed value, a reference uses a field value, and a conditional group adds its tokens when its checkbox is checked. Update the test expectations when you intentionally change the command. Rerun the tests after editing.

Source edits are independent of the original design. Keep your changes in version control. Export later versions into a fresh folder and compare them before merging.

## Distribution

The code supplied by Frontpanel uses the [MIT license](App/LICENSE.txt). Keep that notice with copies of the code. Your command-line tool is a separate dependency. Review the [third-party notices](THIRD-PARTY-NOTICES.md) and include the applicable notices when distributing your own build.
