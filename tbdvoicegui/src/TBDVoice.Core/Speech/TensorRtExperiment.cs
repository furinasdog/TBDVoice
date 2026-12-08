using System.Globalization;
using Microsoft.ML.OnnxRuntime;

namespace TBDVoice.Core.Speech;

// Evaluation only: no GUI option or automatic enablement until corpus and performance gates pass.
internal sealed record TensorRtExperiment(string LibraryDirectory, string CudnnDirectory, string CacheDirectory, bool Fp16)
{
    internal void Configure(SessionOptions options, nint stream, int capacity)
    {
        CudaRuntime.AddLibraryDirectory(LibraryDirectory); CudaRuntime.AddLibraryDirectory(CudnnDirectory);
        Directory.CreateDirectory(CacheDirectory);
        using var tensorRt = new OrtTensorRTProviderOptions();
        tensorRt.UpdateOptions(new Dictionary<string, string>
        {
            ["device_id"] = "0", ["trt_fp16_enable"] = Fp16 ? "1" : "0", ["trt_int8_enable"] = "0",
            ["trt_max_workspace_size"] = "536870912", ["trt_min_subgraph_size"] = "5", ["trt_builder_optimization_level"] = "1",
            ["trt_engine_cache_enable"] = "1", ["trt_engine_cache_path"] = CacheDirectory,
            ["trt_timing_cache_enable"] = "1", ["trt_timing_cache_path"] = CacheDirectory,
            ["trt_layer_norm_fp32_fallback"] = "1", ["trt_force_sequential_engine_build"] = "1",
            ["trt_op_types_to_exclude"] = "LayerNormalization,Softmax,ReduceMean,Pow,Sqrt,Div,ArgMax,IsNaN,IsInf",
            ["user_compute_stream"] = stream.ToString(CultureInfo.InvariantCulture)
        });
        options.AppendExecutionProvider_Tensorrt(tensorRt);
    }
}
