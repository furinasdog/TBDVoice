using System.Diagnostics;
using System.Text.Json;
using TBDVoice.Core.Speech;

internal static class TensorRtChecks
{
    internal static async Task RunAsync(string root, string directory, string cudnn)
    {
        var output = Path.Combine(root, "artifacts", "gpu-optimization", "tensorrt"); Directory.CreateDirectory(output);
        var clock = Stopwatch.StartNew();
        var settings = new TensorRtExperiment(directory, cudnn, Path.Combine(output, "engines"), true);
        using var asr = new FunAsrNano(Path.Combine(root, "models"), AsrExecutionMode.Cuda, output, true, settings);
        Console.WriteLine($"TensorRT load/build: {clock.Elapsed.TotalSeconds:F2}s");
        using var baseline = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "artifacts", "gpu-optimization", "baseline.json")));
        string? rejected = null;
        try
        {
        foreach (var fixture in baseline.RootElement.EnumerateArray())
        {
            var name = fixture.GetProperty("name").GetString()!;
            var bytes = File.ReadAllBytes(Path.Combine(root, ".work", "asr-" + name + ".pcm")); var audio = new float[bytes.Length / 2];
            for (var i = 0; i < audio.Length; i++) audio[i] = BitConverter.ToInt16(bytes, i * 2);
            clock.Restart(); var text = await asr.TranscribeAsync(audio, ["布洛妮娅", "三月七"], default);
            Console.WriteLine($"TensorRT {name}: {clock.Elapsed.TotalMilliseconds:F0}ms {text}");
            if (text != fixture.GetProperty("text").GetString()) throw new InvalidOperationException("TensorRT FP16 transcript differs from the validated baseline.");
        }
        }
        catch (InvalidOperationException ex) { rejected = ex.Message; Console.WriteLine("REJECTED TensorRT FP16: " + rejected); }
        using var profile = JsonDocument.Parse(File.ReadAllText(asr.EndProfiling()));
        var events = profile.RootElement.EnumerateArray().Count(node => node.TryGetProperty("args", out var a) &&
            a.TryGetProperty("provider", out var p) && p.GetString() == "TensorrtExecutionProvider");
        Console.WriteLine("TensorRT execution events: " + events);
        rejected ??= events == 0 ? "No TensorRT subgraphs executed." : null;
        File.WriteAllText(Path.Combine(output, "evaluation.json"), JsonSerializer.Serialize(new
        { runtime = "TensorRT 10.13.3.9", fp16 = true, accepted = rejected is null, reason = rejected, executedTensorRtEvents = events, enabledInGui = false }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine(rejected is null ? "TensorRT small-fixture comparison passed; broader accuracy validation is still required." : "TensorRT remains disabled in the GUI.");
    }
}
