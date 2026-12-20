using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Frontpanel.Export;

internal static class DotNetPublisher
{
    private const string Config = """
        <configuration>
          <packageSources>
            <clear/>
            <add key="nuget.org" value="https://api.nuget.org/v3/index.json"/>
          </packageSources>
          <fallbackPackageFolders><clear/></fallbackPackageFolders>
        </configuration>
        """;

    public static async Task PublishAsync(string root, IProgress<string> progress, CancellationToken cancellation)
    {
        // Use the host of the running .NET installation, never a program from PATH or a design.
        var sdk = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "../../.."));
        var host = Path.Combine(sdk, "dotnet.exe");
        var versions = Path.Combine(sdk, "sdk");
        if (!File.Exists(host) || !Directory.Exists(versions) ||
            !Directory.EnumerateDirectories(versions, "10.0.*").Any(p => Version.TryParse(Path.GetFileName(p), out _)))
            throw new InvalidOperationException("Install the stable .NET 10 x64 SDK alongside the runtime and reopen Studio.");

        progress.Report("Restoring packages and publishing for Windows x64…");
        File.WriteAllText(Path.Combine(root, "NuGet.Config"), Config);
        File.WriteAllText(Path.Combine(root, "global.json"),
            """{"sdk":{"version":"10.0.100","rollForward":"latestFeature","allowPrerelease":false}}""");
        foreach (var barrier in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" })
            File.WriteAllText(Path.Combine(root, barrier), "<Project/>");
        File.WriteAllText(Path.Combine(root, "Directory.Build.rsp"), "");

        var start = new ProcessStartInfo(host)
        {
            WorkingDirectory = root,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            ArgumentList =
            {
                "publish", "App/App.csproj", "-c", "Release", "-r", "win-x64", "--self-contained", "true",
                "-o", "publish", "--disable-build-servers", "-noAutoResponse", "-p:UseSharedCompilation=false",
                "-p:ImportDirectoryBuildProps=false", "-p:ImportDirectoryBuildTargets=false",
                "-p:RestoreConfigFile=" + Path.Combine(root, "NuGet.Config")
            }
        };
        start.Environment.Clear();
        foreach (var name in new[] { "SystemRoot", "WINDIR", "ComSpec", "ProgramFiles", "ProgramFiles(x86)",
            "PROCESSOR_ARCHITECTURE", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "NUMBER_OF_PROCESSORS" })
            if (Environment.GetEnvironmentVariable(name) is string value) start.Environment[name] = value;
        var home = Environment.GetEnvironmentVariable("DOTNET_CLI_HOME");
        if (string.IsNullOrEmpty(home) || !Path.IsPathFullyQualified(home))
            home = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var cache = Path.Combine(home, "Frontpanel", "Build");
        start.Environment["PATH"] = sdk + Path.PathSeparator + Environment.SystemDirectory;
        start.Environment["DOTNET_ROOT"] = sdk;
        start.Environment["DOTNET_CLI_HOME"] = cache;
        start.Environment["NUGET_PACKAGES"] = Path.Combine(cache, "packages");
        start.Environment["NUGET_HTTP_CACHE_PATH"] = Path.Combine(cache, "http");
        start.Environment["NUGET_PLUGINS_CACHE_PATH"] = Path.Combine(cache, "plugins");
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false";
        start.Environment["TEMP"] = start.Environment["TMP"] = Directory.CreateDirectory(Path.Combine(root, "tmp")).FullName;

        cancellation.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start the .NET SDK.");
        process.StandardInput.Close();
        var logs = Task.WhenAll(process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        try { await process.WaitForExitAsync(cancellation).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            await process.WaitForExitAsync().ConfigureAwait(false);
            await logs.ConfigureAwait(false);
            throw;
        }

        string message = string.Join(Environment.NewLine, await logs.ConfigureAwait(false)).Trim();
        if (process.ExitCode == 0) return;
        var hint = message.Contains("NU1") || message.Contains("restore", StringComparison.OrdinalIgnoreCase)
            ? "Check access to nuget.org and the installed .NET 10 SDK."
            : "Check the .NET 10 SDK and available disk space.";
        throw new InvalidOperationException($"Publish failed. {hint}\n{message[..Math.Min(message.Length, 2500)]}");
    }
}
