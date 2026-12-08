using System.IO;
using System.Threading.Channels;
using NAudio.Wave;
using TBDVoice.Core.Speech;

namespace TBDVoice.Desktop.Services;

public sealed class VoiceCapture : IAsyncDisposable
{
    private readonly WaveInEvent _input;
    private readonly SileroVad _vad;
    private readonly FunAsrNano _asr;
    private readonly CancellationTokenSource _stop = new();
    private readonly Channel<float[]> _frames = Channel.CreateBounded<float[]>(256);
    private readonly Func<bool> _replying;
    private readonly string[] _hotwords;
    private readonly List<float> _pending = [];
    private readonly Task _pump;
    public event Action<string>? Transcript;
    public event Action<string>? Preview;
    public event Action? SpeechStarted;
    public event Action<string>? Status;
    public event Action<string>? Error;
    public VoiceCapture(FunAsrNano asr, string modelDirectory, int device, string[] hotwords, Func<bool> replying)
    {
        _asr = asr; _hotwords = hotwords; _replying = replying;
        _vad = new(Path.Combine(modelDirectory, "silero_vad.onnx"));
        _input = new WaveInEvent { DeviceNumber = device, WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 32 };
        _input.DataAvailable += (_, e) =>
        {
            for (var i = 0; i + 1 < e.BytesRecorded; i += 2) _pending.Add((short)(e.Buffer[i] | e.Buffer[i + 1] << 8));
            while (_pending.Count >= 512)
            {
                var frame = _pending.GetRange(0, 512).ToArray(); _pending.RemoveRange(0, 512);
                if (!_frames.Writer.TryWrite(frame)) { Error?.Invoke("录音处理速度不足，请关闭麦克风后重试。"); _stop.Cancel(); break; }
            }
        };
        _input.RecordingStopped += (_, e) => { if (e.Exception is not null) Error?.Invoke("麦克风已断开，请重新选择录音设备。"); _frames.Writer.TryComplete(); };
        _pump = Task.Run(ProcessAsync);
    }
    public void Start() => _input.StartRecording();
    private async Task ProcessAsync()
    {
        try
        {
            var recognizer = new StreamingSpeechRecognizer(_vad.Probability, (pcm, ct) => _asr.TranscribeAsync(pcm, _hotwords, ct), resetDetector: _vad.Reset, fastPreview: _replying);
            recognizer.SpeechStarted += () => SpeechStarted?.Invoke();
            recognizer.PartialTranscript += text => Preview?.Invoke(text);
            recognizer.FinalTranscript += text => Transcript?.Invoke(text);
            recognizer.Status += text => Status?.Invoke(text);
            await recognizer.RunAsync(_frames.Reader.ReadAllAsync(_stop.Token), _stop.Token);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is Microsoft.ML.OnnxRuntime.OnnxRuntimeException or IOException or InvalidOperationException)
        { Error?.Invoke("语音识别失败：" + ex.Message); }
    }
    public async ValueTask DisposeAsync()
    {
        _input.StopRecording(); _stop.Cancel(); _frames.Writer.TryComplete();
        await _pump; _input.Dispose(); _vad.Dispose(); _stop.Dispose();
    }
}
