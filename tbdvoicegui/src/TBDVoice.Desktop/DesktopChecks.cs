using System.Text;
using TBDVoice.Core;
using TBDVoice.Desktop.Services;
using TBDVoice.Core.Speech;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using TBDVoice.Core.Cloud;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TBDVoice.Desktop;

internal static class DesktopChecks
{
    public static async Task RunAsync(string root, bool requireCuda = false)
    {
        var log = new StringBuilder();
        void Check(bool value, string name) { if (!value) throw new InvalidOperationException(name); log.AppendLine("PASS " + name); }
        var replayHandler = new ReplyReplayHandler();
        await using (var chat = new ChatSession(new AppSettings { WorkspaceUrl = "https://example.cn-beijing.maas.aliyuncs.com", SpeakReplies = false }, "mock-key", replayHandler))
        {
            var interrupted = false;
            chat.Delta += _ => { if (!interrupted) { interrupted = true; chat.Interrupt(); } };
            var sample = new RoleLibrary(Path.Combine(AppContext.BaseDirectory, "roles")).List().First();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var first = chat.ReplyAsync(sample, "被打断的问题", null);
            try { await first.WaitAsync(timeout.Token); throw new InvalidOperationException("Expected interrupted reply"); }
            catch (OperationCanceledException) when (interrupted && !timeout.IsCancellationRequested) { }
            Check(interrupted, "speech interruption cancels the active streamed reply (mock HTTP)");
            await chat.ReplyAsync(sample, "换个话题", null).WaitAsync(timeout.Token);
            using var request = JsonDocument.Parse(replayHandler.SecondBody);
            var context = string.Join("\n", request.RootElement.GetProperty("messages").EnumerateArray().Select(message => message.GetProperty("content").GetString()));
            Check(replayHandler.Requests == 2 && context.Contains("被打断的问题", StringComparison.Ordinal) &&
                context.Contains("回复被用户打断", StringComparison.Ordinal), "new reply starts after cancellation and retains interrupted context");
        }
        var isolated = Path.Combine(root, "profile-" + Guid.NewGuid().ToString("N"));
        var store = new SettingsStore(isolated);
        var settings = new AppSettings { WorkspaceUrl = "https://example.cn-beijing.maas.aliyuncs.com", ModelDirectory = SettingsStore.FindModels() };
        const string key = "sk-local-verification-only";
        store.Save(settings, key);
        Check(store.ReadKey() == key && store.Load() == settings, "DPAPI settings round trip");
        Check(!File.ReadAllText(Path.Combine(isolated, "settings.json")).Contains(key, StringComparison.Ordinal) &&
            !Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(isolated, "credentials.dat"))).Contains(key, StringComparison.Ordinal), "no plaintext key on disk");
        var library = store.InstallRoles(); var roles = library.List();
        Check(roles.Count == 2, "bundled roles install in isolated profile");
        ReferenceUpdateChecks.Run(isolated, settings, key, Check);
        var role = roles[0]; store.SaveVoice(settings, key, role, "test-voice");
        Check(store.Voice(settings, key, role) == "test-voice" && store.Voice(settings, "other-key", role) is null &&
            store.Voice(settings with { TtsModel = "other-model" }, key, role) is null, "voice records are scoped to account and model");
        var prompt = role.FilePath(role.Manifest.Prompt, true); File.AppendAllText(prompt, "\nlocal modification"); store.InstallRoles();
        Check(File.ReadAllText(prompt).EndsWith("local modification", StringComparison.Ordinal), "existing role modifications are preserved");
        var replay = new EnrollmentReplay();
        var automaticStore = new SettingsStore(Path.Combine(isolated, "automatic-voice"));
        var automatic = new AutomaticVoice(automaticStore, (s, k) => new BailianClient(s, k, new EnrollmentHandler(replay)), TimeSpan.FromMilliseconds(1));
        var revisedMarch = roles.Single(r => r.Manifest.Id == "march-7th");
        var legacyMarchKey = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(
            settings.Endpoints().Origin + "|" + settings.WorkspaceId + "|" + key + "|" + settings.TtsModel + "|" + revisedMarch.Manifest.Id)));
        JsonFiles.Write(Path.Combine(automaticStore.Root, "voices.json"), new Dictionary<string, string> { [legacyMarchKey] = "legacy-electronic-voice" });
        var firstVoice = await automatic.PrepareAsync(settings, key, revisedMarch, _ => { }, default);
        var resumedVoice = await automatic.PrepareAsync(settings, key, revisedMarch, _ => { }, default);
        Check(firstVoice == resumedVoice && replay.Creates == 1 && replay.Queries >= 3 && replay.ValidAudio, "automatic voice upload, readiness polling and reuse (mock HTTP)");
        var pendingStore = new SettingsStore(Path.Combine(isolated, "pending-voice"));
        using var cancelledPoll = new CancellationTokenSource();
        var pendingReplay = new EnrollmentReplay { OnQuery = () => cancelledPoll.Cancel() };
        var pendingAutomatic = new AutomaticVoice(pendingStore, (s, k) => new BailianClient(s, k, new EnrollmentHandler(pendingReplay)), TimeSpan.FromMilliseconds(1));
        try { await pendingAutomatic.PrepareAsync(settings, key, role, _ => { }, cancelledPoll.Token); throw new InvalidOperationException("Expected a cancelled deployment poll"); }
        catch (OperationCanceledException) when (cancelledPoll.IsCancellationRequested) { }
        pendingReplay.OnQuery = null;
        var recovered = await pendingAutomatic.PrepareAsync(settings, key, role, _ => { }, default);
        Check(recovered == "automatic-test-voice" && pendingReplay.Creates == 1, "cancelled voice deployment resumes without another upload");
        Check(roles.All(r => r.Manifest.Avatar.Length == 0 && r.Manifest.Portrait.Length == 0 && r.Manifest.Scene.Length == 0 && r.Manifest.IdleVideo.Length == 0), "bundled roles have no visual media");
        float[]? profileAudio = null;
        using (var asr = await Task.Run(() => new FunAsrNano(SettingsStore.FindModels(), requireCuda ? AsrExecutionMode.Cuda : AsrExecutionMode.Auto)))
        {
        if (requireCuda) Check(asr.Backend.Provider == "CUDA", "published app initializes native CUDA without CPU fallback");
        log.AppendLine("ASR backend: " + asr.Backend.Provider);
        foreach (var character in roles)
        {
            using var reader = new AudioFileReader(character.FilePath(RoleLibrary.ReferenceFiles(character).First(), true));
            ISampleProvider source = reader;
            if (source.WaveFormat.Channels == 2) source = new StereoToMonoSampleProvider(source);
            source = new WdlResamplingSampleProvider(source, 16000);
            var samples = new List<float>(); var buffer = new float[16000]; int count;
            while ((count = source.Read(buffer, 0, buffer.Length)) > 0) samples.AddRange(buffer.Take(count).Select(x => x * 32768f));
            profileAudio = samples.Take(32000).ToArray();
            // Enrollment references can be up to 60 seconds; ASR has a smaller token context per segment.
            var transcription = new StringBuilder();
            foreach (var segment in samples.Chunk(8 * 16000)) transcription.Append(await asr.TranscribeAsync(segment, character.Manifest.Hotwords, default));
            var text = transcription.ToString();
            Check(text.Contains(character.Manifest.Id == "bronya" ? "工作" : "照片", StringComparison.Ordinal), "published native ASR " + character.Manifest.Id);
        }
        var march = roles.Single(r => r.Manifest.Id == "march-7th");
        using (var reader = new AudioFileReader(march.FilePath(RoleLibrary.ReferenceFiles(march).First(), true)))
        using (var vad = new SileroVad(Path.Combine(SettingsStore.FindModels(), "silero_vad.onnx")))
        {
            ISampleProvider source = new WdlResamplingSampleProvider(reader, 16000);
            var previews = 0; var finals = new List<string>(); var previewBeforeFinal = false;
            var live = new StreamingSpeechRecognizer(vad.Probability, (audio, ct) => asr.TranscribeAsync(audio, march.Manifest.Hotwords, ct));
            live.PartialTranscript += text => { if (text.Length > 0) { Interlocked.Increment(ref previews); if (finals.Count == 0) previewBeforeFinal = true; } };
            live.FinalTranscript += finals.Add;
            async IAsyncEnumerable<float[]> Frames()
            {
                var buffer = new float[512]; int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    var frame = new float[512]; for (var i = 0; i < read; i++) frame[i] = buffer[i] * 32768;
                    yield return frame; await Task.Delay(32);
                }
            }
            await live.RunAsync(Frames(), default);
            Check(previews > 0 && previewBeforeFinal && string.Join("", finals).Contains("照片", StringComparison.Ordinal),
                $"native audio replay shows partial text before final ASR (previews={previews}, finals={finals.Count}, text={string.Join("", finals)})");
            log.AppendLine($"ASR replay: {previews} partial updates, {finals.Count} final transcripts.");
        }
        }
        if (requireCuda)
        {
            using var profileAsr = new FunAsrNano(SettingsStore.FindModels(), AsrExecutionMode.Cuda, root);
            await profileAsr.TranscribeAsync(profileAudio!, [], default);
            using var profile = JsonDocument.Parse(File.ReadAllText(profileAsr.EndProfiling()));
            var cudaMath = profile.RootElement.EnumerateArray().Count(node => node.TryGetProperty("args", out var args) &&
                args.TryGetProperty("provider", out var provider) && provider.GetString() == "CUDAExecutionProvider" &&
                args.TryGetProperty("op_name", out var op) && op.GetString() is "MatMul" or "FusedMatMul" or "Gemm");
            Check(cudaMath > 0 && profileAsr.Backend.Provider == "CUDA", "published audio replay executes matrix kernels on CUDA");
            var gpuSelection = profile.RootElement.EnumerateArray().Any(node => node.TryGetProperty("args", out var args) &&
                args.TryGetProperty("provider", out var provider) && provider.GetString() == "CUDAExecutionProvider" &&
                args.TryGetProperty("op_name", out var op) && op.GetString() == "ArgMax");
            Check(gpuSelection && profileAsr.LastGpuMetrics!.DeviceToHostBytes == profileAsr.LastGpuMetrics.Steps * 12L, "published GPU token selection and scalar-only readback");
            log.AppendLine($"CUDA matrix kernel events: {cudaMath}");
        }
        File.WriteAllText(Path.Combine(root, "desktop-checks.txt"), log.ToString());
    }
}

