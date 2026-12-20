using Avalonia;
using Avalonia.Media;
using Frontpanel.Core;

namespace Frontpanel.Desktop;

internal static class AppAccent
{
    public static IBrush Apply(StyledElement scope, string? id, bool dark)
    {
        var palette = AccentPalette.Get(id);
        var color = Color.Parse(dark ? palette.Dark : palette.Light);
        var ink = new SolidColorBrush(color);
        var background = dark ? Color.Parse("#171b20") : Colors.White;
        scope.Resources["AccentInk"] = ink;
        scope.Resources["SystemAccentColor"] = color;
        scope.Resources["OnAccent"] = dark ? Brushes.Black : Brushes.White;
        scope.Resources["SegmentFill"] = Mix(color, background, dark ? 18 : 8);
        scope.Resources["SegmentLine"] = Mix(color, background, dark ? 43 : 28);
        scope.Resources["AccentHover"] = Mix(color, dark ? Colors.White : Colors.Black, 82);
        return ink;
    }

    private static SolidColorBrush Mix(Color a, Color b, int percent)
    {
        byte Blend(int x, int y) => (byte)((x * percent + y * (100 - percent)) / 100);
        return new SolidColorBrush(Color.FromRgb(Blend(a.R, b.R), Blend(a.G, b.G), Blend(a.B, b.B)));
    }
}
