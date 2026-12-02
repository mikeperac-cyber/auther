using Auther.App.Shell;
using Auther.App.Windows.Settings;
using Auther.Platform;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace Auther.App.Windows;

public sealed partial class SettingsWindow : Window
{
    private readonly App _app;
    private readonly Dictionary<string, (Button Nav, SettingsSectionDescriptor Descriptor)> _sections;
    private readonly Dictionary<string, UserControl> _loadedSections = new(StringComparer.Ordinal);

    private static readonly SettingsSectionDescriptor[] SectionCatalog =
    [
        new("models", "Models & Keys", "Connect any local or cloud OpenAI-compatible model with zero paywall.", "\uE943", "#D7E5FF", "#1B3A8C", _ => new ModelsSection(_)),
        new("general", "General", "Window visibility, capture exclusion, and fullscreen guard.", "\uE713", "#EFE4D2", "#5A3D16", _ => new GeneralSection(_)),
        new("language", "Language", "Spoken assistant and dictation recognition language.", "\uE774", "#D3F0DC", "#1D5A33", _ => new LanguageSection(_)),
        new("voice", "Voice", "Speech synthesis, TTS backend, and drawing sound foley.", "\uE767", "#E3DEFF", "#2B3990", _ => new VoiceSection(_)),
        new("microphone", "Microphone", "Audio input device and live WASAPI level test.", "\uE720", "#D3F0DC", "#1D5A33", _ => new MicrophoneSection(_)),
        new("dictation", "Dictation", "Tap-or-hold voice typing with automatic correction learning.", "\uE765", "#FFDDC9", "#8A3B0F", _ => new DictationSection(_)),
        new("shortcuts", "Shortcuts", "Global keyboard bindings active across all apps.", "\uE92E", "#FEEEC7", "#5A3A00", _ => new ShortcutsSection()),
        new("cursor", "Cursor", "The Auther companion cursor that lives on your screen.", "\uE8B0", "#D7E5FF", "#1B3A8C", _ => new CursorSection(_)),
        new("mcp", "Integrations & MCP", "Connect open stdio or Streamable HTTP MCP servers and Chrome Bridge.", "\uE703", "#FBD6E3", "#7A1F35", _ => new McpSection(_)),
        new("agents", "Agents & Safety", "Autonomous Work Shelf guardrails and durable approval behavior.", "\uE99A", "#D3F0DC", "#1D5A33", _ => new AgentsSection(_)),
    ];

    public SettingsWindow(App app)
    {
        _app = app;
        InitializeComponent();
        TransparentBackdrop.MakeBorderlessCardWindow(this, TitleBarRegion, darkBorder: true);
        var scale = _app.Capture.GetPrimaryDisplay().ScaleFactor;
        AppWindow.Resize(new SizeInt32(TransparentBackdrop.DipToPx(900, scale), TransparentBackdrop.DipToPx(640, scale)));
        Win32WindowHelper.EnableCaptionDrag(
            WindowNative.GetWindowHandle(this),
            TransparentBackdrop.DipToPx(48, scale),
            TransparentBackdrop.DipToPx(180, scale));

        _sections = SectionCatalog.ToDictionary(
            d => d.Key,
            d => (GetNavButton(d.Key), d),
            StringComparer.Ordinal);

        SelectSection("models");
    }

    private Button GetNavButton(string key) => key switch
    {
        "models" => NavModels,
        "general" => NavGeneral,
        "language" => NavLanguage,
        "voice" => NavVoice,
        "microphone" => NavMicrophone,
        "dictation" => NavDictation,
        "shortcuts" => NavShortcuts,
        "cursor" => NavCursor,
        "mcp" => NavMcp,
        "agents" => NavAgents,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown settings section")
    };

    private UserControl EnsureSectionLoaded(string key)
    {
        if (_loadedSections.TryGetValue(key, out var existing)) return existing;
        var control = _sections[key].Descriptor.Create(_app);
        _loadedSections[key] = control;
        SectionHost.Children.Add(control);
        control.Visibility = Visibility.Collapsed;
        return control;
    }

    private void SelectSection(string key)
    {
        if (!_sections.TryGetValue(key, out var active)) return;
        var control = EnsureSectionLoaded(key);

        foreach (var (k, loaded) in _loadedSections)
            loaded.Visibility = k == key ? Visibility.Visible : Visibility.Collapsed;

        foreach (var (k, item) in _sections)
        {
            var isSelected = k == key;
            item.Nav.Background = new SolidColorBrush(isSelected ? Color.FromArgb(255, 35, 35, 40) : Color.FromArgb(0, 0, 0, 0));
            item.Nav.BorderBrush = new SolidColorBrush(isSelected ? Color.FromArgb(255, 52, 52, 60) : Color.FromArgb(0, 0, 0, 0));
            item.Nav.Foreground = new SolidColorBrush(isSelected ? Color.FromArgb(255, 245, 245, 247) : Color.FromArgb(255, 175, 175, 185));
        }

        var d = active.Descriptor;
        HeaderTitle.Text = d.Title;
        HeaderSubtitle.Text = d.Subtitle;
        HeaderIconTile.Background = UiColors.Brush(d.TileBg);
        HeaderIconGlyph.Glyph = d.Glyph;
        HeaderIconGlyph.Foreground = UiColors.Brush(d.TileFg);
        control.Visibility = Visibility.Visible;
    }

    private void OnNavClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string key)
            SelectSection(key);
    }

    public void OpenSection(string key) => SelectSection(key);

    private void OnDotGridSizeChanged(object sender, SizeChangedEventArgs e) =>
        DotGridHelper.Render(DotGridCanvas, e.NewSize.Width, e.NewSize.Height);

    private void OnCloseClicked(object sender, RoutedEventArgs e) => Close();
}
