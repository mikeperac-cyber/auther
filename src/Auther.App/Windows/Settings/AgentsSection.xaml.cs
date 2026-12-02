using Auther.Contracts;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Auther.App.Windows.Settings;

public sealed partial class AgentsSection : UserControl
{
    private readonly App _app;

    public AgentsSection(App app)
    {
        _app = app;
        InitializeComponent();
        SafetyStatusText.Text = $"Active Safety Mode: {_app.OneBrain.SafetyMode}";
    }

    private void OnSafetyPresetClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag && Enum.TryParse<SafetyMode>(tag, out var mode))
        {
            _app.OneBrain.SafetyMode = mode;
            SafetyStatusText.Text = $"Active Safety Mode: {mode}";
        }
    }
}
