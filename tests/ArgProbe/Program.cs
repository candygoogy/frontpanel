using System.Diagnostics;
using System.Text;
using System.Text.Json;

switch (args)
{
    case ["--probe-exit"]:
        return 7;
    case ["--probe-stdin"]:
        return Console.Read() == -1 ? 0 : 1;
    case ["--probe-boundary"]:
        Console.OpenStandardOutput().Write(Encoding.UTF8.GetBytes(new string('a', 1_048_575) + "📺"));
        return 0;
    case ["--probe-flood"]:
        // Force both streams to be read before either writer can exhaust the retention cap.
        var stdout = Console.OpenStandardOutput();
        var stderr = Console.OpenStandardError();
        byte[] video = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("📺", 4096)));
        byte[] accent = Encoding.UTF8.GetBytes(new string('é', 8192));
        stdout.Write(video);
        stderr.Write(accent);
        await Task.WhenAll(
            Task.Run(() => Flood(stdout, video)),
            Task.Run(() => Flood(stderr, accent)));
        return 0;
    case ["--probe-parent"] or ["--probe-orphan"]:
        using (var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        {
            ArgumentList = { "--probe-child" },
            UseShellExecute = false,
            CreateNoWindow = true,
            // Inherit both output handles, even if the parent exits first.
            RedirectStandardInput = true
        })!)
        {
            Console.WriteLine(child.Id);
            if (args[0] == "--probe-parent")
                await child.WaitForExitAsync();
        }
        return 0;
    case ["--probe-child"]:
        await Task.Delay(TimeSpan.FromSeconds(20));
        return 0;
    default:
        Console.WriteLine(JsonSerializer.Serialize(args));
        return 0;
}

static void Flood(Stream stream, byte[] block)
{
    for (int written = block.Length; written < 4 * 1024 * 1024; written += block.Length)
        stream.Write(block);
}
