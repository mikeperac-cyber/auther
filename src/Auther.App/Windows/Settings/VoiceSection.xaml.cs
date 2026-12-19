using Auther.App.Shell;
using Auther.Contracts;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Auther.App.Windows.Settings;

public sealed partial class VoiceSection : UserControl
{
    private readonly App _app;
    private bool _initDone;
    private EventHandler<string>? _onVoiceEngineStatus;

    public VoiceSection(App app)
    {
        _app = app;
        InitializeComponent();
        _initDone = false;
        LoadVoiceOptions();
        Unloaded += (_, _) =>
        {
            if (_onVoiceEngineStatus is not null)
                _app.Audio.VoiceEngineStatusChanged -= _onVoiceEngineStatus;
        };
        _initDone = true;
    }

    private void LoadVoiceOptions()
    {
        var cfg = _app.OneBrain.AudioConfig;

        var voices = _app.Audio.GetInstalledVoiceNames();
        var items = new List<string> { "Auto (Best Windows Voice)" };
        items.AddRange(voices);
        LocalVoiceCombo.ItemsSource = items;
        var winIdx = string.IsNullOrWhiteSpace(cfg.LocalVoiceName)
            ? 0
            : Math.Max(0, items.FindIndex(x => x.Equals(cfg.LocalVoiceName, StringComparison.OrdinalIgnoreCase)));
        LocalVoiceCombo.SelectedIndex = winIdx;

        SpeechRateSlider.Value = Math.Clamp(Math.Round(cfg.SpeechRate * 100.0), 75, 150);
        var speakers = new List<string> { "Windows default" };
        for (var i = 0; i < NAudio.Wave.WaveOut.DeviceCount; i++)
            speakers.Add(NAudio.Wave.WaveOut.GetCapabilities(i).ProductName);
        OutputDeviceCombo.ItemsSource = speakers;
        OutputDeviceCombo.SelectedIndex = cfg.OutputDeviceIndex + 1 < speakers.Count ? Math.Max(0, cfg.OutputDeviceIndex + 1) : 0;
        CaptionsToggle.IsOn = _app.Preferences?.CaptionsEnabled == true;
        SpeechRateLabel.Text = $"Speaking Speed: {cfg.SpeechRate:0.00}x";
        FoleyToggle.IsOn = cfg.DrawingFoleyEnabled;

        TtsBaseUrlBox.Text = cfg.TtsBaseUrl;
        TtsModelBox.Text = cfg.TtsModel;
        TtsVoiceIdBox.Text = cfg.TtsVoice;
        VoiceStyleBox.Text = cfg.VoiceStylePrompt;
        ElevenLabsModelCombo.SelectedIndex = cfg.ElevenLabsModel.Contains("multilingual", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        UpdateVoiceEngineStatusUi(_app.Audio.VoiceEngineStatus, _app.Audio.IsLocalNeuralReady);
        _onVoiceEngineStatus = (_, s) => DispatcherQueue.TryEnqueue(() => UpdateVoiceEngineStatusUi(s, _app.Audio.IsLocalNeuralReady));
        _app.Audio.VoiceEngineStatusChanged += _onVoiceEngineStatus;

        RenderVoiceStudioUi();
    }

    private void UpdateVoiceEngineStatusUi(string status, bool ready)
    {
        VoiceEngineStatusText.Text = status;
        VoiceEngineDot.Fill = new SolidColorBrush(ready
            ? Color.FromArgb(255, 34, 197, 94)
            : Color.FromArgb(255, 245, 158, 11));
    }

    private void OnVoiceEngineClicked(object sender, RoutedEventArgs e)
    {
        if (!_initDone || sender is not Button btn || btn.Tag is not string tag) return;
        if (!Enum.TryParse<TtsBackend>(tag, out var backend)) return;

        _app.SaveAudioConfig(_app.OneBrain.AudioConfig with { TtsBackend = backend });
        RenderVoiceStudioUi();
        if (backend == TtsBackend.KokoroLocalNeural && !_app.Audio.IsLocalNeuralReady)
            _ = Task.Run(() => _app.Audio.WarmupLocalNeuralAsync());
    }

    private void RenderVoiceStudioUi()
    {
        var cfg = _app.OneBrain.AudioConfig;
        var backend = cfg.TtsBackend;

        StyleEngineButton(EngineBtnKokoro, backend == TtsBackend.KokoroLocalNeural);
        StyleEngineButton(EngineBtnEdge, backend == TtsBackend.EdgeNeural);
        StyleEngineButton(EngineBtnElevenLabs, backend == TtsBackend.ElevenLabs);
        StyleEngineButton(EngineBtnOpenAi, backend == TtsBackend.OpenAiCompatible);
        StyleEngineButton(EngineBtnWindows, backend == TtsBackend.WindowsSpeech);

        ElevenLabsConfigCard.Visibility = backend == TtsBackend.ElevenLabs ? Visibility.Visible : Visibility.Collapsed;
        OpenAiVoiceConfigCard.Visibility = backend == TtsBackend.OpenAiCompatible ? Visibility.Visible : Visibility.Collapsed;
        WindowsVoiceCard.Visibility = backend == TtsBackend.WindowsSpeech ? Visibility.Visible : Visibility.Collapsed;
        // DashScope uses its own voice IDs — the OpenAI catalog cards don't apply.
        var dashScopeTts = backend == TtsBackend.OpenAiCompatible &&
            (cfg.TtsBaseUrl.Contains("aliyuncs.com", StringComparison.OrdinalIgnoreCase) ||
             cfg.TtsBaseUrl.Contains("dashscope", StringComparison.OrdinalIgnoreCase) ||
             cfg.TtsBaseUrl.Contains("qwencloudapi.com", StringComparison.OrdinalIgnoreCase) ||
             cfg.TtsBaseUrl.Contains("maas.", StringComparison.OrdinalIgnoreCase));
        VoiceCardsSection.Visibility = (backend == TtsBackend.WindowsSpeech || dashScopeTts)
            ? Visibility.Collapsed
            : Visibility.Visible;

        if (backend == TtsBackend.WindowsSpeech) return;

        var options = VoiceCatalog.GetForBackend(backend);
        var activeId = backend switch
        {
            TtsBackend.KokoroLocalNeural => cfg.KokoroVoiceId,
            TtsBackend.EdgeNeural => cfg.EdgeVoiceId,
            TtsBackend.ElevenLabs => cfg.ElevenLabsVoiceId,
            TtsBackend.OpenAiCompatible => cfg.TtsVoice,
            _ => ""
        };
        var activeOpt = VoiceCatalog.Find(backend, activeId) ?? options.FirstOrDefault();
        ActiveVoiceBadge.Text = activeOpt is not null ? $"Active: {activeOpt.DisplayName}" : $"Active: {activeId}";

        VoiceCardsGrid.Children.Clear();
        VoiceCardsGrid.RowDefinitions.Clear();

        var rows = (options.Count + 1) / 2;
        for (var r = 0; r < rows; r++)
            VoiceCardsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (var i = 0; i < options.Count; i++)
        {
            var opt = options[i];
            var isSelected = opt.Id.Equals(activeId, StringComparison.OrdinalIgnoreCase);

            var card = new Border
            {
                Background = new SolidColorBrush(isSelected ? Color.FromArgb(255, 34, 38, 50) : Color.FromArgb(255, 29, 29, 34)),
                BorderBrush = new SolidColorBrush(isSelected ? Color.FromArgb(255, 144, 184, 255) : Color.FromArgb(255, 44, 44, 52)),
                BorderThickness = new Thickness(isSelected ? 1.5 : 1),
                CornerRadius = new CornerRadius(13),
                Padding = new Thickness(11, 10, 10, 10)
            };

            var layout = new Grid { ColumnSpacing = 10 };
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            layout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var avatar = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(17),
                Background = UiColors.Brush(opt.AccentHex, 46),
                BorderBrush = UiColors.Brush(opt.AccentHex, 135),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = opt.DisplayName[..1].ToUpperInvariant(),
                    Foreground = UiColors.Brush(opt.AccentHex),
                    FontSize = 13.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(avatar, 0);
            layout.Children.Add(avatar);

            var textCol = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var nameRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            nameRow.Children.Add(new TextBlock
            {
                Text = opt.DisplayName,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 245, 245, 247)),
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });
            nameRow.Children.Add(new TextBlock
            {
                Text = $"{opt.Accent} · {opt.Gender}",
                Foreground = new SolidColorBrush(Color.FromArgb(255, 134, 134, 148)),
                FontSize = 10.5,
                VerticalAlignment = VerticalAlignment.Center
            });
            textCol.Children.Add(nameRow);
            textCol.Children.Add(new TextBlock
            {
                Text = opt.Subtitle,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 160, 160, 172)),
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(textCol, 1);
            layout.Children.Add(textCol);

            var previewBtn = new Button
            {
                Width = 30,
                Height = 30,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(15),
                Background = new SolidColorBrush(isSelected ? Color.FromArgb(65, 144, 184, 255) : Color.FromArgb(255, 38, 38, 45)),
                BorderBrush = new SolidColorBrush(isSelected ? Color.FromArgb(170, 144, 184, 255) : Color.FromArgb(255, 58, 58, 68)),
                BorderThickness = new Thickness(1),
                Content = new FontIcon
                {
                    Glyph = "\uE768",
                    FontSize = 11,
                    Foreground = new SolidColorBrush(isSelected ? Color.FromArgb(255, 224, 238, 255) : Color.FromArgb(255, 212, 212, 222))
                },
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(previewBtn, $"Select & preview {opt.DisplayName}");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(previewBtn, $"Select and preview {opt.DisplayName}");
            previewBtn.Click += async (_, _) =>
            {
                try
                {
                    SelectVoiceOption(opt);
                    await PreviewVoiceAsync(opt);
                }
                catch { }
            };
            Grid.SetColumn(previewBtn, 2);
            layout.Children.Add(previewBtn);

            card.Child = layout;
            card.Tapped += (_, _) => SelectVoiceOption(opt);

            Grid.SetRow(card, i / 2);
            Grid.SetColumn(card, i % 2);
            VoiceCardsGrid.Children.Add(card);
        }
    }

