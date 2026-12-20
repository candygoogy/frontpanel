using Frontpanel.Core;

namespace Frontpanel.Export;

// Render built-in marks into 32-bit Windows icon frames without a UI or a native graphics dependency.
internal static class WindowsIcon
{
    private static readonly int[] Sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];

    public static byte[] Create(string icon, AccentPalette palette)
    {
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)Sizes.Length);
        int offset = 6 + 16 * Sizes.Length;
        foreach (int size in Sizes)
        {
            int length = 40 + size * (size * 4 + MaskStride(size));
            writer.Write((byte)size); // 0 encodes 256.
            writer.Write((byte)size);
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(length);
            writer.Write(offset);
            offset += length;
        }

        var rgb = Convert.FromHexString(palette.Dark[1..]);
        foreach (int size in Sizes) WriteFrame(writer, size, icon, rgb);
        return buffer.ToArray();
    }

    private static int MaskStride(int size) => (size + 31) / 32 * 4;

    private static void WriteFrame(BinaryWriter writer, int size, string icon, byte[] rgb)
    {
        writer.Write(40); // BITMAPINFOHEADER
        writer.Write(size);
        writer.Write(size * 2); // Colour bitmap followed by the 1-bit transparency mask.
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(new byte[24]);
        var mask = new byte[size * MaskStride(size)];
        int samples = size < 64 ? 4 : 2;
        for (int row = 0; row < size; row++)
        for (int column = 0; column < size; column++)
        {
            int coverage = 0, ink = 0;
            for (int sy = 0; sy < samples; sy++)
            for (int sx = 0; sx < samples; sx++)
            {
                double x = (column + (sx + 0.5) / samples) * 32 / size;
                double y = 32 - (row + (sy + 0.5) / samples) * 32 / size;
                double dx = Math.Max(0, Math.Abs(x - 16) - 9);
                double dy = Math.Max(0, Math.Abs(y - 16) - 9);
                if (dx * dx + dy * dy > 42.25) continue;
                coverage++;
                if (Mark(icon, x, y)) ink++;
            }

            if (coverage == 0)
            {
                mask[row * MaskStride(size) + column / 8] |= (byte)(128 >> (column % 8));
                writer.Write(0);
                continue;
            }

            byte Channel(int background, byte foreground) =>
                (byte)((background * (coverage - ink) + foreground * ink) / coverage);
            writer.Write(Channel(44, rgb[2]));
            writer.Write(Channel(36, rgb[1]));
            writer.Write(Channel(28, rgb[0]));
            writer.Write((byte)(255 * coverage / (samples * samples)));
        }
        writer.Write(mask);
    }

    private static bool Mark(string icon, double x, double y) => icon switch
    {
        "video" => x >= 10 && Math.Abs(y - 16) <= (25 - x) * 0.6,
        "audio" => x is >= 5 and <= 27 && (x - 5) % 5.5 < 3.5 &&
            Math.Abs(y - 16) < (x < 10 ? 4 : x < 16 ? 8 : x < 21 ? 10 : 5),
        "folder" => x is >= 5 and <= 27 && (y is >= 13 and <= 24 ||
            y <= 11 && y >= Math.Clamp(x - 6, 7, 10)),
        _ => (x >= 7 && Math.Abs(x + Math.Abs(y - 16) - 15) <= 2.4 && Math.Abs(y - 16) <= 7) ||
            (x is >= 16 and <= 25 && y is >= 20 and <= 23)
    };
}
