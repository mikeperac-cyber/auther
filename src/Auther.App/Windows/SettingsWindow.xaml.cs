using Auther.App.Shell;
using Auther.Contracts;
using Auther.Core.Mcp;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;
using Windows.UI;

namespace Auther.App.Windows;

public sealed partial class SettingsWindow : Window
{
    private readonly App _app;
    private readonly Dictionary<string, (Button Nav, StackPanel Page, string Title, string Subtitle, string Glyph, Color TileBg, Color TileFg)> _sections;

    public SettingsWindow(App app)
    {
        _app = app;
        InitializeComponent();
        TransparentBackdrop.MakeBorderlessCardWindow(this, TitleBarRegion, darkBorder: true);
        var scale = _app.Capture.GetPrimaryDisplay().ScaleFactor;
        AppWindow.Resize(new SizeInt32(TransparentBackdrop.DipToPx(900, scale), TransparentBackdrop.DipToPx(640, scale)));
        LanguageCombo.SelectedIndex = 0;

        _sections = new()
        {
            ["models"] = (NavModels, PageModels, "Models & Keys", "Connect any local or cloud OpenAI-compatible model with zero paywall.", "\uE943", Color.FromArgb(255, 215, 229, 255), Color.FromArgb(255, 27, 58, 140)),
            ["general"] = (NavGeneral, PageGeneral, "General", "Window visibility, capture exclusion, and fullscreen guard.", "\uE713", Color.FromArgb(255, 239, 228, 210), Color.FromArgb(255, 90, 61, 22)),
            ["language"] = (NavLanguage, PageLanguage, "Language", "Spoken assistant and dictation recognition language.", "\uE774", Color.FromArgb(255, 211, 240, 220), Color.FromArgb(255, 29, 90, 51)),
            ["voice"] = (NavVoice, PageVoice, "Voice", "Speech synthesis, TTS backend, and drawing sound foley.", "\uE767", Color.FromArgb(255, 227, 222, 255), Color.FromArgb(255, 43, 57, 144)),
            ["microphone"] = (NavMicrophone, PageMicrophone, "Microphone", "Audio input device and live WASAPI level test.", "\uE720", Color.FromArgb(255, 211, 240, 220), Color.FromArgb(255, 29, 90, 51)),
            ["dictation"] = (NavDictation, PageDictation, "Dictation", "Tap-or-hold voice typing with automatic correction learning.", "\uE765", Color.FromArgb(255, 255, 221, 201), Color.FromArgb(255, 138, 59, 15)),
            ["shortcuts"] = (NavShortcuts, PageShortcuts, "Shortcuts", "Global keyboard bindings active across all apps.", "\uE92E", Color.FromArgb(255, 254, 238, 199), Color.FromArgb(255, 90, 58, 0)),
            ["cursor"] = (NavCursor, PageCursor, "Cursor", "The Auther companion cursor that lives on your screen.", "\uE8B0", Color.FromArgb(255, 215, 229, 255), Color.FromArgb(255, 27, 58, 140)),
            ["mcp"] = (NavMcp, PageMcp, "Integrations & MCP", "Connect open stdio or Streamable HTTP MCP servers and Chrome Bridge.", "\uE703", Color.FromArgb(255, 251, 214, 227), Color.FromArgb(255, 122, 31, 53)),
            ["agents"] = (NavAgents, PageAgents, "Agents & Safety", "Autonomous Work Shelf guardrails and durable approval behavior.", "\uE99A", Color.FromArgb(255, 211, 240, 220), Color.FromArgb(255, 29, 90, 51))
        };

        ProfileNameBox.Text = _app.ActiveProfile.Name;
        BaseUrlBox.Text = _app.ActiveProfile.BaseUrl;
        ModelIdBox.Text = _app.ActiveProfile.ModelId;
        SafetyStatusText.Text = $"Active Safety Mode: {_app.OneBrain.SafetyMode}";
        ExcludeCaptureToggle.IsOn = _app.Preferences.ExcludeFromCapture;
        FullscreenGuardToggle.IsOn = _app.Preferences.FullscreenGuard;
        HideCursorToggle.IsOn = _app.Preferences.HideCursor;
        DictationVocabBox.Text = _app.Preferences.DictationCustomWords;
        SelectSection("models");
        _ = LoadDetectedModelsAsync();
        _voiceInitDone = true;
    }

