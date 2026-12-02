using Microsoft.UI.Xaml.Controls;

namespace Auther.App.Windows.Settings;

public sealed partial class LanguageSection : UserControl
{
    private readonly App _app;
    private bool _initDone;

    public LanguageSection(App app)
    {
        _app = app;
        InitializeComponent();
        _initDone = false;
        var lang = _app.OneBrain.AudioConfig.Language;
        var idx = LanguageCombo.Items
            .OfType<ComboBoxItem>()
            .Select((item, i) => (item, i))
            .FirstOrDefault(x => (x.item.Tag as string) == lang).i;
        LanguageCombo.SelectedIndex = idx;
        LanguageStatusText.Text = string.IsNullOrEmpty(lang) ? "Active language: Auto-Detect" : $"Active language: {lang}";
        _initDone = true;
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LanguageCombo.SelectedItem is ComboBoxItem item && item.Tag is string lang)
        {
            _app.SaveAudioConfig(_app.OneBrain.AudioConfig with { Language = lang });
            LanguageStatusText.Text = string.IsNullOrEmpty(lang) ? "Active language: Auto-Detect" : $"Active language: {lang}";
            if (_initDone)
                _ = Task.Run(() => _app.LocalStt.WarmupAsync(lang));
        }
    }
}
