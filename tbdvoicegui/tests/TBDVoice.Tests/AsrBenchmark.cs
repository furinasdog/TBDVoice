using System.Diagnostics;
using System.Text.Json;
using TBDVoice.Core.Speech;

internal static class AsrBenchmark
{
    public static async Task RunAsync(string root, string destination)
    {
        using var asr = new FunAsrNano(Path.Combine(root, "models"), AsrExecutionMode.Cuda);
        var results = new List<object>();
        foreach (var name in new[] { "bronya", "march" })
        {
            var bytes = File.ReadAllBytes(Path.Combine(root, ".work", "asr-" + name + ".pcm"));
            var audio = new float[bytes.Length / 2];
            for (var i = 0; i < audio.Length; i++) audio[i] = BitConverter.ToInt16(bytes, i * 2);
            var texts = new List<string>(); var elapsed = new List<double>();
            for (var run = 0; run < 4; run++)
            {
                var watch = Stopwatch.StartNew();
                var text = await asr.TranscribeAsync(audio, ["布洛妮娅", "三月七"], default);
                Console.WriteLine($"{name} run {run}: {watch.Elapsed.TotalMilliseconds:F0}ms {text}");
                texts.Add(text); if (run > 0) elapsed.Add(watch.Elapsed.TotalMilliseconds);
            }
            if (texts.Distinct().Count() != 1) throw new InvalidOperationException("Non-deterministic ASR benchmark output.");
            results.Add(new { name, audioSeconds = audio.Length / 16000d, text = texts[0], milliseconds = elapsed, medianMilliseconds = elapsed.Order().ElementAt(1), metrics = asr.LastGpuMetrics });
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        File.WriteAllText(destination, JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
    }
}
