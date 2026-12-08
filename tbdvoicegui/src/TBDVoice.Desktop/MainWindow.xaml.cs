using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using TBDVoice.Core;
using TBDVoice.Core.Speech;
using TBDVoice.Desktop.Services;

namespace TBDVoice.Desktop;

public partial class MainWindow : Window
{
    private readonly SettingsStore? _store;
    private readonly RoleLibrary? _library;
    private AppSettings _settings = new();
    private string _key = "";
    private Role _role;
    private ChatSession? _session;
    private FunAsrNano? _asr;
    private VoiceCapture? _capture;
    private bool _closing;
    private bool _allowClose;
    private volatile bool _busy;
    private int _sendGeneration;
    private readonly VoiceInputDraft _voiceDraft = new();
    private bool _applyingVoiceText, _speechStartedDuringReply, _speechConfirmed;
    private bool _speechErrorShown;
    private readonly ObservableCollection<ConversationMessage> _messages = [];
    private ConversationMessage? _replyMessage;
    private CancellationTokenSource? _submission;
    private CancellationTokenSource? _voiceCancellation;
    private Task<string>? _voiceTask;
    private string _voiceStatus = "尚未准备音色";
    public MainWindow(Role preview)
    {
        InitializeComponent(); MessageList.ItemsSource = _messages; _role = preview; ApplyRole();
    }
    public MainWindow(SettingsStore store, RoleLibrary library, AppSettings settings, string key)
    {
        InitializeComponent(); MessageList.ItemsSource = _messages; _store = store; _library = library; _settings = settings; _key = key;
        _role = library.List().FirstOrDefault(r => r.Manifest.Id == settings.RoleId) ?? library.List().FirstOrDefault()
            ?? throw new InvalidDataException("角色库为空，请重新打开设置并导入角色。");
        ApplyRole(); CreateSession(); Closing += CloseWindow;
        Loaded += (_, _) => { MessageInput.Focus(); StartVoicePreparation(); };
    }
    private void CreateSession()
    {
        _session = new(_settings, _key);
        _session.Delta += text => Dispatcher.Invoke(() => _replyMessage?.Append(text));
        _session.State += text => Dispatcher.Invoke(() => { if (!_closing) StatusText.Text = text; });
        _session.SpeechError += text => Dispatcher.BeginInvoke(() =>
        {
            if (_closing || _speechErrorShown) return;
            _speechErrorShown = true; MessageBox.Show(this, text, "语音播放", MessageBoxButton.OK, MessageBoxImage.Warning);
        });
    }
    private void ApplyRole()
    {
        HeaderName.Text = _role.Manifest.Name; Title = "TBDVoice · " + _role.Manifest.Name;
        _messages.Clear(); _messages.Add(new(_role.Manifest.Name, _role.Manifest.Greeting, false));
        _replyMessage = null; StatusText.Text = "就绪";
    }
    private void ConversationScrolled(object sender, System.Windows.Controls.ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange > 0 && e.VerticalOffset + e.ViewportHeight >= e.ExtentHeight - e.ExtentHeightChange - 32)
            ConversationScroll.ScrollToEnd();
    }
    private async void SendMessage(object sender, RoutedEventArgs e) => await SubmitInput();
    private async void InputKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) { e.Handled = true; await SubmitInput(); } }
    private async Task SubmitInput()
    {
        var text = MessageInput.Text.Trim(); if (text.Length == 0) return;
        _voiceDraft.Suppress();
        MessageInput.Clear(); await SendAsync(text);
    }
    private async Task SendAsync(string text)
    {
        if (_session is null || _closing) return;
        if (text.Length > 4000) { MessageBox.Show(this, "单条消息最多 4000 字。", "消息过长"); return; }
        var generation = ++_sendGeneration;
        if (_busy)
        {
            _submission?.Cancel();
            _session.Interrupt();
            while (_busy && !_closing) await Task.Delay(20);
            if (_closing || generation != _sendGeneration) return;
        }
        _busy = true; _speechErrorShown = false; StopButton.IsEnabled = true;
        using var submission = new CancellationTokenSource(); _submission = submission;
        _messages.Add(new("你", text, true));
        var reply = new ConversationMessage(_role.Manifest.Name, "", false); _replyMessage = reply; _messages.Add(reply);
        ConversationScroll.ScrollToEnd();
        try
        {
            var voice = await PreparedVoiceAsync(submission.Token);
            submission.Token.ThrowIfCancellationRequested();
            var ended = await _session.ReplyAsync(_role, text, voice);
            if (!reply.HasText) reply.SetText("没有收到回复，请重试。");
            if (ended) { await StopCapture(); StatusText.Text = "对话已结束，发送消息可重新开始"; }
        }
        catch (OperationCanceledException) { StatusText.Text = "已停止"; if (!reply.HasText) reply.SetText("已停止回复。"); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException or InvalidDataException or ArgumentException)
        {
            if (!reply.HasText) reply.SetText("回复未完成。");
            MessageBox.Show(this, ex.Message, "对话失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally { _submission = null; _replyMessage = null; _busy = false; StopButton.IsEnabled = false; }
    }
    private void StopReply(object sender, RoutedEventArgs e) => InterruptCurrentReply();
    private void InterruptCurrentReply() { ++_sendGeneration; _submission?.Cancel(); _session?.Interrupt(); }
    private async Task StopActiveReply()
    {
        InterruptCurrentReply();
        while (_busy) await Task.Delay(20);
    }
    private async void ToggleMicrophone(object sender, RoutedEventArgs e)
    {
        if (_store is null) return;
        MicButton.IsEnabled = false;
        try
        {
            if (_capture is not null) { await StopCapture(); return; }
            StatusText.Text = "正在加载本地识别模型…";
            if (_asr is null)
            {
                _asr = await Task.Run(() => new FunAsrNano(_settings.ModelDirectory, _settings.AsrExecution));
                _asr.BackendChanged += backend => Dispatcher.BeginInvoke(() => ShowAsrBackend(backend));
            }
            ShowAsrBackend(_asr.Backend);
            if (_closing) { _asr.Dispose(); _asr = null; return; }
            var capture = new VoiceCapture(_asr, _settings.ModelDirectory, _settings.MicrophoneDevice, _role.Manifest.Hotwords, () => _busy);
            _capture = capture;
            capture.SpeechStarted += () => Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(_capture, capture)) return;
                BeginSpeechInput();
            });
            capture.Preview += text => Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(_capture, capture)) return;
                ApplySpeechPreview(text);
            });
            capture.Transcript += text => Dispatcher.BeginInvoke(async () =>
            {
                if (ReferenceEquals(_capture, capture) && CompleteSpeechInput(text) is not null) await SubmitInput();
            });
            capture.Status += text => Dispatcher.BeginInvoke(() => { if (ReferenceEquals(_capture, capture) && !_busy && !_closing) StatusText.Text = text; });
            capture.Error += text => Dispatcher.BeginInvoke(async () => { if (!ReferenceEquals(_capture, capture)) return; await StopCapture(); if (!_closing) MessageBox.Show(this, text, "语音输入", MessageBoxButton.OK, MessageBoxImage.Warning); });
            capture.Start(); SetMicrophoneState(true); StatusText.Text = "正在聆听，停顿后自动发送";
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or NAudio.MmException or Microsoft.ML.OnnxRuntime.OnnxRuntimeException)
        { await StopCapture(); StatusText.Text = "语音输入不可用"; MessageBox.Show(this, ex.Message, "语音输入", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { MicButton.IsEnabled = true; }
    }
    private async Task StopCapture()
    {
        var capture = _capture; _capture = null;
        if (capture is not null) await capture.DisposeAsync();
        _voiceDraft.Stop();
        SetMicrophoneState(false); if (!_busy) StatusText.Text = "就绪";
    }
    internal void SetMicrophoneState(bool listening)
    {
        MicLabel.Text = listening ? "关闭语音" : "语音输入";
        MicIcon.Kind = listening ? "mic-off" : "mic";
        InputPlaceholder.Text = listening ? "正在聆听…" : "输入消息…";
        MicButton.Background = (System.Windows.Media.Brush)FindResource(listening ? "SelectedSurface" : "HoverSurface");
        MicButton.Foreground = (System.Windows.Media.Brush)FindResource(listening ? "Accent" : "Ink");
        MicButton.ToolTip = listening ? "关闭麦克风；已识别文字会留在输入框" : "开启语音输入，可打断回复；停顿后自动发送";
        System.Windows.Automation.AutomationProperties.SetName(MicButton, listening ? "关闭语音输入" : "开启语音输入");
    }
    internal void BeginSpeechInput()
    {
        _speechStartedDuringReply = _busy; _speechConfirmed = !_busy;
        _voiceDraft.Begin(MessageInput.Text);
    }
    internal void ApplySpeechPreview(string text)
    {
        if (!AcceptSpeech(text, false)) return;
        if (_voiceDraft.Preview(text) is { } preview) SetVoiceInputText(preview);
    }
    internal string? CompleteSpeechInput(string text)
    {
        if (!AcceptSpeech(text, true)) { _voiceDraft.Stop(); return null; }
        var draft = _voiceDraft.Commit(text);
        if (draft is not null) SetVoiceInputText(draft);
        return draft;
    }
    private bool AcceptSpeech(string text, bool final)
    {
        if (text.Length == 0) return false;
        if (_speechStartedDuringReply && !_speechConfirmed)
        {
            if (!SpeechInterruption.IsInterruption(text, _session?.EchoText ?? "", final)) return false;
            _speechConfirmed = true; InterruptCurrentReply();
        }
        return true;
    }
    private void InputTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    { if (!_applyingVoiceText) _voiceDraft.Edited(); }
    private void SetVoiceInputText(string text)
    {
        _applyingVoiceText = true;
        try { MessageInput.Text = text; MessageInput.CaretIndex = text.Length; MessageInput.ScrollToEnd(); }
        finally { _applyingVoiceText = false; }
    }
    private void ShowAsrBackend(AsrBackendInfo backend)
    {
        AsrBackendText.Text = "ASR · " + backend.Provider;
        AsrBackendText.ToolTip = backend.Provider == "CUDA" ? "CUDA 解码，KV 缓存常驻显存，GPU 选择 Token；INT8 编码器与语音活动检测使用 CPU。"
            : "识别使用 CPU。" + (backend.FallbackReason is null ? "" : "\nCUDA 未启用：" + backend.FallbackReason);
        AsrBackendText.Visibility = Visibility.Visible;
    }
    private async void ChooseRole(object sender, RoutedEventArgs e)
    {
        if (_library is null || _store is null) return;
        var picker = new RolesWindow(_library, _role.Manifest.Id) { Owner = this };
        if (picker.ShowDialog() != true || picker.SelectedRole is not { } selected) return;
        await StopCapture(); await StopActiveReply(); if (_session is not null) await _session.DisposeAsync();
        _role = selected; _settings = _settings with { RoleId = selected.Manifest.Id }; _store.Save(_settings, _key);
        ApplyRole(); CreateSession(); StartVoicePreparation();
    }
    private async void OpenSettings(object sender, RoutedEventArgs e)
    {
        if (_store is null || _library is null) return;
        await StopCapture(); await StopActiveReply();
        var setup = new SetupWindow(_store, _library, _settings, _key, false) { Owner = this };
        if (setup.ShowDialog() != true) return;
        if (_session is not null) await _session.DisposeAsync();
        _asr?.Dispose(); _asr = null; AsrBackendText.Visibility = Visibility.Collapsed; _settings = setup.Result!; _key = setup.ApiKey; CreateSession(); StartVoicePreparation();
    }
    private async void NewConversation(object sender, RoutedEventArgs e)
    {
        if (_session is null) return;
        await StopCapture(); await StopActiveReply(); await _session.DisposeAsync(); ApplyRole(); CreateSession(); MessageInput.Focus();
    }
    private void StartVoicePreparation()
    {
        _voiceCancellation?.Cancel(); _voiceCancellation?.Dispose(); _voiceCancellation = null; _voiceTask = null;
        if (_store is null || !_settings.SpeakReplies) { _voiceStatus = "朗读已关闭"; return; }
        var cancellation = new CancellationTokenSource(); _voiceCancellation = cancellation;
        _voiceTask = new AutomaticVoice(_store).PrepareAsync(_settings, _key, _role, text => Dispatcher.Invoke(() =>
        {
            if (_closing || !ReferenceEquals(_voiceCancellation, cancellation)) return;
            _voiceStatus = text; if (!_busy) StatusText.Text = text;
        }), cancellation.Token);
        _ = ObserveVoicePreparation(_voiceTask, cancellation);
    }
    private async Task ObserveVoicePreparation(Task<string> preparation, CancellationTokenSource cancellation)
    {
        try { await preparation; }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or HttpRequestException or ArgumentException or OperationCanceledException or System.Text.Json.JsonException or KeyNotFoundException)
        {
            if (_closing || !ReferenceEquals(_voiceCancellation, cancellation)) return;
            _voiceStatus = "音色准备失败，文字对话仍可使用"; if (!_busy) StatusText.Text = _voiceStatus;
            MessageBox.Show(this, ex is OperationCanceledException ? "音色准备超时。下次启动将继续查询已创建的音色。" : ex.Message,
                "自动准备音色失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
    private async Task<string?> PreparedVoiceAsync(CancellationToken ct)
    {
        if (!_settings.SpeakReplies || _store is null) return null;
        if (_voiceTask is null) StartVoicePreparation();
        var task = _voiceTask!;
        if (!task.IsCompleted) StatusText.Text = "正在自动准备音色…";
        try { return await task.WaitAsync(ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is IOException or HttpRequestException or ArgumentException or OperationCanceledException or System.Text.Json.JsonException or KeyNotFoundException)
        { return null; }
    }
    private void ConfigureVoice(object sender, RoutedEventArgs e)
    {
        var id = _store?.Voice(_settings, _key, _role);
        MessageBox.Show(this, _voiceStatus + (id is null ? "" : "\n音色 ID：" + id) + "\n角色参考音频会自动上传，已创建的音色会在下次启动时继续复用。",
            "音色状态", MessageBoxButton.OK, MessageBoxImage.Information);
    }
    private async void CloseWindow(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        e.Cancel = true; if (_closing) return; _closing = true; IsEnabled = false;
        _voiceCancellation?.Cancel(); _submission?.Cancel();
        await StopCapture(); await StopActiveReply(); if (_session is not null) await _session.DisposeAsync(); _asr?.Dispose();
        if (_voiceTask is not null) { try { await _voiceTask; } catch (Exception) { } }
        _voiceCancellation?.Dispose();
        _allowClose = true; Close();
    }
}
