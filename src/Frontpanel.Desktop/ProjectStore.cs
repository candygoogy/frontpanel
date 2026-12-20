using System.Text;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

public static class ProjectStore
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static async Task<Project> OpenAsync(string path)
    {
        var bytes = await File.ReadAllBytesAsync(path);
        int start = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        return ProjectJson.Read(Utf8.GetString(bytes, start, bytes.Length - start));
    }

    public static async Task SaveAsync(string path, Project project, bool overwrite = true) =>
        await WriteAsync(path, Utf8.GetBytes(ProjectJson.Write(project)), overwrite);

    internal static async Task WriteAsync(string path, byte[] bytes, bool overwrite)
    {
        var target = Path.GetFullPath(path);
        var temp = Path.Combine(Path.GetDirectoryName(target)!, $".{Guid.NewGuid():N}.tmp");
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true);
        try
        {
            await using (stream)
                await stream.WriteAsync(bytes);
            File.Move(temp, target, overwrite);
        }
        finally { File.Delete(temp); }
    }
}
