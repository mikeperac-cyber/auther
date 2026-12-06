using Auther.App.Shell;
using Auther.Contracts;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;

namespace Auther.App.Windows;

/// <summary>Follow-up suggestion chips shown on the screen just below what Auther drew.</summary>
public sealed partial class FollowupChipsWindow : Window
{
    private const double WidthDip = 640, HeightDip = 52;
    private readonly Func<string, Task> _ask;

    public FollowupChipsWindow(IReadOnlyList<string> steps, NormalizedPoint anchor, DisplayInfo display, Func<string, Task> ask)
    {
        _ask = ask;
        InitializeComponent();
        TransparentBackdrop.MakeBorderlessTransparent(this);
        foreach (var step in steps.Take(4))
        {
            var chip = new Button
            {
                Content = $"✦ {step}",
                Tag = step,
                Style = (Style)Application.Current.Resources["GelPillButtonStyle"],
                Padding = new Thickness(9, 3, 9, 3),
                FontSize = 11
            };
            chip.Click += OnChipClicked;
            ChipsPanel.Children.Add(chip);
        }

        var w = TransparentBackdrop.DipToPx(WidthDip, display.ScaleFactor);
        var h = TransparentBackdrop.DipToPx(HeightDip, display.ScaleFactor);
        var p = CoordinateMath.NormToPixel(anchor, display);
        var x = Math.Clamp(p.X - w / 2, display.OriginX, display.OriginX + display.WidthPx - w);
        var y = Math.Clamp(p.Y, display.OriginY, display.OriginY + display.HeightPx - h);
        AppWindow.MoveAndResize(new RectInt32(x, y, w, h));
        AppWindow.Show(false);
    }

    private async void OnChipClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string prompt }) return;
        Close();
        try { await _ask(prompt); } catch { }
    }

    private void OnClearClicked(object sender, RoutedEventArgs e) => Close();
}
