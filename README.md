# Frontpanel Studio

Turn a Windows command into a desktop form. Choose which arguments people can change, then export a Windows x64 app or an editable C# project.

**0.24.0 beta · Windows x64** · [Release notes](https://github.com/candygoogy/frontpanel/releases/tag/v0.24.0) · [SHA-256 checksums](https://github.com/candygoogy/frontpanel/releases/download/v0.24.0/SHA256SUMS.txt)

[![Download the Windows x64 installer](.github/images/installer.svg)](https://github.com/candygoogy/frontpanel/releases/download/v0.24.0/Frontpanel-Studio-0.24.0-win-x64-setup.exe)
[![Download the portable Windows x64 ZIP](.github/images/portable.svg)](https://github.com/candygoogy/frontpanel/releases/download/v0.24.0/Frontpanel-Studio-0.24.0-win-x64-portable.zip)

Both downloads are unsigned and include the .NET runtime. Run the installer for a Start menu shortcut, or extract the entire portable ZIP and open `Frontpanel Studio.exe`.

![Video Compressor in Studio. The selected Quality slider maps to -crf 23 in the FFmpeg command. Its range and default value are editable in the inspector.](.github/images/designer.png)

## Try the Video Compressor example

Select **Open example**. Studio opens [Video Compressor](samples/video-compressor.frontpanel.json) with five controls for this command.

```text
ffmpeg -i input.mp4 -c:v libx264 -crf 23 -preset medium output.mp4
```

1. In the form, type `28` in the number box beside **Quality (CRF)**. Find `-crf 28` in the command strip. The inspector's **Default value** sets the starting value for the exported app.
2. Drag the field above **Codec**. The layout changes while the arguments keep their order.
3. Select **Preview** to try the form. You can design and export it without installing FFmpeg.

To encode a video, select **Choose tool** and locate a trusted `ffmpeg.exe` with the selected encoder. Choose an input video and a new output path. Review the arguments before selecting **Run**.

## Use your own command

Paste one command on the start screen and select **Import**. Studio parses Windows arguments without executing them. Keep shell pipelines, redirection and scripts outside the command. Remove credentials before importing. Recovery copies, saved designs and exports can contain literal arguments.

Save a design with **Ctrl+S** to keep editing it in Studio. You can also use **Export** to give someone a separate app.

| Export | What you get | What you need |
| --- | --- | --- |
| **Desktop app** | A ZIP with the Windows x64 app and its .NET runtime. Extract the entire ZIP before launching. | Publishing needs the .NET 10 x64 SDK and may need NuGet access. Recipients need the command-line tool. |
| **Source project** | An independent Avalonia project with tests and a build guide. | Export works offline. Building the project requires the .NET 10 SDK and its NuGet packages. |

Neither export bundles the command-line tool. The app asks the recipient to locate it on their PC. Changes to exported source stay separate from the Studio design.

## Run from source

Install the stable [.NET 10 SDK for Windows x64](https://dotnet.microsoft.com/download/dotnet/10.0). From the repository root, run the following command in PowerShell. The first build downloads packages from NuGet.

```powershell
dotnet run --project src/Frontpanel.Desktop/Frontpanel.Desktop.csproj -c Release
```

## License

Frontpanel and the code it supplies in exported apps use the [MIT license](LICENSE). DM Sans uses the [SIL Open Font License](src/Frontpanel.Desktop/Assets/OFL.txt). Third-party libraries and the tools you choose have their own licenses.

[Build and test](CONTRIBUTING.md) · [Security and local data](SECURITY.md)
