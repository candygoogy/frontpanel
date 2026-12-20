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
    public async Task ZipRunsOutsideWorkspace()
    {
        File.WriteAllText(Path.Combine(folder.FullName, "Directory.Build.targets"), "<invalid/>");
        File.WriteAllText(Path.Combine(folder.FullName, "global.json"), "invalid");
        await new StandalonePublisher().PublishAsync(tree, Zip, progress, default);
        var extracted = Path.Combine(folder.FullName, "Recipient with spaces é");
        ZipFile.ExtractToDirectory(Zip, extracted);
        foreach (var name in new[] { "App.exe", "App.dll", "App.runtimeconfig.json", "coreclr.dll",
            "hostfxr.dll", "System.Private.CoreLib.dll", "Assets/OFL.txt" })
            Assert.IsTrue(File.Exists(Path.Combine(extracted, name)), name);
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
