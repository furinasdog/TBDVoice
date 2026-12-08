using System.Globalization;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace TBDVoice.Core.Speech;

public sealed record GpuDecodeMetrics(int Steps, long CacheBytes, long HostToDeviceBytes, long DeviceToHostBytes, long DeviceToDeviceBytes, long CacheAllocationId);

/// <summary>Owns one CUDA stream and persistent cache/delta slabs. The caller never handles GPU pointers.</summary>
internal sealed class CudaDecoder : IDisposable
{
    private nint _stream;
    private OrtMemoryInfo? _memory;
    private OrtIoBinding? _binding;
    private CudaBuffer? _cache, _delta, _embeddings, _token, _invalid;
    private readonly List<OrtValue> _cacheViews = [];
    private readonly List<OrtValue> _stepDeltaViews = [];
    private OrtValue? _tokenView, _invalidView, _stepEmbeddingView;
    private readonly int _capacity, _hidden, _stride;
    private readonly long _cacheTensorBytes;
    private static long _allocationCounter;
    private readonly long _allocationId = Interlocked.Increment(ref _allocationCounter);
    internal InferenceSession Session { get; private set; } = null!;
    internal GpuDecodeMetrics? LastMetrics { get; private set; }

    internal CudaDecoder(string path, SessionOptions options, TensorRtExperiment? experiment = null)
    {
        try
        {
            CudaRuntime.Initialize(); CudaApi.Check(CudaApi.CreateStream(out _stream, 1));
            experiment?.Configure(options, _stream, 512);
            using var cuda = new OrtCUDAProviderOptions();
            cuda.UpdateOptions(new Dictionary<string, string> { ["device_id"] = "0", ["do_copy_in_default_stream"] = "1", ["use_tf32"] = "0",
                ["user_compute_stream"] = _stream.ToString(CultureInfo.InvariantCulture) });
            options.AppendExecutionProvider_CUDA(cuda);
            Session = new(path, options);
            if (!Session.OutputMetadata.ContainsKey("next_token") || !Session.OutputMetadata.ContainsKey("non_finite"))
                throw new InvalidOperationException("CUDA 模型需要更新：缺少 GPU Token 选择输出。");
            _capacity = int.Parse(Session.ModelMetadata.CustomMetadataMap["max_total_len"], CultureInfo.InvariantCulture);
            _hidden = int.Parse(Session.ModelMetadata.CustomMetadataMap["hidden_size"], CultureInfo.InvariantCulture);
            var shape = Session.InputMetadata[Session.InputNames[3]].Dimensions;
            _stride = checked(shape[2] * shape[3]); _cacheTensorBytes = checked((long)_capacity * _stride * sizeof(float));
            var count = Session.InputNames.Count - 3;
            _memory = new OrtMemoryInfo("Cuda", OrtAllocatorType.DeviceAllocator, 0, OrtMemType.Default);
            _binding = Session.CreateIoBinding();
            _cache = new(checked(_cacheTensorBytes * count)); _delta = new(_cache.Bytes);
            _embeddings = new(checked((long)_capacity * _hidden * sizeof(float)));
            _token = new(sizeof(long)); _invalid = new(sizeof(int));
            for (var i = 0; i < count; i++)
            {
                _cacheViews.Add(View(_cache, i * _cacheTensorBytes, TensorElementType.Float, [1, _capacity, shape[2], shape[3]]));
                _stepDeltaViews.Add(View(_delta, i * _cacheTensorBytes, TensorElementType.Float, [1, 1, shape[2], shape[3]]));
            }
            _tokenView = View(_token, 0, TensorElementType.Int64, [1]);
            _invalidView = View(_invalid, 0, TensorElementType.Int32, [1]);
            _stepEmbeddingView = View(_embeddings, 0, TensorElementType.Float, [1, 1, _hidden]);
        }
        catch { Dispose(); throw; }
    }

