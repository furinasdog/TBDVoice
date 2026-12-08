using System.Text.Json;
using TBDVoice.Core.Speech;

internal static class GpuAccuracyChecks
{
    public static async Task RunAsync(string root)
    {
        var models = Path.Combine(root, "models"); var cases = new List<object>();
        long allocation = 0;
        using (var host = new FunAsrNano(models, AsrExecutionMode.Cuda, null, false))
        using (var resident = new FunAsrNano(models, AsrExecutionMode.Cuda))
        {
            foreach (var name in new[] { "bronya", "march" })
            {
                var bytes = File.ReadAllBytes(Path.Combine(root, ".work", "asr-" + name + ".pcm"));
                var audio = new float[bytes.Length / 2]; for (var i = 0; i < audio.Length; i++) audio[i] = BitConverter.ToInt16(bytes, i * 2);
                foreach (var seconds in new[] { .6, 1.2, 2.4, 4.8, audio.Length / 16000d })
                foreach (var hotwords in new string[][] { [], ["布洛妮娅", "三月七"] })
                {
                    var clip = audio.Take((int)(seconds * 16000)).ToArray();
                    var reference = await host.TranscribeAsync(clip, hotwords, default); var tokens = host.LastGeneratedTokens.ToArray();
                    var actual = await resident.TranscribeAsync(clip, hotwords, default);
                    if (reference != actual || !tokens.SequenceEqual(resident.LastGeneratedTokens))
                        throw new InvalidOperationException($"GPU cache/token mismatch: {name}, {seconds}s, hotwords={hotwords.Length}. Reference={reference}; actual={actual}");
                    var metrics = resident.LastGpuMetrics!;
                    if (metrics.DeviceToHostBytes != metrics.Steps * 12L || (allocation != 0 && allocation != metrics.CacheAllocationId))
                        throw new InvalidOperationException("Unexpected GPU readback or cache reallocation.");
                    allocation = metrics.CacheAllocationId;
                    Console.WriteLine($"PASS resident/host token parity: {name} {seconds:F2}s hotwords={hotwords.Length}; readback={metrics.DeviceToHostBytes}B");
                    cases.Add(new { name, seconds, hotwords, text = actual, tokens, metrics });
                }
            }
            using (var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
            {
                var bytes = File.ReadAllBytes(Path.Combine(root, ".work", "asr-bronya.pcm"));
                var audio = new float[bytes.Length / 2]; for (var i = 0; i < audio.Length; i++) audio[i] = BitConverter.ToInt16(bytes, i * 2);
                try { await resident.TranscribeAsync(audio, [], cancel.Token); throw new InvalidOperationException("Expected native ASR cancellation."); }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { Console.WriteLine("PASS native CUDA cancellation"); }
                var expected = await host.TranscribeAsync(audio, [], default);
                if (await resident.TranscribeAsync(audio, [], default) != expected || resident.LastGpuMetrics!.CacheAllocationId != allocation)
                    throw new InvalidOperationException("Cache was not safely reused after cancellation.");
                Console.WriteLine("PASS cache reset and reuse after cancellation");
            }
        }
        var output = Path.Combine(root, "artifacts", "gpu-optimization", "accuracy.json");
        File.WriteAllText(output, JsonSerializer.Serialize(cases, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"GPU accuracy: {cases.Count} exact token comparisons passed.");
    }
}
