using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Auther.App.Windows.Settings;

public sealed partial class DictationSection : UserControl
{
    private readonly App _app;

    public DictationSection(App app)
    {
        _app = app;
        InitializeComponent();
        DictationVocabBox.Text = _app.Preferences.DictationCustomWords;
        RefreshVocab();
    }

    private void RefreshVocab()
    {
        var corrections = _app.Database.LoadCorrections();
        VocabList.ItemsSource = corrections.Count == 0
            ? new List<string> { "No learned corrections yet — edit dictated text to teach Auther automatically." }
            : corrections.Select(c => $"{c.Misheard} → {c.Corrected} ({c.HitCount}x)").ToList();
    }

    private void OnSaveDictationVocabClicked(object sender, RoutedEventArgs e)
    {
        var words = string.Join(", ", DictationVocabBox.Text
            .Split(new[] { ',', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase));
        _app.SavePreferences(_app.Preferences with { DictationCustomWords = words });
        DictationVocabStatusText.Text = words.Length == 0 ? "Custom vocabulary cleared." : "Saved — will bias the next dictation.";
    }
}
