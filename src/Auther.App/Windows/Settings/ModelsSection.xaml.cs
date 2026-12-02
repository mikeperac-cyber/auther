using Auther.Contracts;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Auther.App.Windows.Settings;

public sealed partial class ModelsSection : UserControl
{
    private readonly App _app;
    private readonly List<string> _detectedModelIds = new();
    private bool _populatingModels;

    public ModelsSection(App app)
    {
        _app = app;
        InitializeComponent();
        ProfileNameBox.Text = _app.ActiveProfile.Name;
        BaseUrlBox.Text = _app.ActiveProfile.BaseUrl;
        ModelIdBox.Text = _app.ActiveProfile.ModelId;
        _ = LoadDetectedModelsAsync();
    }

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
            "alibaba" => ("Alibaba Cloud Model Studio (Singapore)", "https://ap-southeast-1.maas.qwencloudapi.com/compatible-mode/v1", "qwen3-vl-plus"),
            _ => ("Custom Provider", "http://localhost:11434/v1", "qwen3.5:4b")
        };
        ProfileNameBox.Text = name;
        BaseUrlBox.Text = url;
        ModelIdBox.Text = model;
        ProviderStatusText.Text = $"Loaded {name} preset — paste your API key (if cloud) and click Save & Activate.";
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
}
