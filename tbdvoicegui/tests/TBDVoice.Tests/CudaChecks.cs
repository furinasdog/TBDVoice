using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using TBDVoice.Core.Speech;

internal static class CudaChecks
{
    public static async Task RunAsync(string root)
    {
        var directory = Path.Combine(root, "artifacts", "cuda-checks", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(directory);
        var report = new StringBuilder();
        void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
            report.AppendLine("PASS " + description); Console.WriteLine("PASS " + description);
            File.WriteAllText(Path.Combine(directory, "cuda-checks.txt"), report.ToString());
        }
        var models = Path.Combine(root, "models");
        var watch = Stopwatch.StartNew();
        using (var asr = new FunAsrNano(models, AsrExecutionMode.Cuda, directory))
        {
            Check(asr.Backend.Provider == "CUDA", "CUDA mode initializes without CPU fallback");
            Console.WriteLine($"CUDA load: {watch.Elapsed.TotalSeconds:F2}s");
            foreach (var name in new[] { "bronya", "march" })
            {
                var bytes = File.ReadAllBytes(Path.Combine(root, ".work", "asr-" + name + ".pcm"));
                var audio = new float[bytes.Length / 2];
                for (var i = 0; i < audio.Length; i++) audio[i] = BitConverter.ToInt16(bytes, i * 2);
                watch.Restart();
                string text;
                try { text = await asr.TranscribeAsync(audio, ["布洛妮娅", "三月七"], default); }
                catch { Console.WriteLine("Failed CUDA profile: " + asr.EndProfiling()); throw; }
                var line = $"{name}: audio={audio.Length / 16000d:F2}s elapsed={watch.Elapsed.TotalSeconds:F2}s transcript={text}";
                Console.WriteLine(line); report.AppendLine(line);
                Check(asr.Backend.Provider == "CUDA" && text.Contains(name == "bronya" ? "工作" : "照片", StringComparison.Ordinal), "CUDA native ASR " + name);
                var metrics = asr.LastGpuMetrics;
                Check(metrics is not null && metrics.CacheBytes > 0 && metrics.DeviceToHostBytes == metrics.Steps * 12L,
                    $"resident KV cache with scalar-only readback: {metrics?.DeviceToHostBytes} bytes");
            }
            var nodes = ReadNodes(asr.EndProfiling());
            var cudaMath = nodes.Count(n => n.Provider == "CUDAExecutionProvider" && n.Op is "MatMul" or "Gemm" or "FusedMatMul");
            Check(cudaMath > 0, $"real decoder matrix kernels execute on CUDA: {cudaMath} events");
            Check(nodes.Any(n => n.Op == "ArgMax" && n.Provider == "CUDAExecutionProvider") && !nodes.Any(n => n.Op == "ArgMax" && n.Provider == "CPUExecutionProvider"),
                "token selection ArgMax executes on CUDA");
            report.AppendLine("Decoder providers: " + string.Join(", ", nodes.GroupBy(n => n.Provider).Select(g => $"{g.Key}={g.Count()}")));
        }
        // Same INT8 decoder used by production, with CUDA registered, to observe actual partitioning.
        using (var options = new SessionOptions { ProfileOutputPathPrefix = Path.Combine(directory, "int8-decoder"), EnableProfiling = true,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR })
        {
            options.AppendExecutionProvider_CUDA(0);
            using var decoder = new InferenceSession(Path.Combine(models, "llm.int8.onnx"), options);
            var inputs = new List<NamedOnnxValue>
            {
                NamedOnnxValue.CreateFromTensor(decoder.InputNames[0], new DenseTensor<float>(new float[3 * 1024], [1, 3, 1024])),
                NamedOnnxValue.CreateFromTensor(decoder.InputNames[1], new DenseTensor<long>(new long[] { 1, 1, 1 }, [1, 3])),
                NamedOnnxValue.CreateFromTensor(decoder.InputNames[2], new DenseTensor<long>(new long[] { 0, 1, 2 }, [3]))
            };
            var capacity = int.Parse(decoder.ModelMetadata.CustomMetadataMap["max_total_len"], System.Globalization.CultureInfo.InvariantCulture);
            foreach (var name in decoder.InputNames.Skip(3))
            {
                var shape = decoder.InputMetadata[name].Dimensions.ToArray(); shape[0] = 1; shape[1] = capacity;
                inputs.Add(NamedOnnxValue.CreateFromTensor(name, new DenseTensor<float>(shape)));
            }
            using var output = decoder.Run(inputs);
            var nodes = ReadNodes(decoder.EndProfiling());
            var quant = nodes.Where(n => n.Op.Contains("Integer", StringComparison.Ordinal) || n.Op.Contains("Quantize", StringComparison.Ordinal)).ToArray();
            Check(quant.Length > 0, "actual INT8 decoder quantized kernels are present in profiling");
            foreach (var group in quant.GroupBy(n => new { n.Op, n.Provider }))
            {
                var line = $"INT8 decoder {group.Key.Op}: {group.Key.Provider}, {group.Count()} events";
                Console.WriteLine(line); report.AppendLine(line);
            }
        }
        using (var cpu = new FunAsrNano(models, AsrExecutionMode.Cpu))
            Check(cpu.Backend.Provider == "CPU" && cpu.Backend.FallbackReason is null && await cpu.TranscribeAsync(new float[16000], [], default) == "", "explicit CPU mode stays on INT8 and preserves silence behavior");
        File.WriteAllText(Path.Combine(directory, "cuda-checks.txt"), report.ToString());
        Console.WriteLine("CUDA report: " + directory);
    }

    public static async Task VerifyFallbackAsync(string root)
    {
        // Only this verification process is affected; no machine/user environment settings change.
        Environment.SetEnvironmentVariable("CUDA_VISIBLE_DEVICES", "-1");
        var models = Path.Combine(root, "models");
        using var automatic = new FunAsrNano(models);
        if (automatic.Backend.Provider != "CPU" || string.IsNullOrEmpty(automatic.Backend.FallbackReason))
            throw new InvalidOperationException("Automatic mode did not report CPU fallback when CUDA is unavailable.");
        Console.WriteLine("PASS automatic CPU fallback when CUDA is unavailable");
        var bytes = File.ReadAllBytes(Path.Combine(root, ".work", "asr-bronya.pcm"));
        var audio = new float[bytes.Length / 2]; for (var i = 0; i < audio.Length; i++) audio[i] = BitConverter.ToInt16(bytes, i * 2);
        var text = await automatic.TranscribeAsync(audio, ["布洛妮娅"], default);
        if (!text.Contains("工作", StringComparison.Ordinal)) throw new InvalidOperationException("CPU fallback transcription failed.");
        Console.WriteLine("PASS native ASR after CPU fallback: " + text);
        try { using var required = new FunAsrNano(models, AsrExecutionMode.Cuda); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("CUDA", StringComparison.Ordinal))
        { Console.WriteLine("PASS explicit CUDA mode reports initialization failure instead of silently falling back"); return; }
        throw new InvalidOperationException("Explicit CUDA mode unexpectedly succeeded without a device.");
    }

    private static List<(string Op, string Provider)> ReadNodes(string path)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        return json.RootElement.EnumerateArray().Where(x => x.TryGetProperty("args", out var args) && args.TryGetProperty("provider", out _))
            .Select(x => (x.GetProperty("args").GetProperty("op_name").GetString()!, x.GetProperty("args").GetProperty("provider").GetString()!)).ToList();
    }
}