    private readonly List<string> _detectedModelIds = new();
    private bool _populatingModels;

    private async Task LoadDetectedModelsAsync()
    {
        try
        {
            var found = await _app.LlmRouter.ProbeLocalServersAsync();
            if (found.Count == 0 || found[0].Models.Count == 0) return;
            var server = found[0];

            var profiles = server.Models
                .Select(m => new ProviderProfile { Id = "probe", Name = server.Name, Kind = server.Kind, BaseUrl = server.BaseUrl, ModelId = m })
                .ToArray();
            var capsResults = await Task.WhenAll(profiles.Select(p => _app.LlmRouter.GetCapabilitiesAsync(p)));

            var labels = new List<string>();
            _detectedModelIds.Clear();
            for (var i = 0; i < server.Models.Count; i++)
            {
                _detectedModelIds.Add(server.Models[i]);
                var caps = capsResults[i];
                var tags = new List<string>();
                if (caps.SupportsVision) tags.Add("Vision");
                if (caps.SupportsTools) tags.Add("Tools");
                if (caps.SupportsThinking) tags.Add("Fast-NoThink");
                labels.Add(tags.Count > 0 ? $"{server.Models[i]}  ·  {string.Join(" · ", tags)}" : server.Models[i]);
            }

            _populatingModels = true;
            DetectedModelsCombo.ItemsSource = labels;
            var curIdx = _detectedModelIds.FindIndex(m => m.Equals(_app.ActiveProfile.ModelId, StringComparison.OrdinalIgnoreCase));
            if (curIdx >= 0) DetectedModelsCombo.SelectedIndex = curIdx;
            _populatingModels = false;

            ProviderStatusText.Text = $"Connected to {server.Name} ({server.Models.Count} models ready — native /api/chat + auto capability detection active).";
        }
        catch { }
    }

