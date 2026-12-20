using System.Text;

namespace Frontpanel.Runtime;

internal sealed class OutputBuffer
{
    private readonly Lock gate = new();
    private readonly StringBuilder stdout = new();
    private readonly StringBuilder stderr = new();
    private readonly List<OutputChunk> chunks = [];
    private int remainingBytes = 1_048_576;

    public IReadOnlyList<OutputChunk> Chunks => chunks;
    public bool Truncated { get; private set; }

    public async Task DrainAsync(Stream source, OutputStream stream, CancellationToken stop)
    {
        var bytes = new byte[8192];
        var decoder = Encoding.UTF8.GetDecoder();
        var text = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
        while (!stop.IsCancellationRequested)
        {
            int count = await source.ReadAsync(bytes, stop).ConfigureAwait(false);
            int length = decoder.GetChars(bytes, 0, count, text, 0, flush: count == 0);
            lock (gate)
            {
                if (!Truncated && !stop.IsCancellationRequested)
                    Append(stream == OutputStream.Stdout ? stdout : stderr, text.AsSpan(0, length));
            }
            if (count == 0)
                return;
        }
    }

    // Keep a UTF-8 prefix shared by both streams. Continue draining after reaching the cap.
    private void Append(StringBuilder target, ReadOnlySpan<char> text)
    {
        int size = Encoding.UTF8.GetByteCount(text);
        if (size <= remainingBytes)
        {
            target.Append(text);
            remainingBytes -= size;
            return;
        }
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Utf8SequenceLength > remainingBytes)
                break;
            target.Append(rune.ToString());
            remainingBytes -= rune.Utf8SequenceLength;
        }
        Truncated = true;
    }

    // Report in batches so high-volume tools cannot post a UI event per write.
    public async Task PublishAsync(PeriodicTimer timer, IProgress<OutputChunk>? progress)
    {
        bool active;
        do
        {
            active = await timer.WaitForNextTickAsync().ConfigureAwait(false);
            Flush(stdout, OutputStream.Stdout, progress);
            Flush(stderr, OutputStream.Stderr, progress);
        }
        while (active);
    }

    private void Flush(StringBuilder pending, OutputStream stream, IProgress<OutputChunk>? progress)
    {
        OutputChunk chunk;
        lock (gate)
        {
            if (pending.Length == 0)
                return;
            chunk = new(stream, pending.ToString());
            pending.Clear();
        }
        chunks.Add(chunk);
        progress?.Report(chunk);
    }
}
