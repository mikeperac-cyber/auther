using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Auther.App.Windows.Settings;

public sealed partial class MicrophoneSection : UserControl
{
    private readonly App _app;
    private bool _initDone;
    private bool _testingMic;

    public MicrophoneSection(App app)
    {
        _app = app;
        InitializeComponent();
        _initDone = false;
        LoadMicDevices();
        Unloaded += (_, _) =>
        {
            StopMicTest();
            _app.LocalStt.StatusChanged -= _onSttStatus;
        };
        _initDone = true;
    }

    private EventHandler<string>? _onSttStatus;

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
        var cfg = _app.OneBrain.AudioConfig;
        var savedIdx = Math.Clamp(cfg.MicDeviceIndex, 0, names.Count - 1);
        MicDeviceCombo.SelectedIndex = savedIdx;

        PreferLocalWhisperToggle.IsOn = cfg.PreferLocalWhisperStt;
        SttBaseUrlBox.Text = cfg.SttBaseUrl;
        SttModelBox.Text = cfg.SttModel;
        UpdateSttStatusUi(_app.LocalStt.Status, _app.LocalStt.IsReady);
        _onSttStatus = (_, s) => DispatcherQueue.TryEnqueue(() => UpdateSttStatusUi(s, _app.LocalStt.IsReady));
        _app.LocalStt.StatusChanged += _onSttStatus;
    }

    private void UpdateSttStatusUi(string status, bool ready)
    {
        SttStatusText.Text = status;
        SttStatusDot.Fill = new SolidColorBrush(ready
            ? Color.FromArgb(255, 34, 197, 94)
            : Color.FromArgb(255, 245, 158, 11));
    }

    private void OnMicDeviceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initDone || MicDeviceCombo.SelectedIndex < 0) return;
        _app.SaveAudioConfig(_app.OneBrain.AudioConfig with { MicDeviceIndex = MicDeviceCombo.SelectedIndex });
    }

    private void OnPreferLocalWhisperToggled(object sender, RoutedEventArgs e)
    {
        if (!_initDone) return;
        _app.SaveAudioConfig(_app.OneBrain.AudioConfig with { PreferLocalWhisperStt = PreferLocalWhisperToggle.IsOn });
    }

    private void OnSttPresetClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: "alibaba-stt" })
        {
            SttBaseUrlBox.Text = "https://ap-southeast-1.maas.qwencloudapi.com/compatible-mode/v1";
            SttModelBox.Text = "qwen3-asr-flash";
        }
    }

    private void OnSaveSttConfigClicked(object sender, RoutedEventArgs e)
    {
        var keyEntered = !string.IsNullOrWhiteSpace(SttApiKeyBox.Password);
        if (keyEntered)
        {
            _app.Secrets.SaveSecret("audio:stt", SttApiKeyBox.Password.Trim());
            SttApiKeyBox.Password = string.Empty;
        }

        _app.SaveAudioConfig(_app.OneBrain.AudioConfig with
        {
            SttBaseUrl = string.IsNullOrWhiteSpace(SttBaseUrlBox.Text) ? "https://api.openai.com/v1" : SttBaseUrlBox.Text.Trim(),
            SttModel = string.IsNullOrWhiteSpace(SttModelBox.Text) ? "whisper-1" : SttModelBox.Text.Trim(),
            PreferLocalWhisperStt = PreferLocalWhisperToggle.IsOn
        });
        SttSaveStatusText.Text = keyEntered ? "Saved STT configuration and API key securely." : "Saved STT configuration securely.";
    }

    private async void OnTestTranscribeClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            StopMicTest();
            TestTranscribeButton.IsEnabled = false;
            TranscribeTestResultText.Text = "Listening for 3 seconds — speak clearly now…";
            // Marks the test as running so StopMicTest (also from the finally below) tears it down.
            _testingMic = true;
            _app.Audio.MicLevelChanged += OnMicLevelChanged;
            _app.Audio.StartRecording();
            await Task.Delay(3200);
            var wav = _app.Audio.StopRecordingWav();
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
            _app.Audio.MicLevelChanged -= OnMicLevelChanged;
            StopMicTest();
            TestTranscribeButton.IsEnabled = true;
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
}
