using System.Text;
using System.Threading.Channels;
using TBDVoice.Core;
using TBDVoice.Core.Cloud;

namespace TBDVoice.Desktop.Services;

public sealed class ChatSession(AppSettings settings, string key, HttpMessageHandler? handler = null) : IAsyncDisposable
{
    private readonly BailianClient _chat = new(settings, key, handler);
    private readonly List<ChatMessage> _history = [];
    private CancellationTokenSource? _turn;
    private readonly SemaphoreSlim _gate = new(1);
    private AudioOutput? _output;
    private string _replyText = "", _echoText = "";
    public string EchoText => Volatile.Read(ref _echoText);
    public event Action<string>? Delta;
    public event Action<string>? State;
    public event Action<string>? SpeechError;
    public bool Playing => _output?.Playing == true;
    public void Interrupt()
    {
        try { _turn?.Cancel(); }
        catch (ObjectDisposedException) { /* A completed turn can race a microphone callback. */ }
        _output?.Stop();
    }
    public async Task<bool> ReplyAsync(Role role, string text, string? voice)
    {
        Interrupt();
        await _gate.WaitAsync();
        using var turn = new CancellationTokenSource(); _turn = turn;
        Volatile.Write(ref _replyText, ""); Volatile.Write(ref _echoText, "");
        var token = turn.Token;
        var reply = new StringBuilder();
        var channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleWriter = true, SingleReader = true });
        var filter = new DialogueFilter();
        Task speech = Task.CompletedTask;
        try
        {
            State?.Invoke("正在思考");
            if (settings.SpeakReplies && voice is not null)
            {
                try
                {
                    _output = new AudioOutput(settings.SpeakerDevice);
                    speech = SpeakAsync(channel.Reader, voice, _output, token);
                }
                catch (Exception ex) when (ex is NAudio.MmException or InvalidOperationException) { SpeechError?.Invoke("无法打开扬声器，请在设置中重新选择设备。"); }
            }
            var messages = new[] { new ChatMessage("system", role.SystemPrompt()) }.Concat(_history.TakeLast(24)).Append(new ChatMessage("user", text)).ToArray();
            var pending = new StringBuilder();
            void Publish(string value)
            {
                if (value.Length == 0) return;
                token.ThrowIfCancellationRequested();
                reply.Append(value); Volatile.Write(ref _replyText, reply.ToString()); Delta?.Invoke(value); State?.Invoke("正在回复"); pending.Append(value);
                if (pending.Length >= 32 || "。！？；\n".Contains(pending[^1])) { channel.Writer.TryWrite(pending.ToString()); pending.Clear(); }
            }
            await foreach (var chunk in _chat.ReplyAsync(messages, token))
            {
                Publish(filter.Push(chunk));
                if (filter.Ended) break;
            }
            Publish(filter.Push("", true));
            if (pending.Length > 0) channel.Writer.TryWrite(pending.ToString());
            channel.Writer.TryComplete();
            await speech;
            if (_output is not null) await _output.DrainAsync(token);
            token.ThrowIfCancellationRequested();
            _history.Add(new("user", text)); _history.Add(new("assistant", reply.ToString()));
            if (_history.Count > 24) _history.RemoveRange(0, _history.Count - 24);
            return filter.Ended;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _history.Add(new("user", text)); _history.Add(new("assistant", reply + "（回复被用户打断）"));
            if (_history.Count > 24) _history.RemoveRange(0, _history.Count - 24);
            throw;
        }
        finally
        {
            turn.Cancel(); channel.Writer.TryComplete();
            try { await speech; } catch (OperationCanceledException) { }
            _output?.Dispose(); _output = null;
            if (ReferenceEquals(_turn, turn)) _turn = null;
            _gate.Release(); State?.Invoke("就绪");
        }
    }
    private async Task SpeakAsync(ChannelReader<string> texts, string voice, AudioOutput output, CancellationToken ct)
    {
        try { await new StreamingTts(settings, key).SpeakAsync(texts, voice, bytes =>
            { if (ct.IsCancellationRequested) return Task.CompletedTask; Volatile.Write(ref _echoText, Volatile.Read(ref _replyText)); return output.AddAsync(bytes); }, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or System.IO.IOException or OperationCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        { if (!ct.IsCancellationRequested) SpeechError?.Invoke(ex is OperationCanceledException ? "语音服务响应超时。" : ex.Message); }
    }
    public async ValueTask DisposeAsync()
    {
        Interrupt(); await _gate.WaitAsync(); _chat.Dispose(); _gate.Release(); _gate.Dispose();
    }
}