    private static void StyleEngineButton(Button btn, bool active)
    {
        btn.Background = new SolidColorBrush(active ? Color.FromArgb(255, 34, 42, 60) : Color.FromArgb(255, 28, 28, 33));
        btn.BorderBrush = new SolidColorBrush(active ? Color.FromArgb(255, 144, 184, 255) : Color.FromArgb(255, 44, 44, 52));
        btn.BorderThickness = new Thickness(active ? 1.5 : 1);
        btn.Foreground = new SolidColorBrush(active ? Color.FromArgb(255, 245, 248, 255) : Color.FromArgb(255, 195, 195, 205));
    }

    private void SelectVoiceOption(VoiceOption opt)
    {
        var cfg = _app.OneBrain.AudioConfig;
        var updated = opt.Backend switch
        {
            TtsBackend.KokoroLocalNeural => cfg with { TtsBackend = TtsBackend.KokoroLocalNeural, KokoroVoiceId = opt.Id },
            TtsBackend.EdgeNeural => cfg with { TtsBackend = TtsBackend.EdgeNeural, EdgeVoiceId = opt.Id },
            TtsBackend.ElevenLabs => cfg with { TtsBackend = TtsBackend.ElevenLabs, ElevenLabsVoiceId = opt.Id },
            TtsBackend.OpenAiCompatible => cfg with { TtsBackend = TtsBackend.OpenAiCompatible, TtsVoice = opt.Id },
            _ => cfg
        };
        _app.SaveAudioConfig(updated);
        RenderVoiceStudioUi();
    }

