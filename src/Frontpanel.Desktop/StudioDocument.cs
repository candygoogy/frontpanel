using Frontpanel.Core;

namespace Frontpanel.Desktop;

internal sealed class StudioDocument
{
    private Project? observed;
    public EditorSession Editor { get; }
    public RunPanel Execution { get; } = new();
    public RecoveryCopy Recovery { get; }
    public string? FileName { get; private set; }
    public string? SavedJson { get; private set; }
    public bool Dirty { get; private set; }
    public int Selection { get; set; }
    public bool Preview { get; set; }
    public double Width { get; set; } = 680;
    public int CopyNumber { get; set; } = 1;
    public string Caption => FileName != null ? Path.GetFileName(FileName)
        : CopyNumber == 1 ? Editor.Design.Name : $"{Editor.Design.Name} ({CopyNumber})";

    public StudioDocument(EditorSession editor, RecoveryCopy recovery, string? fileName = null, bool example = false)
    {
        Editor = editor;
        Recovery = recovery;
        FileName = fileName;
        if (fileName != null || example) SavedJson = ProjectJson.Write(editor.Design);
        Selection = example ? editor.Position("quality") : editor.Design.Fields.FirstOrDefault() is { } field
            ? editor.Position(field.Id) : FieldSuggestions.Find(editor.Design).FirstOrDefault(s => s.Recommended)?.Index
                ?? (editor.Design.Arguments.Length > 0 ? 0 : -1);
    }

    public void Observe()
    {
        if (ReferenceEquals(observed, Editor.Design)) return;
        observed = Editor.Design;
        Dirty = SavedJson != ProjectJson.Write(observed);
        if (Dirty || Recovery.InUse) Recovery.Update(Dirty ? observed : null);
    }

    public void Saved(string fileName)
    {
        Editor.EndEdit();
        FileName = fileName;
        SavedJson = ProjectJson.Write(Editor.Design);
        Dirty = false;
        if (Recovery.InUse) Recovery.Update(null);
    }
}

// A per-document lease keeps other Studio processes from offering a live tab for recovery.
internal sealed class RecoveryCopy(string path) : IDisposable
{
    private FileStream? lease;
    private Task pending = Task.CompletedTask;
    private int version;
    public bool InUse => lease != null;
    public string? Error { get; private set; }
    public event Action? StatusChanged;

    public static RecoveryCopy Create(string folder) => new(Path.Combine(folder, $"{Guid.NewGuid():N}.json"));

    public void Acquire()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        lease ??= new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite,
            FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    public static IEnumerable<string> Available(string folder)
    {
        if (!Directory.Exists(folder)) yield break;
        foreach (var file in Directory.GetFiles(folder, "*.json").OrderByDescending(File.GetLastWriteTimeUtc))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _)) continue;
            using var probe = new RecoveryCopy(file);
            try { probe.Acquire(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (File.Exists(file)) yield return file;
        }
    }

    // Serialize writes and skip intermediate edits while a previous write is still in flight.
    public void Update(Project? project) => pending = WriteAsync(pending, ++version, project);

    public Task RetryAsync(Project? project)
    {
        Update(project);
        return pending;
    }

    private async Task WriteAsync(Task previous, int revision, Project? project)
    {
        await previous;
        if (revision != version) return;
        try
        {
            Acquire();
            if (project == null) File.Delete(path);
            else await ProjectStore.SaveAsync(path, project);
            if (Error != null) { Error = null; StatusChanged?.Invoke(); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Error = project == null ? "Could not remove the local recovery copy. " + ex.Message :
                "Recovery unavailable. Save this design manually. " + ex.Message;
            StatusChanged?.Invoke();
        }
    }

    public async Task RemoveAsync()
    {
        ++version;
        await pending;
        if (InUse) File.Delete(path);
        Dispose();
    }

    public void Dispose()
    {
        lease?.Dispose();
        lease = null;
    }
}
