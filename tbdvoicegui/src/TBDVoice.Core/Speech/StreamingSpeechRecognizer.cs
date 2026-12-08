namespace TBDVoice.Core.Speech;

/// <summary>VAD segmentation with cancellable cumulative ASR previews and final transcripts.</summary>
public sealed class StreamingSpeechRecognizer(
    Func<float[], float> probability,
    Func<float[], CancellationToken, Task<string>> transcribe,
    Func<bool>? canListen = null,
    Action? resetDetector = null,
    Func<bool>? fastPreview = null)
{
    public event Action? SpeechStarted;
    public event Action<string>? PartialTranscript;
    public event Action<string>? FinalTranscript;
    public event Action<string>? Status;
    private CancellationTokenSource? _previewCancellation;
    private Task _preview = Task.CompletedTask;
    private int _generation;

    public async Task RunAsync(IAsyncEnumerable<float[]> frames, CancellationToken ct)
    {
        var clip = new List<float>(); var lookback = new Queue<float[]>();
        var active = false; var voiced = 0; var silence = 0; var lastPreview = 0;
        async Task ResetPreview()
        {
            Interlocked.Increment(ref _generation);
            _previewCancellation?.Cancel();
            await _preview.ConfigureAwait(false);
            _previewCancellation?.Dispose(); _previewCancellation = null; _preview = Task.CompletedTask;
        }
        async Task FinalizeClip()
        {
            await ResetPreview().ConfigureAwait(false);
            Status?.Invoke("正在确认识别结果");
            var text = await transcribe(clip.ToArray(), ct).ConfigureAwait(false);
            clip.Clear(); active = false; voiced = silence = lastPreview = 0;
            PartialTranscript?.Invoke("");
            if (text.Length > 0) FinalTranscript?.Invoke(text);
            Status?.Invoke("麦克风已开启");
        }
        try
        {
            await foreach (var frame in frames.WithCancellation(ct).ConfigureAwait(false))
            {
                if (frame.Length != 512) throw new ArgumentException("录音帧须为 512 采样。");
                if (canListen is not null && !canListen())
                {
                    if (active) { await ResetPreview().ConfigureAwait(false); PartialTranscript?.Invoke(""); }
                    clip.Clear(); lookback.Clear(); active = false; voiced = silence = lastPreview = 0; resetDetector?.Invoke(); continue;
                }
                var speech = probability(frame) >= .55f;
                if (!active)
                {
                    lookback.Enqueue(frame); if (lookback.Count > 10) lookback.Dequeue();
                    voiced = speech ? voiced + 1 : 0;
                    if (voiced < 5) continue;
                    active = true; clip.AddRange(lookback.SelectMany(f => f)); lookback.Clear();
                    _previewCancellation = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    SpeechStarted?.Invoke(); Status?.Invoke("正在聆听");
                }
                else clip.AddRange(frame);
                silence = speech ? 0 : silence + 1;
                if (silence >= 25 || clip.Count >= 29 * 16000)
                { await FinalizeClip().ConfigureAwait(false); continue; }
                var fast = fastPreview?.Invoke() == true;
                if (speech && clip.Count >= (fast ? 6400 : 16000) && clip.Count - lastPreview >= (fast ? 2560 : 10240) && _preview.IsCompleted)
                {
                    lastPreview = clip.Count;
                    _preview = PreviewAsync(clip.ToArray(), Volatile.Read(ref _generation), _previewCancellation!.Token);
                }
            }
            if (active && !ct.IsCancellationRequested) await FinalizeClip().ConfigureAwait(false);
        }
        finally { await ResetPreview().ConfigureAwait(false); }
    }
    private async Task PreviewAsync(float[] pcm, int generation, CancellationToken ct)
    {
        try
        {
            var text = await transcribe(pcm, ct).ConfigureAwait(false);
            if (!ct.IsCancellationRequested && generation == Volatile.Read(ref _generation) && text.Length > 0)
                PartialTranscript?.Invoke(text);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is Microsoft.ML.OnnxRuntime.OnnxRuntimeException or IOException or InvalidOperationException)
        { if (!ct.IsCancellationRequested) Status?.Invoke("识别预览暂不可用，停句后重试"); }
    }
}
