using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Auther.App.Windows.Settings;

public sealed partial class GeneralSection : UserControl
{
    private readonly App _app;
    private bool _initDone;

    public GeneralSection(App app)
    {
        _app = app;
        InitializeComponent();
        _initDone = false;
        ExcludeCaptureToggle.IsOn = _app.Preferences.ExcludeFromCapture;
        FullscreenGuardToggle.IsOn = _app.Preferences.FullscreenGuard;
        _initDone = true;
    }

    private void OnGeneralPrefToggled(object sender, RoutedEventArgs e)
    {
        if (!_initDone) return;
        _app.SavePreferences(_app.Preferences with
        {
            ExcludeFromCapture = ExcludeCaptureToggle.IsOn,
            FullscreenGuard = FullscreenGuardToggle.IsOn
        });
    }
}
