using System.IO.Compression;
using Frontpanel.Core;
using Frontpanel.Export;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Frontpanel.Tests;

[TestClass]
public sealed class StandaloneTests
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("frontpanel archive ");
    private readonly SourceTree tree = ProjectEmitter.Emit(ProjectJson.Read(ProjectTests.VideoJson));
    private readonly IProgress<string> progress = new Progress<string>();
    private string Zip => Path.Combine(folder.FullName, "Video Compressor.zip");

    [TestCleanup]
    public void Cleanup() => folder.Delete(true);

    [TestMethod]
    public void SdkDiscoveryIgnoresPortableAncestorsAndIncompleteHosts()
    {
        var host = Path.Combine(folder.FullName, "dotnet.exe");
        File.Copy(PublishingSdk.FindHost()!, host);
        var sdk = Directory.CreateDirectory(Path.Combine(folder.FullName, "sdk"));
        foreach (var name in new[] { "9.0.100", "10.0.100-preview.1", "10.0.1", "11.0.100" })
            File.WriteAllText(Path.Combine(sdk.CreateSubdirectory(name).FullName, "dotnet.dll"), "");
        Assert.IsFalse(PublishingSdk.IsSupported(host));
        var release = sdk.CreateSubdirectory("10.0.405");
        Assert.IsFalse(PublishingSdk.IsSupported(host));
        File.WriteAllText(Path.Combine(release.FullName, "dotnet.dll"), "");
        Assert.IsTrue(PublishingSdk.IsSupported(host));
        var runtime = Path.Combine(folder.FullName, "shared", "Microsoft.NETCore.App", "10.0.16");
        Assert.IsNull(PublishingSdk.FindIn(runtime, runtime, [null, "", ".", @"relative\dotnet"]));
        Assert.AreEqual(host, PublishingSdk.FindIn(runtime, folder.FullName, []));
        Assert.AreEqual(host, PublishingSdk.FindIn(runtime, runtime, ["missing", folder.FullName]));
        File.WriteAllText(host, "invalid executable");
        Assert.IsFalse(PublishingSdk.IsSupported(host));
    }

    [TestMethod]
    public async Task MissingSelectedSdkDoesNotFallBackToAnotherInstallation()
    {
        var publisher = new StandalonePublisher(sdkHost: Path.Combine(folder.FullName, "dotnet.exe"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            publisher.PublishAsync(tree, Zip, progress, default));
        Assert.Contains("SDK", error.Message);
        Assert.IsFalse(File.Exists(Zip));
    }

    [TestMethod]
    public async Task PublishIsTransactional()
    {
        foreach (var problem in new[] { "Install .NET 10 SDK", "Restore failed. Check access to NuGet." })
        {
            string? stage = null;
            var publisher = new StandalonePublisher((root, _, _) =>
            {
                stage = root;
                throw new InvalidOperationException(problem);
            });
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                publisher.PublishAsync(tree, Zip, progress, default));
            Assert.AreEqual(problem, error.Message);
            Assert.IsNotNull(stage);
            Assert.IsFalse(Directory.Exists(stage));
            Assert.IsFalse(File.Exists(Zip));
        }

        using var stop = new CancellationTokenSource();
        var cancel = new StandalonePublisher(async (root, _, token) =>
        {
            Assert.IsTrue(File.Exists(Path.Combine(root, "App", "App.csproj")));
            stop.Cancel();
            await Task.Delay(Timeout.Infinite, token);
        });
        await Assert.ThrowsAsync<OperationCanceledException>(() => cancel.PublishAsync(tree, Zip, progress, stop.Token));
        Assert.AreEqual(0, folder.GetFileSystemInfos().Length);

        int started = 0;
        var collision = new StandalonePublisher((root, _, _) =>
        {
            started++;
            var output = Directory.CreateDirectory(Path.Combine(root, "publish"));
            foreach (var name in new[] { "App.exe", "coreclr.dll", "App.dll", "App.runtimeconfig.json" })
                File.WriteAllText(Path.Combine(output.FullName, name), "fixture");
            File.WriteAllText(Zip, "other process");
            return Task.CompletedTask;
        });
        for (int attempt = 0; attempt < 2; attempt++)
        {
            await Assert.ThrowsAsync<IOException>(() => collision.PublishAsync(tree, Zip, progress, default));
            Assert.AreEqual("other process", File.ReadAllText(Zip));
            Assert.AreEqual(1, folder.GetFileSystemInfos().Length);
        }
        Assert.AreEqual(1, started);
    }

    [TestMethod]
    public void MissingPackageLicenseCannotBorrowTheRuntimeLicense()
    {
        var assets = Path.Combine(folder.FullName, "project.assets.json");
        var roots = new Dictionary<string, object> { [folder.FullName] = new { } };
        File.WriteAllText(assets, System.Text.Json.JsonSerializer.Serialize(new { packageFolders = roots }));
        File.WriteAllText(Path.Combine(folder.FullName, "App.deps.json"), """
            {"libraries":{
              "runtimepack.Test/1":{"type":"runtimepack"},
              "Other/2":{"type":"package","path":"other/2"}
            }}
            """);
        var runtime = folder.CreateSubdirectory("Test/1");
        File.WriteAllText(Path.Combine(runtime.FullName, "LICENSE.txt"), "The MIT License (MIT)");
        var other = folder.CreateSubdirectory("other/2");
        File.WriteAllText(Path.Combine(other.FullName, "Other.nuspec"), """
            <package><metadata><license>Custom</license><copyright>Example</copyright></metadata></package>
            """);
        var error = Assert.Throws<InvalidOperationException>(() => DependencyNotices.Write(folder.FullName, "App", assets));
        StringAssert.Contains(error.Message, "Other/2");
    }

    [TestMethod]
    public async Task ZipRunsOutsideWorkspace()
    {
        File.WriteAllText(Path.Combine(folder.FullName, "Directory.Build.targets"), "<invalid/>");
        File.WriteAllText(Path.Combine(folder.FullName, "global.json"), "invalid");
        await new StandalonePublisher().PublishAsync(tree, Zip, progress, default);
        var extracted = Path.Combine(folder.FullName, "Recipient with spaces é");
        ZipFile.ExtractToDirectory(Zip, extracted);
        var exe = Path.Combine(extracted, "Video Compressor.exe");
        Assert.IsFalse(File.Exists(Path.Combine(extracted, "App.exe")));
        Assert.IsTrue(File.Exists(exe));
        var metadata = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe);
        Assert.AreEqual("Video Compressor", metadata.FileDescription);
        Assert.AreEqual("Video Compressor", metadata.ProductName);
        var icon = tree.Files["App/Assets/App.ico"].ToArray();
        var binary = File.ReadAllBytes(exe);
        int count = BitConverter.ToUInt16(icon, 4);
        Assert.AreEqual(9, count);
        for (int i = 0; i < count; i++)
        {
            int entry = 6 + 16 * i;
            int offset = BitConverter.ToInt32(icon, entry + 12);
            int length = BitConverter.ToInt32(icon, entry + 8);
            Assert.IsTrue(binary.AsSpan().IndexOf(icon.AsSpan(offset, length)) >= 0, $"Missing frame {i}");
        }
        foreach (var name in new[] { "App.dll", "App.runtimeconfig.json", "coreclr.dll",
            "hostfxr.dll", "System.Private.CoreLib.dll", "Assets/OFL.txt" })
            Assert.IsTrue(File.Exists(Path.Combine(extracted, name)), name);
        var notices = Path.Combine(extracted, "Notices");
        CollectionAssert.AreEqual(tree.Files["App/LICENSE.txt"].ToArray(), File.ReadAllBytes(Path.Combine(extracted, "LICENSE.txt")));
        Assert.IsTrue(File.Exists(Path.Combine(notices, "MIT.txt")), "Missing dependency notices");
        StringAssert.Contains(File.ReadAllText(Path.Combine(notices, "MIT.txt")), "Avalonia/");
        foreach (var package in new[] { "Microsoft.NETCore.App.Runtime.win-x64", "SkiaSharp.NativeAssets.Win32",
            "HarfBuzzSharp.NativeAssets.Win32" })
            Assert.AreEqual(1, Directory.GetFiles(notices, package + "-*-THIRD-PARTY-NOTICES.txt").Length, package);
        foreach (var file in Directory.EnumerateFiles(extracted, "*", SearchOption.AllDirectories))
        {
            Assert.IsFalse(Path.GetExtension(file) is ".cs" or ".csproj" or ".axaml" or ".pdb" or ".log" or ".mp4", file);
            Assert.IsFalse(Path.GetFileName(file).StartsWith("Frontpanel", StringComparison.OrdinalIgnoreCase), file);
            Assert.IsFalse(Path.GetFileName(file) is "ffmpeg.exe" or "ArgProbe.exe" or "executable.json", file);
        }
        Assert.IsFalse(Directory.Exists(Path.Combine(extracted, "obj")));
        Assert.IsFalse(Directory.Exists(Path.Combine(extracted, "bin")));
    }
}
