using System.IO.Compression;

namespace Frontpanel.Export;

public sealed class StandalonePublisher
{
    public delegate Task Build(string root, IProgress<string> progress, CancellationToken cancellation);
    private readonly Build build;

    public StandalonePublisher(Build? build = null, string? sdkHost = null) =>
        this.build = build ?? ((root, progress, token) => DotNetPublisher.PublishAsync(root, progress, token, sdkHost));

    public async Task PublishAsync(SourceTree tree, string destinationZip, IProgress<string> progress,
        CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        string destination = Path.GetFullPath(destinationZip);
        if (!destination.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a ZIP file name ending in .zip.");
        if (Path.Exists(destination)) throw new IOException("That destination already exists. Choose a new ZIP name.");
        string directory = Path.GetDirectoryName(destination)!;
        if (!Directory.Exists(directory)) throw new IOException("Choose an existing destination folder.");

        var stage = Directory.CreateTempSubdirectory("frontpanel-publish-");
        try
        {
            progress.Report("Preparing app files…");
            string root = Path.Combine(stage.FullName, "source");
            await tree.WriteNewAsync(root, cancellation).ConfigureAwait(false);
            await build(root, progress, cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            string output = Path.Combine(root, "publish");
            foreach (var required in new[] { "App.exe", "App.dll", "coreclr.dll", "App.runtimeconfig.json" })
                if (!File.Exists(Path.Combine(output, required)))
                    throw new IOException($"Publish output is incomplete. Missing {required}.");

            progress.Report("Creating ZIP…");
            var part = Path.Combine(directory, $".frontpanel-{Guid.NewGuid():N}.tmp");
            var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
            try
            {
                await using (file)
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
                {
                    foreach (var path in Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories))
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (Path.GetExtension(path) is ".pdb" or ".log") continue;
                        var name = Path.GetRelativePath(output, path).Replace('\\', '/');
                        if (name == "App.exe") name = tree.LauncherName;
                        await using var source = File.OpenRead(path);
                        await using var entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                        await source.CopyToAsync(entry, cancellation).ConfigureAwait(false);
                    }
                }
                cancellation.ThrowIfCancellationRequested();
                File.Move(part, destination, overwrite: false);
            }
            catch
            {
                File.Delete(part);
                throw;
            }
        }
        finally { stage.Delete(recursive: true); }
    }
}