    internal unsafe List<long> Decode(float[] embeddings, Func<long, float[]> embedToken, RunOptions run, CancellationToken ct)
    {
        var binding = _binding!; var cache = _cache!; var delta = _delta!;
        var context = embeddings.Length / _hidden; var generated = new List<long>();
        var position = 0; var length = context; var steps = 0;
        long upload = 0, download = 0, deviceCopy = 0;
        var prefillViews = new List<OrtValue>();
        try
        {
            ct.ThrowIfCancellationRequested();
            CudaApi.Check(CudaApi.Clear(cache.Pointer, 0, checked((nuint)cache.Bytes), _stream));
            for (var i = 0; i < _cacheViews.Count; i++)
            {
                binding.BindInput(Session.InputNames[i + 3], _cacheViews[i]);
                var shape = _cacheViews[i].GetTensorTypeAndShape().Shape;
                prefillViews.Add(View(delta, i * _cacheTensorBytes, TensorElementType.Float, [1, length, shape[2], shape[3]]));
            }
            using var prefillEmbedding = View(_embeddings!, 0, TensorElementType.Float, [1, context, _hidden]);
            binding.BindOutput("next_token", _tokenView!); binding.BindOutput("non_finite", _invalidView!);
            BindDeltas(binding, prefillViews);
            for (var step = 0; step < 256 && position + length < _capacity; step++)
            {
                ct.ThrowIfCancellationRequested();
                if (step == 1) BindDeltas(binding, _stepDeltaViews);
                binding.BindInput(Session.InputNames[0], step == 0 ? prefillEmbedding : _stepEmbeddingView!);
                using var mask = OrtValue.CreateTensorValueFromMemory(Enumerable.Repeat(1L, position + length).ToArray(), [1, position + length]);
                using var locations = OrtValue.CreateTensorValueFromMemory(Enumerable.Range(position, length).Select(x => (long)x).ToArray(), [length]);
                binding.BindInput(Session.InputNames[1], mask); binding.BindInput(Session.InputNames[2], locations);
                var token = new long[1]; var invalid = new int[1];
                try
                {
                    fixed (float* source = embeddings)
                    {
                        var bytes = checked(embeddings.LongLength * sizeof(float));
                        CudaApi.Check(CudaApi.Copy(_embeddings!.Pointer, (nint)source, (nuint)bytes, 1, _stream));
                        // Managed input remains pinned until its upload completes.
                        CudaApi.Check(CudaApi.Synchronize(_stream)); upload += bytes;
                    }
                    Session.RunWithBinding(run, binding);
                    var deltaBytes = checked((long)length * _stride * sizeof(float));
                    for (var i = 0; i < _cacheViews.Count; i++)
                        CudaApi.Check(CudaApi.Copy(cache.Pointer + (nint)(i * _cacheTensorBytes + (long)position * _stride * sizeof(float)),
                            delta.Pointer + (nint)(i * _cacheTensorBytes), (nuint)deltaBytes, 3, _stream));
                    deviceCopy += deltaBytes * _cacheViews.Count;
                    fixed (long* destination = token)
                    fixed (int* status = invalid)
                    {
                        CudaApi.Check(CudaApi.Copy((nint)destination, _token!.Pointer, sizeof(long), 2, _stream));
                        CudaApi.Check(CudaApi.Copy((nint)status, _invalid!.Pointer, sizeof(int), 2, _stream));
                        CudaApi.Check(CudaApi.Synchronize(_stream)); download += sizeof(long) + sizeof(int);
                    }
                    steps++;
                }
                finally
                {
                    // Includes cancellation: queued work must finish before any host pin or view is released.
                    CudaApi.Check(CudaApi.Synchronize(_stream));
                }
                ct.ThrowIfCancellationRequested();
                if (invalid[0] != 0) throw new InvalidOperationException("语音解码器产生了非有限数值，无法可靠转写。");
                var best = token[0];
                if (best is 151643 or 151645) break;
                generated.Add(best); position += length; length = 1; embeddings = embedToken(best);
            }
            return generated;
        }
        finally
        {
            CudaApi.Synchronize(_stream);
            binding.ClearBoundInputs(); binding.ClearBoundOutputs();
            foreach (var value in prefillViews) value.Dispose();
            LastMetrics = new(steps, cache.Bytes, upload, download, deviceCopy, _allocationId);
        }
    }

    private void BindDeltas(OrtIoBinding binding, IReadOnlyList<OrtValue> views)
    {
        for (var i = 0; i < views.Count; i++) binding.BindOutput(Session.OutputNames[i + 2], views[i]);
    }
    private OrtValue View(CudaBuffer buffer, long offset, TensorElementType type, long[] shape) =>
        OrtValue.CreateTensorValueWithData(_memory!, type, shape, buffer.Pointer + (nint)offset, buffer.Bytes - offset);

    public void Dispose()
    {
        if (_stream != 0) CudaApi.Synchronize(_stream);
        _binding?.Dispose(); _binding = null;
        foreach (var value in _cacheViews) value.Dispose(); _cacheViews.Clear();
        foreach (var value in _stepDeltaViews) value.Dispose(); _stepDeltaViews.Clear();
        _tokenView?.Dispose(); _invalidView?.Dispose(); _stepEmbeddingView?.Dispose();
        _cache?.Dispose(); _delta?.Dispose(); _embeddings?.Dispose(); _token?.Dispose(); _invalid?.Dispose();
        Session?.Dispose(); _memory?.Dispose();
        if (_stream != 0) { CudaApi.DestroyStream(_stream); _stream = 0; }
    }
}
