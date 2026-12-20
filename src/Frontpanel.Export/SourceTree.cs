namespace Frontpanel.Export;

public sealed class SourceTree
{
    private readonly SortedDictionary<string, byte[]> files;

    // Preserve the validated snapshot for generating matching tests, even if the editor changes.
    internal string DesignJson { get; }

    public string LauncherName { get; }

    internal SourceTree(SortedDictionary<string, byte[]> files, string designJson, string launcherName)
    {
        this.files = files;
        DesignJson = designJson;
        LauncherName = launcherName;
    }

    // Inspection must never let a caller change what the publisher will compile.
    public IReadOnlyDictionary<string, ReadOnlyMemory<byte>> Files =>
        files.ToDictionary(p => p.Key, p => new ReadOnlyMemory<byte>(p.Value.ToArray()));

    public Task WriteNewAsync(string directory, CancellationToken cancellation) =>
        WriteNewAsync(directory, [], cancellation);

    internal async Task WriteNewAsync(string directory, Dictionary<string, byte[]> extras, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var target = new DirectoryInfo(directory);
        if (target.Exists || File.Exists(target.FullName) || target.Parent is not { Exists: true } parent)
            throw new IOException("Choose a new directory inside an existing folder.");
        for (var ancestor = parent; ancestor != null; ancestor = ancestor.Parent)
            if ((ancestor.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Choose a directory outside symbolic links and junctions.");

        var staging = parent.CreateSubdirectory($".frontpanel-{Guid.NewGuid():N}");
        try
        {
            foreach (var (relative, bytes) in files.Concat(extras))
            {
                cancellation.ThrowIfCancellationRequested();
                var path = Path.Combine(staging.FullName, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllBytesAsync(path, bytes, cancellation).ConfigureAwait(false);
            }
            cancellation.ThrowIfCancellationRequested();
            Directory.Move(staging.FullName, target.FullName);
        }
        catch
        {
            staging.Delete(recursive: true);
            throw;
        }
    }
}
