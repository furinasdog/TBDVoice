using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace TBDVoice.Core.Speech;

/// <summary>Direct ONNX Runtime encoder/adaptor, embedding and KV-delta decoder.</summary>
public sealed class FunAsrNano : IDisposable
{
    private readonly InferenceSession _encoder;
    private readonly InferenceSession _embedding;
    private InferenceSession _decoder;
    private CudaDecoder? _gpu;
    private readonly bool _residentCache;
    private readonly TensorRtExperiment? _experiment;
    public IReadOnlyList<long> LastGeneratedTokens { get; private set; } = [];
    public GpuDecodeMetrics? LastGpuMetrics => _gpu?.LastMetrics;
    private readonly FilterBank _features = new();
    private readonly QwenTokenizer _tokenizer;
    private readonly SemaphoreSlim _gate = new(1);
    private readonly string _directory;
    private readonly AsrExecutionMode _mode;
    private readonly string? _profileDirectory;
    public AsrBackendInfo Backend { get; private set; } = new("CPU", "llm.int8.onnx");
    public event Action<AsrBackendInfo>? BackendChanged;

    public FunAsrNano(string directory, AsrExecutionMode mode = AsrExecutionMode.Auto, string? profileDirectory = null)
        : this(directory, mode, profileDirectory, true) { }

