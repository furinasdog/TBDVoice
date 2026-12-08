using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using TBDVoice.Core.Speech;

internal static class TensorRtInt8Checks
{
    internal static void Run(string root, string libraries, string cudnn)
    {
        CudaRuntime.Initialize(); CudaRuntime.AddLibraryDirectory(libraries); CudaRuntime.AddLibraryDirectory(cudnn);
        var output = Path.Combine(root, "artifacts", "gpu-optimization", "tensorrt"); Directory.CreateDirectory(output);
        var observations = new List<object>();
        foreach (var name in new[] { "matmul", "quantize" })
        {
            using var options = new SessionOptions { LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
                ProfileOutputPathPrefix = Path.Combine(output, "int8-" + name), EnableProfiling = true };
            using var trt = new OrtTensorRTProviderOptions();
            trt.UpdateOptions(new Dictionary<string, string> { ["device_id"] = "0", ["trt_int8_enable"] = "1", ["trt_fp16_enable"] = "0", ["trt_min_subgraph_size"] = "1" });
            options.AppendExecutionProvider_Tensorrt(trt); options.AppendExecutionProvider_CUDA(0);
            using var session = new InferenceSession(Path.Combine(root, "tests", "fixtures", "trt-int8-" + name + ".onnx"), options);
            var input = name == "matmul"
                ? NamedOnnxValue.CreateFromTensor("x", new DenseTensor<byte>(Enumerable.Repeat((byte)1, 32).ToArray(), [1, 32]))
                : NamedOnnxValue.CreateFromTensor("x", new DenseTensor<float>(Enumerable.Range(0, 32).Select(i => (float)i).ToArray(), [1, 32]));
            using var result = session.Run([input]);
            using var profile = JsonDocument.Parse(File.ReadAllText(session.EndProfiling()));
            var nodes = profile.RootElement.EnumerateArray().Where(node => node.TryGetProperty("args", out var a) && a.TryGetProperty("provider", out _))
                .Select(node => new { op = node.GetProperty("args").GetProperty("op_name").GetString(), provider = node.GetProperty("args").GetProperty("provider").GetString() }).ToArray();
            observations.Add(new { name, nodes });
            foreach (var node in nodes) Console.WriteLine($"TensorRT INT8 probe {node.op}: {node.provider}");
        }
        File.WriteAllText(Path.Combine(output, "int8-operators.json"), JsonSerializer.Serialize(observations, new JsonSerializerOptions { WriteIndented = true }));
    }
}
