using System.Text.Json;

namespace Frontpanel.Desktop;

// One local selection. Project data and pasted paths never establish trust.
public sealed class ToolSelection
{
    private sealed record Choice(string Tool, string Path);
    private readonly string settings;
    private Choice? choice;

    public ToolSelection(string settings)
    {
        this.settings = settings;
        try
        {
            if (File.Exists(settings))
                choice = JsonSerializer.Deserialize<Choice>(File.ReadAllText(settings));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Missing or damaged settings require an explicit selection.
        }
    }

    public string? Resolve(string tool) =>
        choice?.Tool == tool && IsExecutablePath(choice.Path) ? choice.Path : null;

    private static bool IsExecutablePath(string? path) =>
        !string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path) && !path.Contains('"') &&
        path.IndexOfAny(['\r', '\n', '\0']) < 0 &&
        (!OperatingSystem.IsWindows() || path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));

    public void Select(string tool, string path)
    {
        if (!IsExecutablePath(path) || !File.Exists(path))
            throw new ArgumentException("Select an existing executable on this computer.");
        var selected = new Choice(tool, Path.GetFullPath(path));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(settings))!);
        File.WriteAllText(settings, JsonSerializer.Serialize(selected));
        choice = selected;
    }

    internal void Forget(string previousTool)
    {
        if (choice?.Tool != previousTool) return;
        choice = null;
        try { File.Delete(settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Invalidate in memory even if the settings folder became read-only.
        }
    }
}