    internal FunAsrNano(string directory, AsrExecutionMode mode, string? profileDirectory, bool residentCache, TensorRtExperiment? experiment = null)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        _directory = directory; _mode = mode; _profileDirectory = profileDirectory; _residentCache = residentCache; _experiment = experiment;
        var paths = new[] { "encoder_adaptor.int8.onnx", "embedding.int8.onnx", "llm.int8.onnx", "Qwen3-0.6B/tokenizer.json" };
        foreach (var path in paths) if (!File.Exists(Path.Combine(directory, path)))
            throw new FileNotFoundException($"缺少本地识别资源：{path}。请在设置中选择完整模型目录。");
        using var options = new SessionOptions { IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8), InterOpNumThreads = 1, GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        _encoder = new(Path.Combine(directory, paths[0]), options);
        try
        {
            _embedding = new(Path.Combine(directory, paths[1]), options);
            try { _tokenizer = new(Path.Combine(directory, paths[3])); _decoder = CreateDecoder(); }
            catch { _embedding.Dispose(); throw; }
        }
        catch { _encoder.Dispose(); throw; }
    }
    private InferenceSession CreateDecoder()
    {
        if (_mode != AsrExecutionMode.Cpu)
        {
            try
            {
                var path = Path.Combine(_directory, "llm.cuda.onnx");
                if (!File.Exists(path)) throw new FileNotFoundException("模型目录缺少 CUDA 解码模型 llm.cuda.onnx。", path);
                CudaRuntime.Initialize();
                using var options = DecoderOptions();
                _gpu = new CudaDecoder(path, options, _experiment);
                Backend = new("CUDA", "llm.cuda.onnx");
                return _gpu.Session;
            }
            catch (Exception ex) when (ex is OnnxRuntimeException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or FileNotFoundException or BadImageFormatException or System.ComponentModel.Win32Exception)
            {
                if (_mode == AsrExecutionMode.Cuda) throw new InvalidOperationException("CUDA 语音识别初始化失败：" + ex.Message, ex);
                Backend = new("CPU", "llm.int8.onnx", ex.Message);
            }
        }
        using var cpu = DecoderOptions();
        return new InferenceSession(Path.Combine(_directory, "llm.int8.onnx"), cpu);
    }
    private SessionOptions DecoderOptions()
    {
        var options = new SessionOptions { IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8), InterOpNumThreads = 1,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
        if (_profileDirectory is not null)
        {
            Directory.CreateDirectory(_profileDirectory);
            options.ProfileOutputPathPrefix = Path.Combine(_profileDirectory, "decoder-" + Guid.NewGuid().ToString("N"));
            options.EnableProfiling = true;
        }
        return options;
    }
    public string EndProfiling() => _profileDirectory is not null ? _decoder.EndProfiling() : throw new InvalidOperationException("Profiling was not enabled.");
    public async Task<string> TranscribeAsync(float[] pcm, IEnumerable<string> hotwords, CancellationToken ct)
    {
        if (pcm.Length > 30 * 16000) throw new ArgumentException("单次语音最长 30 秒。");
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            try { return await Task.Run(() => Transcribe(pcm, hotwords, ct), ct).ConfigureAwait(false); }
            catch (Exception ex) when ((ex is OnnxRuntimeException or InvalidOperationException) && !ct.IsCancellationRequested && _mode == AsrExecutionMode.Auto && Backend.Provider == "CUDA")
            {
                _gpu?.Dispose(); _gpu = null;
                using var cpu = DecoderOptions();
                _decoder = new(Path.Combine(_directory, "llm.int8.onnx"), cpu);
                Backend = new("CPU", "llm.int8.onnx", ex.Message); BackendChanged?.Invoke(Backend);
                return await Task.Run(() => Transcribe(pcm, hotwords, ct), ct).ConfigureAwait(false);
            }
        }
        catch (OnnxRuntimeException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        finally { _gate.Release(); }
    }
    private string Transcribe(float[] pcm, IEnumerable<string> hotwords, CancellationToken ct)
    {
        LastGeneratedTokens = [];
        if (pcm.Length < 1600 || pcm.All(x => Math.Abs(x) < .1f)) return "";
        var meta = _encoder.ModelMetadata.CustomMetadataMap;
        var window = int.Parse(meta["lfr_window_size"], System.Globalization.CultureInfo.InvariantCulture);
        var shift = int.Parse(meta["lfr_window_shift"], System.Globalization.CultureInfo.InvariantCulture);
        var f = _features.Compute(pcm, window, shift);
        if (f.Length == 0) return "";
        using var run = new RunOptions();
        using var registration = ct.Register(() => run.Terminate = true);
        using var encoded = _encoder.Run([NamedOnnxValue.CreateFromTensor(_encoder.InputNames[0], new DenseTensor<float>(f, [1, f.Length / (80 * window), 80 * window]))], _encoder.OutputNames, run);
        var audio = encoded[0].AsTensor<float>();
        var audioLength = audio.Dimensions[1]; var hidden = audio.Dimensions[2];
        var words = string.Join(", ", hotwords.Take(40));
        var user = words.Length > 0 ? "请结合上下文信息，更加准确地完成语音转写任务。如果没有相关信息，我们会留空。\n\n\n**上下文信息：**\n\n\n热词列表：[" + words + "]\n语音转写：" : "语音转写：";
        var before = _tokenizer.Encode("<|im_start|>system\nYou are a helpful assistant.<|im_end|>\n<|im_start|>user\n" + user);
        var after = _tokenizer.Encode("<|im_end|>\n<|im_start|>assistant\n");
        var context = before.Length + audioLength + after.Length;
        var capacity = int.Parse(_decoder.ModelMetadata.CustomMetadataMap["max_total_len"], System.Globalization.CultureInfo.InvariantCulture);
        if (context + 128 >= capacity) throw new InvalidOperationException("语音或角色热词超出模型上下文，请分段说话或减少热词。");
        var ids = before.Concat(Enumerable.Repeat(151643L, audioLength)).Concat(after).ToArray();
        var embeds = Embed(ids);
        audio.ToArray().CopyTo(embeds, before.Length * hidden);
        if (_gpu is not null && _residentCache)
        {
            LastGeneratedTokens = _gpu.Decode(embeds, token => Embed([token]), run, ct);
            return _tokenizer.Decode(LastGeneratedTokens);
        }
        return _decoder.InputMetadata[_decoder.InputNames[3]].ElementType == typeof(Float16)
            ? Decode<Float16>(embeds, context, capacity, hidden, run, ct)
            : Decode<float>(embeds, context, capacity, hidden, run, ct);
    }
    private string Decode<T>(float[] embeds, int context, int capacity, int hidden, RunOptions run, CancellationToken ct) where T : unmanaged
    {
        var caches = _decoder.InputNames.Skip(3).Select(name =>
        {
            var shape = _decoder.InputMetadata[name].Dimensions.ToArray();
            shape[0] = 1; shape[1] = capacity;
            return new DenseTensor<T>(shape);
        }).ToArray();
        var generated = new List<long>();
        var position = 0; var length = context;
        for (var step = 0; step < 256 && position + length < capacity; step++)
        {
            ct.ThrowIfCancellationRequested();
            var input = new List<NamedOnnxValue>
            {
                _decoder.InputMetadata[_decoder.InputNames[0]].ElementType == typeof(Float16)
                    ? NamedOnnxValue.CreateFromTensor(_decoder.InputNames[0], new DenseTensor<Float16>(embeds.Select(x => (Float16)x).ToArray(), [1, length, hidden]))
                    : NamedOnnxValue.CreateFromTensor(_decoder.InputNames[0], new DenseTensor<float>(embeds, [1, length, hidden])),
                NamedOnnxValue.CreateFromTensor(_decoder.InputNames[1], new DenseTensor<long>(Enumerable.Repeat(1L, position + length).ToArray(), [1, position + length])),
                NamedOnnxValue.CreateFromTensor(_decoder.InputNames[2], new DenseTensor<long>(Enumerable.Range(position, length).Select(x => (long)x).ToArray(), [length]))
            };
            for (var i = 0; i < caches.Length; i++) input.Add(NamedOnnxValue.CreateFromTensor(_decoder.InputNames[i + 3], caches[i]));
            using var output = _decoder.Run(input, _decoder.OutputNames, run);
            var deviceToken = _decoder.OutputNames[0] == "next_token";
            if (deviceToken && output[1].AsTensor<int>().First() != 0) throw new InvalidOperationException("Non-finite GPU logits.");
            var best = deviceToken ? checked((int)output[0].AsTensor<long>().First()) : _decoder.OutputMetadata[_decoder.OutputNames[0]].ElementType == typeof(Float16)
                ? ArgMax(output[0].AsTensor<Float16>(), x => (float)x) : ArgMax(output[0].AsTensor<float>(), x => x);
            for (var i = 0; i < caches.Length; i++)
            {
                var delta = output[i + (deviceToken ? 2 : 1)].AsTensor<T>().ToArray();
                var stride = caches[i].Dimensions[2] * caches[i].Dimensions[3];
                delta.CopyTo(caches[i].Buffer.Span.Slice(position * stride, delta.Length));
            }
            if (best is 151643 or 151645) break;
            generated.Add(best); position += length; length = 1; embeds = Embed([best]);
        }
        LastGeneratedTokens = generated;
        return _tokenizer.Decode(generated);
    }
    private static int ArgMax<T>(Tensor<T> logits, Func<T, float> toFloat)
    {
        var vocab = logits.Dimensions[^1]; var offset = checked((int)(logits.Length / vocab - 1) * vocab); var best = 0; var bestValue = float.NegativeInfinity;
        for (var j = 0; j < vocab; j++)
        {
            var value = toFloat(logits.GetValue(offset + j));
            if (!float.IsFinite(value)) throw new InvalidOperationException("语音解码器产生了非有限数值，无法可靠转写。");
            if (value > bestValue) { bestValue = value; best = j; }
        }
        return best;
    }
    private float[] Embed(long[] ids)
    {
        using var result = _embedding.Run([NamedOnnxValue.CreateFromTensor(_embedding.InputNames[0], new DenseTensor<long>(ids, [1, ids.Length]))]);
        return result[0].AsTensor<float>().ToArray();
    }
    public void Dispose() { _encoder.Dispose(); _embedding.Dispose(); if (_gpu is not null) _gpu.Dispose(); else _decoder.Dispose(); _gate.Dispose(); }
}
