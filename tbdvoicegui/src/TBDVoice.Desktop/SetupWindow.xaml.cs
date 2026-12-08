using System.Windows;
using Microsoft.Win32;
using NAudio.Wave;
using TBDVoice.Core;
using TBDVoice.Core.Cloud;
using TBDVoice.Core.Speech;
using TBDVoice.Desktop.Services;

namespace TBDVoice.Desktop;

public partial class SetupWindow : Window
{
    private readonly SettingsStore _store;
    private readonly RoleLibrary _library;
    private readonly AppSettings _original;
    private readonly bool _firstRun;
    private readonly CancellationTokenSource _lifetime = new();
    public AppSettings? Result { get; private set; }
    public string ApiKey => KeyInput.Password.Trim();
    public SetupWindow(SettingsStore store, RoleLibrary library, AppSettings? settings, string key, bool firstRun)
    {
        InitializeComponent(); _store = store; _library = library; _firstRun = firstRun;
        _original = settings ?? new() { ModelDirectory = SettingsStore.FindModels() };
        KeyInput.Password = key; UrlInput.Text = _original.WorkspaceUrl; WorkspaceInput.Text = _original.WorkspaceId;
        ChatModelInput.Text = _original.ChatModel; VoiceInput.Text = _original.DefaultVoice;
        string[] ttsModels = ["cosyvoice-v3-flash", "cosyvoice-v3-plus", "cosyvoice-v3.5-flash", "cosyvoice-v3.5-plus", "cosyvoice-v2",
            "qwen-audio-3.1-tts-flash", "qwen-audio-3.1-tts-plus", "qwen-audio-3.0-tts-flash", "qwen-audio-3.0-tts-plus"];
        TtsModelInput.ItemsSource = ttsModels.Append(_original.TtsModel).Distinct(StringComparer.Ordinal).ToArray();
        TtsModelInput.SelectedItem = _original.TtsModel;
        ModelsInput.Text = _original.ModelDirectory; SpeakInput.IsChecked = _original.SpeakReplies;
        AsrExecutionInput.ItemsSource = new[] { new Acceleration(AsrExecutionMode.Auto, "自动（优先 CUDA）"), new Acceleration(AsrExecutionMode.Cuda, "CUDA（NVIDIA GPU）"), new Acceleration(AsrExecutionMode.Cpu, "CPU") };
        AsrExecutionInput.SelectedValue = _original.AsrExecution;
        MicInput.ItemsSource = Enumerable.Range(0, WaveIn.DeviceCount).Select(i => new Device(i, WaveIn.GetCapabilities(i).ProductName)).ToArray();
        SpeakerInput.ItemsSource = new[] { new Device(-1, "系统默认输出") }.Concat(Enumerable.Range(0, WaveOut.DeviceCount).Select(i => new Device(i, WaveOut.GetCapabilities(i).ProductName))).ToArray();
        MicInput.SelectedValue = _original.MicrophoneDevice; SpeakerInput.SelectedValue = _original.SpeakerDevice;
        if (!firstRun) { Heading.Text = "设置"; Subtitle.Text = "服务、语音与音频设备"; SaveLabel.Text = "保存"; SaveIcon.Kind = "check"; }
        Closed += (_, _) => _lifetime.Cancel();
    }
    internal AppSettings ReadSettings()
    {
        var result = _original with { WorkspaceUrl = UrlInput.Text.Trim(), WorkspaceId = WorkspaceInput.Text.Trim(), ChatModel = ChatModelInput.Text.Trim(), TtsModel = TtsModelInput.SelectedItem as string ?? "",
            DefaultVoice = VoiceInput.Text.Trim(), ModelDirectory = ModelsInput.Text.Trim(), AsrExecution = AsrExecutionInput.SelectedValue is AsrExecutionMode mode ? mode : AsrExecutionMode.Auto,
            SpeakReplies = SpeakInput.IsChecked == true,
            MicrophoneDevice = MicInput.SelectedValue is int mic ? mic : 0, SpeakerDevice = SpeakerInput.SelectedValue is int speaker ? speaker : -1 };
        result.Validate();
        if (ApiKey.Length == 0 || ApiKey.Any(char.IsWhiteSpace)) throw new ArgumentException("请填写 API Key。");
        if (result.SpeakReplies && result.DefaultVoice.Length == 0) throw new ArgumentException("请填写默认音色，或关闭朗读。");
        return result;
    }
    private async void CheckConnection(object sender, RoutedEventArgs e)
    {
        CheckButton.IsEnabled = false; ConnectionStatus.Text = "正在连接…";
        try
        {
            using var client = new BailianClient(ReadSettings(), ApiKey);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token); timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await client.CheckConnectionAsync(timeout.Token); ConnectionStatus.Text = "连接成功";
        }
        catch (Exception ex) when (ex is ArgumentException or HttpRequestException or OperationCanceledException)
        { ConnectionStatus.Text = ex is OperationCanceledException ? "连接超时或已取消" : ex.Message; }
        finally { CheckButton.IsEnabled = true; }
    }
    private void BrowseModels(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择 Fun-ASR Nano ONNX 模型目录" };
        if (dialog.ShowDialog(this) == true) ModelsInput.Text = dialog.FolderName;
    }
    private void Save(object sender, RoutedEventArgs e)
    {
        try
        {
            var result = ReadSettings();
            if (_firstRun)
            {
                var picker = new RolesWindow(_library, result.RoleId) { Owner = this };
                if (picker.ShowDialog() != true || picker.SelectedRole is null) return;
                result = result with { RoleId = picker.SelectedRole.Manifest.Id };
            }
            _store.Save(result, ApiKey); Result = result; DialogResult = true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or System.Security.Cryptography.CryptographicException)
        { MessageBox.Show(this, ex.Message, "无法保存设置", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    private sealed record Device(int Id, string Name);
    private sealed record Acceleration(AsrExecutionMode Mode, string Name);
}
