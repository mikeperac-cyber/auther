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
        _initDone = true;
    }

    private void OnCursorSwatchClicked(object sender, RoutedEventArgs e)
    {
        var swatches = new[] { SwatchRed, SwatchBlue, SwatchGold, SwatchGreen };
        foreach (var s in swatches)
        {
            var isPicked = ReferenceEquals(s, sender);
            s.BorderBrush = new SolidColorBrush(isPicked ? Color.FromArgb(255, 144, 184, 255) : Color.FromArgb(255, 44, 44, 50));
            s.BorderThickness = new Thickness(isPicked ? 2 : 1);
            if (isPicked && s.Tag is string hex)
            {
                _app.CompanionCursor?.SetCursorColor(hex);
                if (_initDone)
                    _app.SavePreferences(_app.Preferences with { CursorColorHex = hex });
            }
        }
    }

    private void OnHideCursorToggled(object sender, RoutedEventArgs e)
    {
        _app.CompanionCursor?.SetHidden(HideCursorToggle.IsOn);
        if (_initDone)
            _app.SavePreferences(_app.Preferences with { HideCursor = HideCursorToggle.IsOn });
    }
}
