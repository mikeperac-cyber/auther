using Windows.UI;

namespace Auther.App.Shell;

/// <summary>Shared color parsing for dynamically built brushes (voice cards, integration cards).</summary>
public static class UiColors
{
    public static Color ParseHex(string hex)
    {
        var c = (hex ?? "#90B8FF").TrimStart('#');
        if (c.Length == 6)
            return Color.FromArgb(255, Convert.ToByte(c[0..2], 16), Convert.ToByte(c[2..4], 16), Convert.ToByte(c[4..6], 16));
        return Color.FromArgb(255, 144, 184, 255);
    }

    public static Microsoft.UI.Xaml.Media.SolidColorBrush Brush(string hex, byte alpha = 255)
    {
        var c = ParseHex(hex);
        return new Microsoft.UI.Xaml.Media.SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
    }
}