    private void OnDetectedModelSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_populatingModels || DetectedModelsCombo.SelectedIndex < 0 || DetectedModelsCombo.SelectedIndex >= _detectedModelIds.Count)
            return;

        var chosen = _detectedModelIds[DetectedModelsCombo.SelectedIndex];
        ModelIdBox.Text = chosen;
        if (string.IsNullOrWhiteSpace(BaseUrlBox.Text))
            BaseUrlBox.Text = "http://localhost:11434/v1";
        if (string.IsNullOrWhiteSpace(ProfileNameBox.Text))
            ProfileNameBox.Text = "Ollama";

        var updated = _app.ActiveProfile with
        {
            Name = ProfileNameBox.Text.Trim(),
            Kind = BaseUrlBox.Text.Contains(":11434", StringComparison.OrdinalIgnoreCase) ? ProviderKind.Ollama : _app.ActiveProfile.Kind,
            BaseUrl = BaseUrlBox.Text.Trim(),
            ModelId = chosen
        };
        _app.Database.SaveProfile(updated);
        _app.ActiveProfile = updated;
        ProviderStatusText.Text = $"Switched active model to {chosen} (capabilities auto-detected on demand).";
        if (Auther.Core.Llm.UniversalLlmRouter.IsOllamaProfile(updated))
            _ = _app.LlmRouter.UnloadOtherOllamaModelsAsync(updated.BaseUrl, chosen);
    }

    private async void OnTestModelClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            TestModelButton.IsEnabled = false;
            var model = string.IsNullOrWhiteSpace(ModelIdBox.Text) ? _app.ActiveProfile.ModelId : ModelIdBox.Text.Trim();
            var url = string.IsNullOrWhiteSpace(BaseUrlBox.Text) ? _app.ActiveProfile.BaseUrl : BaseUrlBox.Text.Trim();
            var testProfile = _app.ActiveProfile with
            {
                ModelId = model,
                BaseUrl = url,
                Kind = url.Contains(":11434", StringComparison.OrdinalIgnoreCase) ? ProviderKind.Ollama : _app.ActiveProfile.Kind
            };

            ProviderStatusText.Text = $"Testing {model} (native fast mode)…";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var reply = new System.Text.StringBuilder();
            string? err = null;
            await foreach (var chunk in _app.LlmRouter.StreamChatAsync(
                testProfile,
                new List<Auther.Core.Llm.ChatMessage> { new Auther.Core.Llm.ChatMessage("user", "Reply with only: Ready!") },
                toolsJsonArray: null))
            {
                if (!string.IsNullOrEmpty(chunk.Error)) { err = chunk.Error; break; }
                if (!string.IsNullOrEmpty(chunk.DeltaText)) reply.Append(chunk.DeltaText);
            }
            sw.Stop();
            ProviderStatusText.Text = err is not null
                ? $"Model test failed ({model}): {err}"
                : $"✓ {model} responded in {sw.ElapsedMilliseconds} ms: \"{reply.ToString().Trim()}\"";
        }
        catch (Exception ex)
        {
            ProviderStatusText.Text = $"Test error: {ex.Message}";
        }
        finally
        {
            TestModelButton.IsEnabled = true;
        }
    }

    private void OnProviderPresetClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string tag) return;
        var (name, url, model) = tag switch
        {
            "ollama" => ("Ollama (Local)", "http://localhost:11434/v1", _detectedModelIds.Count > 0 ? Auther.Core.Llm.UniversalLlmRouter.PickBestOllamaModel(_detectedModelIds) : "qwen3.5:4b"),
            "lmstudio" => ("LM Studio (Local)", "http://localhost:1234/v1", "local-model"),
            "openai" => ("OpenAI", "https://api.openai.com/v1", "gpt-4.1"),
            "gemini" => ("Google Gemini", "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-2.5-flash"),
            "openrouter" => ("OpenRouter", "https://openrouter.ai/api/v1", "anthropic/claude-sonnet-4"),
            "groq" => ("Groq", "https://api.groq.com/openai/v1", "llama-3.3-70b-versatile"),
            _ => ("Custom Provider", "http://localhost:11434/v1", "qwen3.5:4b")
        };
        ProfileNameBox.Text = name;
        BaseUrlBox.Text = url;
        ModelIdBox.Text = model;
        ProviderStatusText.Text = $"Loaded {name} preset — paste your API key (if cloud) and click Save & Activate.";
    }

    private void OnGeneralPrefToggled(object sender, RoutedEventArgs e)
    {
        if (!_voiceInitDone) return;
        _app.SavePreferences(_app.Preferences with
        {
            ExcludeFromCapture = ExcludeCaptureToggle.IsOn,
            FullscreenGuard = FullscreenGuardToggle.IsOn
        });
    }

    private bool _voiceInitDone;

    private void LoadVoiceOptions()
    {
        _voiceInitDone = false;
        var cfg = _app.OneBrain.AudioConfig;

        var voices = _app.Audio.GetInstalledVoiceNames();
        var items = new List<string> { "Auto (Best Windows Voice)" };
        items.AddRange(voices);
        LocalVoiceCombo.ItemsSource = items;
        var winIdx = string.IsNullOrWhiteSpace(cfg.LocalVoiceName)
            ? 0
            : Math.Max(0, items.FindIndex(x => x.Equals(cfg.LocalVoiceName, StringComparison.OrdinalIgnoreCase)));
        LocalVoiceCombo.SelectedIndex = winIdx;

        SpeechRateSlider.Value = Math.Clamp(Math.Round(cfg.SpeechRate * 100.0), 75, 145);
        SpeechRateLabel.Text = $"Speaking Speed: {cfg.SpeechRate:0.00}x";
        FoleyToggle.IsOn = cfg.DrawingFoleyEnabled;

        TtsBaseUrlBox.Text = cfg.TtsBaseUrl;
        TtsModelBox.Text = cfg.TtsModel;
        VoiceStyleBox.Text = cfg.VoiceStylePrompt;
        ElevenLabsModelCombo.SelectedIndex = cfg.ElevenLabsModel.Contains("multilingual", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        UpdateVoiceEngineStatusUi(_app.Audio.VoiceEngineStatus, _app.Audio.IsLocalNeuralReady);
        _app.Audio.VoiceEngineStatusChanged += OnVoiceEngineStatusChanged;
        Closed += (_, _) =>
        {
            _app.Audio.VoiceEngineStatusChanged -= OnVoiceEngineStatusChanged;
            StopMicTest();
        };

        _voiceInitDone = true;
        RenderVoiceStudioUi();
    }

    private void OnVoiceEngineStatusChanged(object? sender, string status)
    {
        DispatcherQueue.TryEnqueue(() => UpdateVoiceEngineStatusUi(status, _app.Audio.IsLocalNeuralReady));
    }

    private void UpdateVoiceEngineStatusUi(string status, bool ready)
    {
        if (VoiceEngineStatusText is null) return;
        VoiceEngineStatusText.Text = status;
        VoiceEngineDot.Fill = new SolidColorBrush(ready
            ? Color.FromArgb(255, 34, 197, 94)
            : Color.FromArgb(255, 245, 158, 11));
    }

    private void OnVoiceEngineClicked(object sender, RoutedEventArgs e)
    {
        if (!_voiceInitDone || sender is not Button btn || btn.Tag is not string tag) return;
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
        VoiceCardsSection.Visibility = backend == TtsBackend.WindowsSpeech ? Visibility.Collapsed : Visibility.Visible;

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
            var accent = ParseHex(opt.AccentHex);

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
                Background = new SolidColorBrush(Color.FromArgb(46, accent.R, accent.G, accent.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(135, accent.R, accent.G, accent.B)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = opt.DisplayName[..1].ToUpperInvariant(),
                    Foreground = new SolidColorBrush(accent),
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
        if (!_voiceInitDone) return;
        var voice = LocalVoiceCombo.SelectedIndex > 0 ? LocalVoiceCombo.SelectedItem as string ?? "" : "";
        _app.SaveAudioConfig(_app.OneBrain.AudioConfig with { LocalVoiceName = voice });
    }

    private void OnSaveCloudVoiceClicked(object sender, RoutedEventArgs e)
    {
        var cfg = _app.OneBrain.AudioConfig;
        if (cfg.TtsBackend == TtsBackend.ElevenLabs)
        {
            if (!string.IsNullOrWhiteSpace(ElevenLabsKeyBox.Password))
                _app.Secrets.SaveSecret("audio:elevenlabs", ElevenLabsKeyBox.Password.Trim());

            var model = (ElevenLabsModelCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "eleven_flash_v2_5";
            var customId = ElevenLabsCustomVoiceBox.Text.Trim();
            cfg = cfg with
            {
                ElevenLabsModel = model,
                ElevenLabsVoiceId = string.IsNullOrWhiteSpace(customId) ? cfg.ElevenLabsVoiceId : customId
            };
            _app.SaveAudioConfig(cfg);
            ElevenLabsStatusText.Text = "Saved ElevenLabs settings securely to Credential Manager.";
        }
        else if (cfg.TtsBackend == TtsBackend.OpenAiCompatible)
        {
            if (!string.IsNullOrWhiteSpace(OpenAiTtsKeyBox.Password))
                _app.Secrets.SaveSecret("audio:tts", OpenAiTtsKeyBox.Password.Trim());

            cfg = cfg with
            {
                TtsBaseUrl = string.IsNullOrWhiteSpace(TtsBaseUrlBox.Text) ? "https://api.openai.com/v1" : TtsBaseUrlBox.Text.Trim(),
                TtsModel = string.IsNullOrWhiteSpace(TtsModelBox.Text) ? "gpt-4o-mini-tts" : TtsModelBox.Text.Trim(),
                VoiceStylePrompt = VoiceStyleBox.Text.Trim()
            };
            _app.SaveAudioConfig(cfg);
            OpenAiTtsStatusText.Text = "Saved endpoint & API key securely.";
        }
        RenderVoiceStudioUi();
    }

    private void OnSpeechRateChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        var rate = Math.Round(e.NewValue / 100.0, 2);
        if (SpeechRateLabel is not null)
            SpeechRateLabel.Text = $"Speaking Speed: {rate:0.00}x";
        if (_voiceInitDone)
            _app.SaveAudioConfig(_app.OneBrain.AudioConfig with { SpeechRate = rate });
    }

    public void OpenSection(string key) => SelectSection(key);

    private void OnIntegrationFilterChanged(object sender, TextChangedEventArgs e) => RenderIntegrationsList();

    private void OnIntegrationCategoryChanged(object sender, SelectionChangedEventArgs e) => RenderIntegrationsList();

    private void RenderIntegrationsList()
    {
        if (IntegrationsHostPanel is null) return;
        var query = IntegrationSearchBox?.Text;
        var category = IntegrationCategoryCombo?.SelectedItem as string;
        var matches = IntegrationCatalog.Search(query, category);
        var connectedIds = _app.Database.LoadMcpServers().Where(s => s.Enabled).Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        IntegrationCountText.Text = $"Showing {matches.Count} of {IntegrationCatalog.All.Count} apps";
        ConnectedAppsBadge.Text = $"{connectedIds.Count} connected";
        IntegrationsHostPanel.Children.Clear();

        foreach (var item in matches.Take(60))
        {
            var isConnected = connectedIds.Contains(item.Id);
            var accent = ParseHex(item.AccentHex);

            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 31, 31, 36)),
                BorderBrush = new SolidColorBrush(isConnected ? Color.FromArgb(255, 34, 197, 94) : Color.FromArgb(255, 44, 44, 52)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 10, 12, 10)
            };

            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var badge = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(Color.FromArgb(42, accent.R, accent.G, accent.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(110, accent.R, accent.G, accent.B)),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = item.BadgeText,
                    Foreground = new SolidColorBrush(accent),
                    FontSize = 11.5,
                    FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(badge, 0);
            row.Children.Add(badge);

            var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            titleRow.Children.Add(new TextBlock
            {
                Text = item.Name,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 245, 245, 247)),
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            });
            titleRow.Children.Add(new TextBlock
            {
                Text = $"· {item.Category} ({item.Transport.ToUpperInvariant()})",
                Foreground = new SolidColorBrush(Color.FromArgb(255, 130, 130, 142)),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            });
            info.Children.Add(titleRow);
            info.Children.Add(new TextBlock
            {
                Text = item.Description,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 154, 154, 165)),
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(info, 1);
            row.Children.Add(info);

            var actionBtn = new Button
            {
                Content = isConnected ? "Connected ✓" : "Connect",
                Padding = new Thickness(12, 5, 12, 5),
                CornerRadius = new CornerRadius(12),
                FontSize = 11.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Background = new SolidColorBrush(isConnected ? Color.FromArgb(40, 34, 197, 94) : Color.FromArgb(35, 144, 184, 255)),
                Foreground = new SolidColorBrush(isConnected ? Color.FromArgb(255, 134, 239, 172) : Color.FromArgb(255, 215, 229, 255)),
                BorderBrush = new SolidColorBrush(isConnected ? Color.FromArgb(120, 34, 197, 94) : Color.FromArgb(90, 144, 184, 255)),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center
            };
            actionBtn.Click += async (_, _) =>
            {
                try
                {
                    var cfg = IntegrationCatalog.ToMcpServerConfig(item) with { Enabled = !isConnected };
                    _app.Database.SaveMcpServer(cfg);
                    McpStatusText.Text = !isConnected
                        ? $"Connected {item.Name} ({string.Join(", ", item.Capabilities)}) for Voice & Background Agents."
                        : $"Disconnected {item.Name}.";
                    RenderIntegrationsList();
                    _ = await _app.Mcp.RefreshToolsAsync();
                }
                catch { }
            };
            Grid.SetColumn(actionBtn, 2);
            row.Children.Add(actionBtn);

            card.Child = row;
            IntegrationsHostPanel.Children.Add(card);
        }
    }

    private static Color ParseHex(string hex)
    {
        var c = (hex ?? "#90B8FF").TrimStart('#');
        if (c.Length == 6)
            return Color.FromArgb(255, Convert.ToByte(c[0..2], 16), Convert.ToByte(c[2..4], 16), Convert.ToByte(c[4..6], 16));
        return Color.FromArgb(255, 144, 184, 255);
    }

    private bool _testingMic;

    private void LoadMicDevices()
    {
        var names = new List<string>();
        try
        {
            for (var i = 0; i < NAudio.Wave.WaveInEvent.DeviceCount; i++)
                names.Add(NAudio.Wave.WaveInEvent.GetCapabilities(i).ProductName);
        }
        catch { }
        if (names.Count == 0) names.Add("Default System Microphone");
        MicDeviceCombo.ItemsSource = names;
        var savedIdx = Math.Clamp(_app.OneBrain.AudioConfig.MicDeviceIndex, 0, names.Count - 1);
        MicDeviceCombo.SelectedIndex = savedIdx;

        var cfg = _app.OneBrain.AudioConfig;
        PreferLocalWhisperToggle.IsOn = cfg.PreferLocalWhisperStt;
        SttBaseUrlBox.Text = cfg.SttBaseUrl;
        SttModelBox.Text = cfg.SttModel;
        UpdateSttStatusUi(_app.LocalStt.Status, _app.LocalStt.IsReady);
        EventHandler<string> onSttStatus = (_, s) => DispatcherQueue.TryEnqueue(() => UpdateSttStatusUi(s, _app.LocalStt.IsReady));
        _app.LocalStt.StatusChanged += onSttStatus;
        Closed += (_, _) => _app.LocalStt.StatusChanged -= onSttStatus;
    }

    private void UpdateSttStatusUi(string status, bool ready)
    {
        if (SttStatusText is null) return;
        SttStatusText.Text = status;
        SttStatusDot.Fill = new SolidColorBrush(ready
            ? Color.FromArgb(255, 34, 197, 94)
            : Color.FromArgb(255, 245, 158, 11));
    }

    private void OnMicDeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_voiceInitDone || MicDeviceCombo.SelectedIndex < 0) return;
        _app.SaveAudioConfig(_app.OneBrain.AudioConfig with { MicDeviceIndex = MicDeviceCombo.SelectedIndex });
    }

    private void OnPreferLocalWhisperToggled(object sender, RoutedEventArgs e)
    {
        if (!_voiceInitDone) return;
        _app.SaveAudioConfig(_app.OneBrain.AudioConfig with { PreferLocalWhisperStt = PreferLocalWhisperToggle.IsOn });
    }

    private void OnSaveSttConfigClicked(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(SttApiKeyBox.Password))
            _app.Secrets.SaveSecret("audio:stt", SttApiKeyBox.Password.Trim());

        _app.SaveAudioConfig(_app.OneBrain.AudioConfig with
        {
            SttBaseUrl = string.IsNullOrWhiteSpace(SttBaseUrlBox.Text) ? "https://api.openai.com/v1" : SttBaseUrlBox.Text.Trim(),
            SttModel = string.IsNullOrWhiteSpace(SttModelBox.Text) ? "whisper-1" : SttModelBox.Text.Trim(),
            PreferLocalWhisperStt = PreferLocalWhisperToggle.IsOn
        });
        SttSaveStatusText.Text = "Saved STT configuration securely.";
    }

    private async void OnTestTranscribeClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            StopMicTest();
            TestTranscribeButton.IsEnabled = false;
            TranscribeTestResultText.Text = "Listening for 3 seconds — speak clearly now…";
            _app.Audio.MicLevelChanged += OnMicLevelChanged;
            _app.Audio.StartRecording();
            await Task.Delay(3200);
            var wav = _app.Audio.StopRecordingWav();
            _app.Audio.MicLevelChanged -= OnMicLevelChanged;
            MicLevelBar.Value = 0;

            TranscribeTestResultText.Text = "Transcribing with Local Whisper…";
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var text = await _app.Dictation.TranscribeWavAsync(wav, _app.OneBrain.AudioConfig);
            sw.Stop();
            TranscribeTestResultText.Text = string.IsNullOrWhiteSpace(text)
                ? $"No clear speech heard ({sw.ElapsedMilliseconds} ms). Try selecting another microphone above."
                : $"Heard ({sw.ElapsedMilliseconds} ms): \"{text}\"";
        }
        catch (Exception ex)
        {
            TranscribeTestResultText.Text = $"Transcription error: {ex.Message}";
        }
        finally
        {
            TestTranscribeButton.IsEnabled = true;
        }
    }

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (LanguageCombo.SelectedItem is ComboBoxItem item && item.Tag is string lang)
        {
            _app.SaveAudioConfig(_app.OneBrain.AudioConfig with { Language = lang });
            if (LanguageStatusText is not null)
                LanguageStatusText.Text = string.IsNullOrEmpty(lang) ? "Active language: Auto-Detect" : $"Active language: {lang}";
            if (_voiceInitDone)
                _ = Task.Run(() => _app.LocalStt.WarmupAsync(lang));
        }
    }

    private void OnToggleMicTestClicked(object sender, RoutedEventArgs e)
    {
        if (!_testingMic)
        {
            _testingMic = true;
            TestMicButton.Content = "Stop Test";
            _app.Audio.MicLevelChanged += OnMicLevelChanged;
            _app.Audio.StartRecording();
        }
        else
        {
            StopMicTest();
        }
    }

    private void StopMicTest()
    {
        if (!_testingMic) return;
        _testingMic = false;
        TestMicButton.Content = "Test Microphone";
        _app.Audio.MicLevelChanged -= OnMicLevelChanged;
        _app.Audio.StopRecordingWav();
        MicLevelBar.Value = 0;
    }

    private void OnMicLevelChanged(object? sender, float rms)
    {
        DispatcherQueue.TryEnqueue(() => MicLevelBar.Value = Math.Clamp(rms * 420.0, 0, 100));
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

    private void OnSaveDictationVocabClicked(object sender, RoutedEventArgs e)
    {
        var words = string.Join(", ", DictationVocabBox.Text
            .Split(new[] { ',', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase));
        _app.SavePreferences(_app.Preferences with { DictationCustomWords = words });
        DictationVocabStatusText.Text = words.Length == 0 ? "Custom vocabulary cleared." : "Saved — will bias the next dictation.";
    }

    private void OnHideCursorToggled(object sender, RoutedEventArgs e)
    {
        _app.CompanionCursor?.SetHidden(HideCursorToggle.IsOn);
        if (_voiceInitDone)
            _app.SavePreferences(_app.Preferences with { HideCursor = HideCursorToggle.IsOn });
    }

    private readonly HashSet<string> _lazyLoadedSections = new(StringComparer.Ordinal);

    private void EnsureSectionLoaded(string key)
    {
        if (!_lazyLoadedSections.Add(key)) return;
        switch (key)
        {
            case "voice": LoadVoiceOptions(); break;
            case "microphone": LoadMicDevices(); break;
            case "dictation": RefreshVocab(); break;
            case "mcp":
                IntegrationCategoryCombo.ItemsSource = IntegrationCatalog.Categories;
                IntegrationCategoryCombo.SelectedIndex = 0;
                RenderIntegrationsList();
                break;
        }
    }

    private void SelectSection(string key)
    {
        if (!_sections.TryGetValue(key, out var active)) return;
        EnsureSectionLoaded(key);
        foreach (var (k, item) in _sections)
        {
            var isSelected = k == key;
            item.Page.Visibility = isSelected ? Visibility.Visible : Visibility.Collapsed;
            item.Nav.Background = new SolidColorBrush(isSelected ? Color.FromArgb(255, 35, 35, 40) : Color.FromArgb(0, 0, 0, 0));
            item.Nav.BorderBrush = new SolidColorBrush(isSelected ? Color.FromArgb(255, 52, 52, 60) : Color.FromArgb(0, 0, 0, 0));
            item.Nav.Foreground = new SolidColorBrush(isSelected ? Color.FromArgb(255, 245, 245, 247) : Color.FromArgb(255, 175, 175, 185));
        }

        HeaderTitle.Text = active.Title;
        HeaderSubtitle.Text = active.Subtitle;
        HeaderIconTile.Background = new SolidColorBrush(active.TileBg);
        HeaderIconGlyph.Glyph = active.Glyph;
        HeaderIconGlyph.Foreground = new SolidColorBrush(active.TileFg);
    }

    private void OnNavClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string key)
            SelectSection(key);
    }

    private void OnDotGridSizeChanged(object sender, SizeChangedEventArgs e) =>
        DotGridHelper.Render(DotGridCanvas, e.NewSize.Width, e.NewSize.Height);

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
                if (_voiceInitDone)
                    _app.SavePreferences(_app.Preferences with { CursorColorHex = hex });
            }
        }
    }

    private void OnFoleyToggled(object sender, RoutedEventArgs e)
    {
        _app.Foley.Enabled = FoleyToggle.IsOn;
        if (_voiceInitDone)
            _app.SaveAudioConfig(_app.OneBrain.AudioConfig with { DrawingFoleyEnabled = FoleyToggle.IsOn });
    }

    private void OnSafetyPresetClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag && Enum.TryParse<SafetyMode>(tag, out var mode))
        {
            _app.OneBrain.SafetyMode = mode;
            SafetyStatusText.Text = $"Active Safety Mode: {mode}";
        }
    }

    private void RefreshVocab()
    {
        var corrections = _app.Database.LoadCorrections();
        VocabList.ItemsSource = corrections.Count == 0
            ? new List<string> { "No learned corrections yet — edit dictated text to teach Auther automatically." }
            : corrections.Select(c => $"{c.Misheard} → {c.Corrected} ({c.HitCount}x)").ToList();
    }

    private void OnSaveProfileClicked(object sender, RoutedEventArgs e)
    {
        var id = ProfileNameBox.Text.Trim().ToLowerInvariant().Replace(" ", "-");
        if (string.IsNullOrWhiteSpace(id)) id = "custom-profile";

        var baseUrl = BaseUrlBox.Text.Trim();
        var kind = baseUrl.Contains(":11434", StringComparison.OrdinalIgnoreCase) ? ProviderKind.Ollama
            : baseUrl.Contains(":1234", StringComparison.OrdinalIgnoreCase) ? ProviderKind.LmStudio
            : baseUrl.Contains("generativelanguage.googleapis", StringComparison.OrdinalIgnoreCase) ? ProviderKind.Gemini
            : baseUrl.Contains("openrouter.ai", StringComparison.OrdinalIgnoreCase) ? ProviderKind.OpenRouter
            : ProviderKind.OpenAiCompatible;

        var profile = new ProviderProfile
        {
            Id = id,
            Name = string.IsNullOrWhiteSpace(ProfileNameBox.Text) ? "Custom Profile" : ProfileNameBox.Text.Trim(),
            Kind = kind,
            BaseUrl = baseUrl,
            ModelId = ModelIdBox.Text.Trim(),
            SupportsNativeTools = true,
            SupportsVision = true
        };
        _app.Database.SaveProfile(profile);
        if (!string.IsNullOrWhiteSpace(ApiKeyBox.Password))
            _app.Secrets.SaveSecret(profile.SecretKeyId, ApiKeyBox.Password);

        _app.ActiveProfile = profile;
        ProviderStatusText.Text = $"Activated '{profile.Name}' ({profile.ModelId}). API key saved to Windows Credential Manager.";
        if (Auther.Core.Llm.UniversalLlmRouter.IsOllamaProfile(profile))
            _ = _app.LlmRouter.UnloadOtherOllamaModelsAsync(profile.BaseUrl, profile.ModelId);
    }

    private async void OnProbeLocalClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            ProviderStatusText.Text = "Probing Ollama (11434), LM Studio (1234), llama.cpp (8080)...";
            var found = await _app.LlmRouter.ProbeLocalServersAsync();
            if (found.Count == 0)
            {
                ProviderStatusText.Text = "No local OpenAI-compatible servers responded.";
                return;
            }
            var first = found[0];
            ProfileNameBox.Text = first.Name;
            BaseUrlBox.Text = first.BaseUrl;
            if (first.Models.Count > 0)
                ModelIdBox.Text = Auther.Core.Llm.UniversalLlmRouter.PickBestOllamaModel(first.Models);
            await LoadDetectedModelsAsync();
        }
        catch (Exception ex) { ProviderStatusText.Text = $"Probe error: {ex.Message}"; }
    }

    private async void OnAddMcpClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            var name = McpNameBox.Text.Trim();
            var endpoint = McpEndpointBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(endpoint)) return;

            var transport = endpoint.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? "http" : "stdio";
            var cfg = new McpServerConfig(
                Id: name.ToLowerInvariant().Replace(" ", "-"),
                Name: name,
                Transport: transport,
                EndpointOrCommand: endpoint,
                Args: [],
                Env: new Dictionary<string, string>(),
                Enabled: true);
            _app.Database.SaveMcpServer(cfg);
            var tools = await _app.Mcp.RefreshToolsAsync();
            McpStatusText.Text = $"Connected '{name}' ({transport}). Cached MCP tools: {tools.Count}.";
        }
        catch (Exception ex) { McpStatusText.Text = $"MCP error: {ex.Message}"; }
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e)
    {
        StopMicTest();
        Close();
    }
}
