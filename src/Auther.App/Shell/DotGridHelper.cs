using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace Auther.App.Shell;

/// <summary>
/// Renders the subtle studio dot-grid background using a single WinUI Path GeometryGroup
/// instead of hundreds of individual Ellipse elements (instant window open & 120fps resize).
/// </summary>
public static class DotGridHelper
{
    private static readonly SolidColorBrush DotBrush = new(Color.FromArgb(48, 128, 128, 142));

    public static void Render(Canvas canvas, double width, double height, double spacing = 24.0)
    {
        canvas.Children.Clear();
        if (width <= 0 || height <= 0) return;

        var group = new GeometryGroup();
        for (double y = 14; y < height; y += spacing)
        {
            for (double x = 14; x < width; x += spacing)
            {
                group.Children.Add(new EllipseGeometry { Center = new Point(x, y), RadiusX = 1.0, RadiusY = 1.0 });
            }
        }

        canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
        {
            Fill = DotBrush,
            Data = group,
            IsHitTestVisible = false
        });
    }
}
