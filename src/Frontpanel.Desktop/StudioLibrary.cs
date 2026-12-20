using System.Text.Json;
using System.Text.Json.Serialization;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

internal sealed record SavedTemplate(string Name, string Design);
internal sealed record LibraryItems(string[] Pinned, SavedTemplate[] Templates);

internal sealed class StudioLibrary(string home)
{
    public string FileName { get; } = Path.GetFullPath(Path.Combine(home, "library.json"));
    private static readonly JsonSerializerOptions Options = new()
    {
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false
    };

    public LibraryItems Read()
    {
        try
        {
            var data = JsonSerializer.Deserialize<LibraryItems>(File.ReadAllBytes(FileName), Options);
            if (data == null || data.Pinned.Any(p => string.IsNullOrEmpty(p) || p.Any(char.IsControl) ||
                !Path.IsPathFullyQualified(p)) || data.Templates.Any(t => t == null || string.IsNullOrWhiteSpace(t.Name)
                || t.Name.Any(char.IsControl) || string.IsNullOrEmpty(t.Design)))
                throw new JsonException();
            return data;
        }
        catch (FileNotFoundException) { return new([], []); }
        catch (DirectoryNotFoundException) { return new([], []); }
        catch (JsonException ex) { throw new FormatException("The local library is damaged. Its contents were preserved.", ex); }
    }

    public LibraryItems Pin(string file, bool pinned)
    {
        var full = Path.GetFullPath(file);
        if (full.Any(char.IsControl)) throw new FormatException("Invalid design path.");
        return Change(items =>
        {
            var rest = items.Pinned.Where(p => !string.Equals(p, full, StringComparison.OrdinalIgnoreCase));
            return items with { Pinned = pinned ? [full, .. rest] : rest.ToArray() };
        });
    }

    public LibraryItems SaveTemplate(string title, Project design)
    {
        string name = title.Trim();
        if (name.Length == 0 || name.Any(char.IsControl)) throw new FormatException("Enter a template name.");
        var snapshot = new SavedTemplate(name, ProjectJson.Write(design));
        return Change(items =>
        {
            if (items.Templates.Any(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                throw new FormatException("A template already uses that name. Choose another.");
            return items with { Templates = [snapshot, .. items.Templates] };
        });
    }

    public LibraryItems Remove(SavedTemplate template) =>
        Change(items => items with { Templates = items.Templates.Where(t => t != template).ToArray() });

    private LibraryItems Change(Func<LibraryItems, LibraryItems> update)
    {
        // Reload under the lease so a second Studio window cannot overwrite a newer collection.
        Directory.CreateDirectory(home);
        using var lease = new FileStream(FileName + ".lock", FileMode.OpenOrCreate, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        var next = update(Read());
        string temp = Path.Combine(home, $"{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, next, Options);
            File.Move(temp, FileName, overwrite: true);
        }
        finally { File.Delete(temp); }
        return next;
    }

    public static IEnumerable<Project> BuiltIns()
    {
        var video = EditorSession.VideoExample();
        yield return video with
        {
            Fields = video.Fields.Select(f => f.Kind is "choice" or "integer"
                ? f with { Section = "Encoding", Wide = f.Id == "speed" } : f).ToArray(),
            Presets = [
                new("Quick preview", new() { ["codec"] = "libx264", ["speed"] = "fast", ["quality"] = "28" }),
                new("High quality", new() { ["codec"] = "libx264", ["speed"] = "slow", ["quality"] = "18" })
            ]
        };
        yield return new(1, "Extract MP3", "audio", "dark", "ffmpeg",
            [new Argument.Literal("-i"), new Argument.Reference("input"), new Argument.Literal("-vn"),
             new Argument.Literal("-c:a"), new Argument.Literal("libmp3lame"),
             new Argument.Literal("-b:a"), new Argument.Reference("rate"), new Argument.Reference("output")],
            [new("input", "openFile", "Source media"),
             new("rate", "choice", "Audio bitrate", Options: ["128k", "192k", "320k"], Default: JsonSerializer.SerializeToElement("192k")),
             new("output", "saveFile", "Save MP3 as")],
            [["input"], ["rate"], ["output"]]);
        yield return new(1, "Video thumbnail", "video", "dark", "ffmpeg",
            [new Argument.Literal("-ss"), new Argument.Reference("time"), new Argument.Literal("-i"),
             new Argument.Reference("input"), new Argument.Literal("-frames:v"), new Argument.Literal("1"),
             new Argument.Literal("-vf"), new Argument.Reference("size"), new Argument.Reference("output")],
            [new("input", "openFile", "Video"), new("time", "integer", "Time in seconds", 0, 600),
             new("size", "choice", "Image size", Options: ["scale=640:-2", "scale=1280:-2", "scale=1920:-2"]),
             new("output", "saveFile", "Save image as")],
            [["input"], ["time", "size"], ["output"]]);
        yield return new(1, "Sort lines", "terminal", "dark", "sort",
            [new Argument.Conditional("reverse", ["/R"]), new Argument.Reference("input"),
             new Argument.Literal("/O"), new Argument.Reference("output")],
            [new("input", "openFile", "Text file"), new("reverse", "checkbox", "Reverse order"),
             new("output", "saveFile", "Save sorted text as")],
            [["input"], ["reverse"], ["output"]]);
        yield return new(1, "Create ZIP", "folder", "dark", "7z",
            [new Argument.Literal("a"), new Argument.Literal("-tzip"), new Argument.Literal("-sae"),
             new Argument.Literal("-mcu=on"), new Argument.Reference("level", "-mx="), new Argument.Literal("--"),
             new Argument.Reference("output"), new Argument.Reference("input")],
            [new("input", "openFile", "Source file"),
             new("level", "choice", "Compression level", Options: FieldSuggestions.ZipLevels,
                 Default: JsonSerializer.SerializeToElement("5")),
             new("output", "saveFile", "Save ZIP as")],
            [["input"], ["level"], ["output"]]);
        yield return new(1, "Search file with ripgrep", "terminal", "dark", "rg",
            [new Argument.Literal("--no-config"), new Argument.Literal("--color=never"), new Argument.Literal("-F"),
             new Argument.Conditional("lines", ["-n"]), new Argument.Conditional("ignoreCase", ["-i"]),
             new Argument.Literal("-e"), new Argument.Reference("pattern"), new Argument.Literal("--"),
             new Argument.Reference("input")],
            [new("input", "openFile", "Text file"), new("pattern", "text", "Find text", Default: JsonSerializer.SerializeToElement("error")),
             new("lines", "checkbox", "Line numbers", Default: JsonSerializer.SerializeToElement(true)),
             new("ignoreCase", "checkbox", "Ignore case", Default: JsonSerializer.SerializeToElement(true))],
            [["input"], ["pattern"], ["lines", "ignoreCase"]]);
    }
}
