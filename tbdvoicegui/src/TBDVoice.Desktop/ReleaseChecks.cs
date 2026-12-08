using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using TBDVoice.Core;
using TBDVoice.Core.Speech;
using TBDVoice.Desktop.Services;

namespace TBDVoice.Desktop;

internal static class ReleaseChecks
{
    internal static async Task RunAsync(string output, bool requireCuda, string? audioPath)
    {
        Directory.CreateDirectory(output); var report = new StringBuilder();
        void Check(bool value, string message) { if (!value) throw new InvalidDataException(message); report.AppendLine("PASS " + message); }
        var root = AppContext.BaseDirectory;
        foreach (var file in new[] { "LICENSE", "NOTICE", "Licenses/ONNXRuntime-MIT.txt", "Licenses/Models-Apache-2.0.txt", "Licenses/Silero-VAD-MIT.txt" })
            Check(File.Exists(Path.Combine(root, file)), "release notice present: " + file);
        var roles = new RoleLibrary(Path.Combine(root, "roles")).List();
        Check(roles.Count > 0 && roles.All(role => role.SystemPrompt().Length > 0), "bundled JSON role templates load");
        Check(roles.All(role => !RoleLibrary.ReferenceFiles(role).Any()), "public release contains no game reference recordings");
        Check(!Directory.Exists(Path.Combine(root, "native", "cuda")), "NVIDIA runtime binaries are supplied separately");
        var models = Path.Combine(root, "models");
        foreach (var manifestPath in Directory.GetFiles(models, "*manifest.json"))
        {
            using var manifest = JsonDocument.Parse(File.ReadAllText(manifestPath));
            foreach (var item in manifest.RootElement.GetProperty("files").EnumerateArray())
            {
                var relative = item.GetProperty("path").GetString()!;
                var path = RoleLibrary.LocalPath(models, relative, true);
                using var file = File.OpenRead(path);
                Check(Convert.ToHexString(SHA256.HashData(file)).Equals(item.GetProperty("sha256").GetString(), StringComparison.OrdinalIgnoreCase), "model SHA-256: " + relative);
            }
        }
        using var asr = new FunAsrNano(models, requireCuda ? AsrExecutionMode.Cuda : AsrExecutionMode.Auto);
        Check(asr.Backend.Provider == (requireCuda ? "CUDA" : "CPU"), "native release ASR backend: " + asr.Backend.Provider);
        Check(await asr.TranscribeAsync(new float[16000], [], default) == "", "digital silence stays empty");
        using var vad = new SileroVad(Path.Combine(models, "silero_vad.onnx"));
        Check(vad.Probability(new float[512]) < .2, "native VAD rejects silence");
        if (audioPath is not null)
        {
            using var reader = new AudioFileReader(audioPath);
            ISampleProvider source = reader;
            if (source.WaveFormat.Channels == 2) source = new StereoToMonoSampleProvider(source);
            source = new WdlResamplingSampleProvider(source, 16000);
            var samples = new List<float>(); var buffer = new float[16000]; int count;
            while (samples.Count < 8 * 16000 && (count = source.Read(buffer, 0, buffer.Length)) > 0)
                samples.AddRange(buffer.Take(Math.Min(count, 8 * 16000 - samples.Count)).Select(value => value * 32768f));
            var text = await asr.TranscribeAsync(samples.ToArray(), [], default);
            Check(!string.IsNullOrWhiteSpace(text), "local reference audio decodes with the packaged native runtime");
            report.AppendLine("Transcript: " + text);
        }
        File.WriteAllText(Path.Combine(output, "release-checks.txt"), report.ToString());
    }
}
