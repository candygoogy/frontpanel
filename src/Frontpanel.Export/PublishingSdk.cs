using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;

namespace Frontpanel.Export;

public static class PublishingSdk
{
    public static string? FindHost() => FindIn(RuntimeEnvironment.GetRuntimeDirectory(), AppContext.BaseDirectory,
    [
        Environment.GetEnvironmentVariable("DOTNET_ROOT_X64"),
        Environment.GetEnvironmentVariable("DOTNET_ROOT"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet")
    ]);

    internal static string? FindIn(string runtime, string app, IEnumerable<string?> roots)
    {
        // Only a shared framework identifies an SDK root. A portable app can be extracted anywhere.
        var directory = new DirectoryInfo(runtime);
        if (!Path.TrimEndingDirectorySeparator(directory.FullName).Equals(
                Path.TrimEndingDirectorySeparator(app), StringComparison.OrdinalIgnoreCase) &&
            directory.Parent is { Name: "Microsoft.NETCore.App", Parent: { Name: "shared", Parent: { } root } })
            roots = roots.Prepend(root.FullName);

        foreach (var candidate in roots)
        {
            if (string.IsNullOrEmpty(candidate) || !Path.IsPathFullyQualified(candidate)) continue;
            var host = Path.Combine(candidate, "dotnet.exe");
            if (IsSupported(host)) return Path.GetFullPath(host);
        }
        return null;
    }

    public static bool IsSupported(string? host)
    {
        if (string.IsNullOrEmpty(host) || !Path.IsPathFullyQualified(host) ||
            !Path.GetFileName(host).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase) ||
            !File.Exists(host)) return false;
        try
        {
            using var stream = File.OpenRead(host);
            using var executable = new PEReader(stream);
            if (executable.PEHeaders.CoffHeader.Machine != Machine.Amd64) return false;
            var sdk = Path.Combine(Path.GetDirectoryName(host)!, "sdk");
            return Directory.EnumerateDirectories(sdk, "10.0.*").Any(folder =>
                Version.TryParse(Path.GetFileName(folder), out var version) &&
                version is { Major: 10, Minor: 0, Build: >= 100, Revision: -1 } &&
                File.Exists(Path.Combine(folder, "dotnet.dll")));
        }
        catch (Exception ex) when (ex is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