    private async Task PreviewVoiceAsync(VoiceOption opt)
    {
        var cfg = _app.OneBrain.AudioConfig;
        var key = _app.GetActiveTtsApiKey(cfg);
        await _app.Audio.SpeakAsync(opt.SampleLine, cfg, key);
    }

    private void OnLocalVoiceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initDone) return;
        var voice = LocalVoiceCombo.SelectedIndex > 0 ? LocalVoiceCombo.SelectedItem as string ?? "" : "";
        _app.SaveAudioConfig(_app.OneBrain.AudioConfig with { LocalVoiceName = voice });
    }

    private void OnSaveCloudVoiceClicked(object sender, RoutedEventArgs e)
    {
        var cfg = _app.OneBrain.AudioConfig;
        if (cfg.TtsBackend == TtsBackend.ElevenLabs)
        {
            var keyEntered = !string.IsNullOrWhiteSpace(ElevenLabsKeyBox.Password);
            if (keyEntered)
            {
                _app.Secrets.SaveSecret("audio:elevenlabs", ElevenLabsKeyBox.Password.Trim());
                // The key now lives only in Credential Manager; keep it out of the visual tree too.
                ElevenLabsKeyBox.Password = string.Empty;
            }

            var model = (ElevenLabsModelCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "eleven_flash_v2_5";
            var customId = ElevenLabsCustomVoiceBox.Text.Trim();
            cfg = cfg with
            {
                ElevenLabsModel = model,
                ElevenLabsVoiceId = string.IsNullOrWhiteSpace(customId) ? cfg.ElevenLabsVoiceId : customId
            };
            _app.SaveAudioConfig(cfg);
            ElevenLabsStatusText.Text = keyEntered
                ? "Saved ElevenLabs settings and API key securely to Credential Manager."
                : "Saved ElevenLabs settings securely.";
        }
        else if (cfg.TtsBackend == TtsBackend.OpenAiCompatible)
        {
            var keyEntered = !string.IsNullOrWhiteSpace(OpenAiTtsKeyBox.Password);
            if (keyEntered)
            {
                _app.Secrets.SaveSecret("audio:tts", OpenAiTtsKeyBox.Password.Trim());
                OpenAiTtsKeyBox.Password = string.Empty;
            }

            cfg = cfg with
            {
                TtsBaseUrl = string.IsNullOrWhiteSpace(TtsBaseUrlBox.Text) ? "https://api.openai.com/v1" : TtsBaseUrlBox.Text.Trim(),
                TtsModel = string.IsNullOrWhiteSpace(TtsModelBox.Text) ? "gpt-4o-mini-tts" : TtsModelBox.Text.Trim(),
                TtsVoice = TtsVoiceIdBox.Text.Trim(),
                VoiceStylePrompt = VoiceStyleBox.Text.Trim()
            };
            _app.SaveAudioConfig(cfg);
            OpenAiTtsStatusText.Text = keyEntered ? "Saved endpoint & API key securely." : "Saved endpoint settings securely.";
        }
        RenderVoiceStudioUi();
    }

    private void OnSpeechRateChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        var rate = Math.Round(e.NewValue / 100.0, 2);
        SpeechRateLabel.Text = $"Speaking Speed: {rate:0.00}x";
        if (_initDone)
            _app.SaveAudioConfig(_app.OneBrain.AudioConfig with { SpeechRate = rate });
    }

    private async void OnTestVoiceClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var cfg = _app.OneBrain.AudioConfig;
            var activeId = cfg.TtsBackend switch
            {
                TtsBackend.KokoroLocalNeural => cfg.KokoroVoiceId,
                TtsBackend.EdgeNeural => cfg.EdgeVoiceId,
                TtsBackend.ElevenLabs => cfg.ElevenLabsVoiceId,
                TtsBackend.OpenAiCompatible => cfg.TtsVoice,
                _ => cfg.LocalVoiceName
            };
            var sample = VoiceCatalog.Find(cfg.TtsBackend, activeId)?.SampleLine
                ?? "Auther studio voice is ready and sounding super crisp.";
            await _app.Audio.SpeakAsync(sample, cfg, _app.GetActiveTtsApiKey(cfg));
        }
        catch { }
    }

    private void OnSpeedPresetClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && double.TryParse(tag, out var v)) SpeechRateSlider.Value = v;
    }

    private void OnOutputDeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initDone && OutputDeviceCombo.SelectedIndex >= 0)
            _app.SaveAudioConfig(_app.OneBrain.AudioConfig with { OutputDeviceIndex = OutputDeviceCombo.SelectedIndex - 1 });
    }

    private void OnTestSoundClicked(object sender, RoutedEventArgs e) => _app.Audio.PlayChime("suggestion");

    private void OnCaptionsToggled(object sender, RoutedEventArgs e)
    {
        if (_initDone && _app.Preferences is { } prefs)
            _app.SavePreferences(prefs with { CaptionsEnabled = CaptionsToggle.IsOn });
    }

    private void OnFoleyToggled(object sender, RoutedEventArgs e)
    {
        _app.Foley.Enabled = FoleyToggle.IsOn;
        if (_initDone)
            _app.SaveAudioConfig(_app.OneBrain.AudioConfig with { DrawingFoleyEnabled = FoleyToggle.IsOn });
    }
}
