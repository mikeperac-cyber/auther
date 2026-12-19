using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Auther.App.Windows.Settings;

public sealed partial class CursorSection : UserControl
{
    private readonly App _app;
    private bool _initDone;

    public CursorSection(App app)
    {
        _app = app;
        InitializeComponent();
        _initDone = false;
        HideCursorToggle.IsOn = _app.Preferences.HideCursor;
        ApplySwatchSelection(_app.Preferences.CursorColorHex);
        _initDone = true;
    }

    private void OnCursorSwatchClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is string hex)
        {
            ApplySwatchSelection(hex);
            _app.CompanionCursor?.SetCursorColor(hex);
            if (_initDone)
                _app.SavePreferences(_app.Preferences with { CursorColorHex = hex });
        }
    }

    /// <summary>Highlights the swatch matching the saved colour so a reopen doesn't always show Red.</summary>
    private void ApplySwatchSelection(string? hex)
    {
        var swatches = new[] { SwatchRed, SwatchBlue, SwatchGold, SwatchGreen };
        var pickedAny = false;
        foreach (var s in swatches)
        {
            var isPicked = !pickedAny && s.Tag is string tag && string.Equals(tag, hex, StringComparison.OrdinalIgnoreCase);
            if (isPicked) pickedAny = true;
            s.BorderBrush = new SolidColorBrush(isPicked ? Color.FromArgb(255, 144, 184, 255) : Color.FromArgb(255, 44, 44, 50));
            s.BorderThickness = new Thickness(isPicked ? 2 : 1);
        }
    }

    private void OnHideCursorToggled(object sender, RoutedEventArgs e)
    {
        _app.CompanionCursor?.SetHidden(HideCursorToggle.IsOn);
        if (_initDone)
            _app.SavePreferences(_app.Preferences with { HideCursor = HideCursorToggle.IsOn });
    }
}
