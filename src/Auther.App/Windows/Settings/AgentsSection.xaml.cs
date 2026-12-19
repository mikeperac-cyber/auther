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
        // The notch's safety chip can change the mode too; keep this status in step with it.
        _app.SafetyModeChanged += OnSafetyModeChanged;
        Unloaded += (_, _) => _app.SafetyModeChanged -= OnSafetyModeChanged;
    }

    private void OnSafetyModeChanged(object? sender, SafetyMode mode) =>
        DispatcherQueue.TryEnqueue(() => SafetyStatusText.Text = $"Active Safety Mode: {mode}");

    private void OnSafetyPresetClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag && Enum.TryParse<SafetyMode>(tag, out var mode))
        {
            _app.SetSafetyMode(mode);
        }
    }
}