file sealed class ReplyReplayHandler : HttpMessageHandler
{
    public int Requests { get; private set; }
    public string SecondBody { get; private set; } = "";
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests++;
        if (Requests == 1) return new(HttpStatusCode.OK) { Content = new StreamContent(new CancellableReplyStream()) };
        SecondBody = await request.Content!.ReadAsStringAsync(ct);
        return new(HttpStatusCode.OK) { Content = new StringContent("data: {\"choices\":[{\"delta\":{\"content\":\"新的回复\"}}]}\n\ndata: [DONE]\n\n", Encoding.UTF8, "text/event-stream") };
    }
}

file sealed class CancellableReplyStream : Stream
{
    private readonly byte[] _packet = Encoding.UTF8.GetBytes("data: {\"choices\":[{\"delta\":{\"content\":\"尚未说完的回复\"}}]}\n\n");
    private int _offset;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => _offset; set => throw new NotSupportedException(); }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_offset < _packet.Length)
        {
            var length = Math.Min(buffer.Length, _packet.Length - _offset); _packet.AsMemory(_offset, length).CopyTo(buffer); _offset += length; return length;
        }
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); return 0;
    }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

file sealed class EnrollmentReplay { public int Creates; public int Queries; public bool ValidAudio; public Action? OnQuery; }
file sealed class EnrollmentHandler(EnrollmentReplay replay) : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var input = doc.RootElement.GetProperty("input"); var action = input.GetProperty("action").GetString();
        if (action == "create_voice")
        {
            replay.Creates++;
            var data = Convert.FromBase64String(input.GetProperty("url").GetString()!.Split(',')[1]);
            replay.ValidAudio = Encoding.ASCII.GetString(data, 0, 4) == "RIFF" && BitConverter.ToInt32(data, 24) == 24000;
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { output = new { voice_id = "automatic-test-voice" } }) };
        }
        replay.Queries++;
        replay.OnQuery?.Invoke();
        return new(HttpStatusCode.OK) { Content = JsonContent.Create(new { output = new { status = replay.Queries == 1 ? "DEPLOYING" : "OK" } }) };
    }
}
