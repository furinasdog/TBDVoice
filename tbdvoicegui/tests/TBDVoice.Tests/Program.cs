using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text;
using TBDVoice.Core;
using TBDVoice.Core.Cloud;
using TBDVoice.Core.Speech;

var root = Path.GetFullPath(args.FirstOrDefault() ?? ".");
if (Array.IndexOf(args, "--json-interop") is var interopIndex && interopIndex >= 0)
{
    var library = new RoleLibrary(Path.Combine(root, ".work", "json-interop-csharp-" + Guid.NewGuid().ToString("N")));
    var imported = library.Import(args[interopIndex + 1]);
    if (imported.Manifest.Parameters.GetValueOrDefault("scene") != "列车" || !imported.SystemPrompt().Contains("列车", StringComparison.Ordinal))
        throw new InvalidDataException("CLI JSON role template did not survive GUI import.");
    RoleLibrary.Export(imported, args[interopIndex + 2]);
    Console.WriteLine("PASS CLI JSON ZIP -> shared GUI role reader -> JSON ZIP");
    return;
}
if (Array.IndexOf(args, "--tensorrt-int8") is var int8Index && int8Index >= 0) { TensorRtInt8Checks.Run(root, args[int8Index + 1], args[int8Index + 2]); return; }
if (args.Contains("--gpu-accuracy")) { await GpuAccuracyChecks.RunAsync(root); return; }
if (Array.IndexOf(args, "--tensorrt") is var trtIndex && trtIndex >= 0) { await TensorRtChecks.RunAsync(root, args[trtIndex + 1], args[trtIndex + 2]); return; }
if (Array.IndexOf(args, "--benchmark") is var benchmarkIndex && benchmarkIndex >= 0) { await AsrBenchmark.RunAsync(root, args[benchmarkIndex + 1]); return; }
if (args.Contains("--cuda")) { await CudaChecks.RunAsync(root); return; }
if (args.Contains("--cpu-fallback")) { await CudaChecks.VerifyFallbackAsync(root); return; }
var checks = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception(name); Console.WriteLine("PASS " + name); checks++; }
void Reject(Action action, string name)
{
    try { action(); } catch (Exception ex) when (ex is ArgumentException or InvalidDataException) { Check(true, name); return; }
    throw new Exception("Expected rejection: " + name);
}
Check(System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{}", JsonFiles.Options)!.AsrExecution == AsrExecutionMode.Auto, "existing settings default to CUDA-first automatic mode");
var cpuSettings = new AppSettings { AsrExecution = AsrExecutionMode.Cpu };
Check(System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(cpuSettings, JsonFiles.Options), JsonFiles.Options)!.AsrExecution == AsrExecutionMode.Cpu, "ASR execution preference JSON round trip");
Check(SpeechInterruption.IsInterruption("停", "今天我们继续工作。", false), "short stop command can interrupt before final ASR");
Check(!SpeechInterruption.IsInterruption("好的", "今天我们继续工作。", false), "backchannel does not interrupt");
Check(!SpeechInterruption.IsInterruption("今天我们继续工作呀", "今天我们继续工作，然后去拍照片。", false), "similar playback echo does not interrupt");
Check(SpeechInterruption.IsInterruption("换个话题", "今天我们继续工作。", false), "new speech interrupts the reply");
var endpoints = ServiceEndpoints.Parse("https://abc.cn-beijing.maas.aliyuncs.com/compatible-mode/v1/");
Check(endpoints.Chat.AbsoluteUri == "https://abc.cn-beijing.maas.aliyuncs.com/compatible-mode/v1/chat/completions", "workspace HTTP URL");
Check(endpoints.Inference.Scheme == "wss" && endpoints.Inference.AbsolutePath == "/api-ws/v1/inference", "workspace WebSocket URL");
Reject(() => ServiceEndpoints.Parse("https://bailian.console.aliyun.com/?workspace=123"), "reject console URL");
Reject(() => RoleLibrary.LocalPath(root, "../key.txt"), "reject traversal");
Reject(() => RoleLibrary.LocalPath(root, "assets/CON.png"), "reject Windows device path");
var filter = new DialogueFilter();
Check(filter.Push("再见。<ex") == "再见。" && filter.Push("it>") == "" && filter.Ended, "split exit marker");
Check(new DialogueFilter().Push("你好🙂，好久不见。") == "你好，好久不见。", "emoji filtering");
var temp = Path.Combine(root, ".work", "tests-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(temp);
try
{
    var library = new RoleLibrary(Path.Combine(root, "roles"));
    foreach (var role in library.List())
    {
        Check(!role.SystemPrompt().Contains("{{", StringComparison.Ordinal), role.Manifest.Id + " template expansion");
        var zip = Path.Combine(temp, role.Manifest.Id + ".zip"); RoleLibrary.Export(role, zip);
        var imported = new RoleLibrary(Path.Combine(temp, "roles")).Import(zip);
        Check(File.ReadAllText(imported.FilePath(imported.Manifest.Prompt)) == File.ReadAllText(role.FilePath(role.Manifest.Prompt)) &&
            RoleLibrary.ReferenceFiles(imported).Count() == RoleLibrary.ReferenceFiles(role).Count() && imported.Manifest.VoiceRevision == role.Manifest.VoiceRevision,
            role.Manifest.Id + " dialogue role round trip");
    }
    var malicious = Path.Combine(temp, "evil.zip");
    using (var zip = ZipFile.Open(malicious, ZipArchiveMode.Create)) { using var writer = new StreamWriter(zip.CreateEntry("../outside.txt").Open()); writer.Write("bad"); }
    Reject(() => new RoleLibrary(Path.Combine(temp, "evil")).Import(malicious), "ZIP traversal rejection");
    var legacyZip = Path.Combine(temp, "legacy.zip");
    using (var zip = ZipFile.Open(legacyZip, ZipArchiveMode.Create))
    {
        using (var w = new StreamWriter(zip.CreateEntry("role.toml").Open())) w.Write("name = \"Bronya\"\nprompt = \"prompt.md\"\n");
        using (var w = new StreamWriter(zip.CreateEntry("prompt.md").Open())) w.Write("你是布洛妮娅。");
    }
    var migratedRole = new RoleLibrary(Path.Combine(temp, "legacy")).Import(legacyZip);
    Check(migratedRole.Manifest.Id == "bronya" && File.Exists(migratedRole.FilePath("role.json")) && !File.Exists(migratedRole.FilePath("role.toml")), "legacy input is installed as JSON only");
    var migratedDirectory = Path.Combine(temp, "old-directory"); Directory.CreateDirectory(migratedDirectory);
    var legacyText = "name=\"Legacy\"\nprompt=\"prompt.md\"\nprompt_template=\"jinja2\"\ntts_model=\"model-a\"\n[prompt_parameters]\nscene=\"train\"\n";
    File.WriteAllText(Path.Combine(migratedDirectory, "role.toml"), legacyText);
    File.WriteAllText(Path.Combine(migratedDirectory, "prompt.md"), "你好 {{ scene }}。");
    Check(LegacyRoleMigration.ConvertDirectory(migratedDirectory) && !File.Exists(Path.Combine(migratedDirectory, "role.toml")) &&
        File.ReadAllText(Path.Combine(migratedDirectory, ".role-migration", "role.toml.bak")) == legacyText, "one-time directory migration preserves the original as a backup");
    var migratedConfig = RoleLibrary.Load(migratedDirectory);
    Check(migratedConfig.Manifest.Parameters["scene"] == "train" && migratedConfig.Manifest.AdditionalProperties!["ttsModel"].GetString() == "model-a", "migration preserves template parameters and the CLI synthesis model");
    Check(!LegacyRoleMigration.ConvertDirectory(migratedDirectory), "directory migration is idempotent");
    var overridePrompt = Role.RenderPrompt("你好。", migratedConfig.Manifest with { PromptOverrides = new() { ["dialogue"] = "当前场景：{{ scene }}" } });
    Check(overridePrompt.Contains("当前场景：train", StringComparison.Ordinal), "JSON prompt override parameters render in the GUI");
    using (var privateId = System.Text.Json.JsonDocument.Parse("\"account-local-voice\""))
    {
        var privateRole = migratedConfig with { Manifest = migratedConfig.Manifest with { AdditionalProperties = new() { ["voice"] = privateId.RootElement.Clone() } } };
        var privateZip = Path.Combine(temp, "private-filter.zip"); RoleLibrary.Export(privateRole, privateZip);
        using var content = ZipFile.OpenRead(privateZip); using var reader = new StreamReader(content.GetEntry("role.json")!.Open());
        Check(!reader.ReadToEnd().Contains("account-local-voice", StringComparison.Ordinal), "portable JSON excludes account-local voice IDs");
    }
    var collisionZip = Path.Combine(temp, "collision.zip");
    using (var zip = ZipFile.Open(collisionZip, ZipArchiveMode.Create))
    {
        zip.CreateEntry("assets/A.png"); zip.CreateEntry("assets/a.png");
    }
    Reject(() => new RoleLibrary(Path.Combine(temp, "collision")).Import(collisionZip), "ZIP case collision rejection");
    var fixture = "data: {\"choices\":[{\"delta\":{\"content\":\"你好\"}}]}\n\ndata: [DONE]\n\n";
    using var handler = new FixtureHandler(fixture);
    using var cloud = new BailianClient(new() { WorkspaceUrl = "https://abc.cn-beijing.maas.aliyuncs.com", WorkspaceId = "abc" }, "test-key", handler);
    var result = new StringBuilder(); await foreach (var delta in cloud.ReplyAsync([new("user", "你好")], default)) result.Append(delta);
    Check(result.ToString() == "你好" && handler.WorkspaceHeader, "SSE and workspace header");
    using var truncatedHandler = new FixtureHandler("data: {\"choices\":[{\"delta\":{\"content\":\"半句\"}}]}\n\n");
    using var truncated = new BailianClient(new() { WorkspaceUrl = "https://abc.cn-beijing.maas.aliyuncs.com", WorkspaceId = "abc" }, "test-key", truncatedHandler);
    try { await foreach (var delta in truncated.ReplyAsync([new("user", "你好")], default)) { } throw new Exception("truncated SSE accepted"); }
    catch (IOException) { Check(true, "truncated SSE is an error"); }
    if (!args.Contains("--without-models"))
    {
        var tokenizer = new QwenTokenizer(Path.Combine(root, "models", "Qwen3-0.6B", "tokenizer.json"));
        Check(tokenizer.Decode(tokenizer.Encode("语音转写：布洛妮娅，三月七。")) == "语音转写：布洛妮娅，三月七。", "Qwen Chinese BPE round trip");
        using var vad = new SileroVad(Path.Combine(root, "models", "silero_vad.onnx"));
        Check(vad.Probability(new float[512]) < .2, "native Silero silence");
    }
    var previewReceived = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
    var finalTexts = new List<string>(); var previewBeforeFinal = false;
    var live = new StreamingSpeechRecognizer(frame => frame[0] > 0 ? 1 : 0, async (pcm, ct) => { await Task.Delay(1, ct); return "你好，正在转写"; });
    live.PartialTranscript += text => { if (text.Length > 0) previewReceived.TrySetResult(text); };
    live.FinalTranscript += finalTexts.Add;
    async IAsyncEnumerable<float[]> LiveFrames()
    {
        for (var i = 0; i < 48; i++) yield return Enumerable.Repeat(1000f, 512).ToArray();
        await previewReceived.Task.WaitAsync(TimeSpan.FromSeconds(3)); previewBeforeFinal = finalTexts.Count == 0;
        for (var i = 0; i < 25; i++) yield return new float[512];
    }
    await live.RunAsync(LiveFrames(), default);
    Check(previewBeforeFinal && finalTexts.Count == 1 && finalTexts[0].Contains("你好", StringComparison.Ordinal), "ASR preview arrives before silence and commits once");
    var previewStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var previewCancelled = false; var decodeCalls = 0; var stalePreviews = 0; var committed = 0;
    var preempt = new StreamingSpeechRecognizer(frame => frame[0] > 0 ? 1 : 0, async (_, ct) =>
    {
        if (Interlocked.Increment(ref decodeCalls) == 1)
        {
            previewStarted.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
            catch (OperationCanceledException) { previewCancelled = true; throw; }
        }
        return "最终结果";
    });
    preempt.PartialTranscript += text => { if (text.Length > 0) stalePreviews++; };
    preempt.FinalTranscript += _ => committed++;
    async IAsyncEnumerable<float[]> PreemptFrames()
    {
        for (var i = 0; i < 40; i++) yield return Enumerable.Repeat(1000f, 512).ToArray();
        await previewStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        for (var i = 0; i < 25; i++) yield return new float[512];
    }
    await preempt.RunAsync(PreemptFrames(), default);
    Check(previewCancelled && stalePreviews == 0 && committed == 1, "final ASR preempts and suppresses stale previews");
    var early = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var interruptPreview = new StreamingSpeechRecognizer(frame => frame[0] > 0 ? 1 : 0, (_, _) => Task.FromResult("换个话题"), fastPreview: () => true);
    interruptPreview.PartialTranscript += text => { if (text.Length > 0) early.TrySetResult(); };
    async IAsyncEnumerable<float[]> ShortSpeech()
    {
        for (var i = 0; i < 20; i++) yield return Enumerable.Repeat(1000f, 512).ToArray();
        await early.Task.WaitAsync(TimeSpan.FromSeconds(3));
        for (var i = 0; i < 25; i++) yield return new float[512];
    }
    await interruptPreview.RunAsync(ShortSpeech(), default);
    Check(early.Task.IsCompletedSuccessfully, "reply interruption gets a preview before one second of speech");
    if (args.Contains("--asr"))
    {
        var watch = Stopwatch.StartNew();
        using var asr = new FunAsrNano(Path.Combine(root, "models"));
        Check(await asr.TranscribeAsync(new float[16000], [], default) == "", "digital silence does not hallucinate");
        var fixtures = Directory.GetFiles(Path.Combine(root, ".work"), "asr-*.pcm");
        Check(fixtures.Length == 2, "both voice fixtures are present");
        foreach (var path in fixtures)
        {
            var bytes = File.ReadAllBytes(path); var audio = new float[bytes.Length / 2];
            for (var i = 0; i < audio.Length; i++) audio[i] = BitConverter.ToInt16(bytes, i * 2);
            var text = await asr.TranscribeAsync(audio, ["布洛妮娅", "三月七"], default);
            Check(text.Length >= 4, "native ASR " + Path.GetFileName(path)); Console.WriteLine("TRANSCRIPT " + text);
            Check(text.Contains(Path.GetFileName(path).Contains("bronya", StringComparison.Ordinal) ? "工作" : "照片", StringComparison.Ordinal), "ASR expected subject");
        }
        Console.WriteLine("ASR elapsed " + watch.Elapsed);
    }
}
finally { Directory.Delete(temp, true); }
if (args.Contains("--export"))
{
    var directory = Path.Combine(root, "artifacts", "role-packs"); Directory.CreateDirectory(directory);
    foreach (var role in new RoleLibrary(Path.Combine(root, "roles")).List())
    {
        var file = Path.Combine(directory, role.Manifest.Id + ".zip"); RoleLibrary.Export(role, file); Console.WriteLine("EXPORTED " + file);
    }
}
Console.WriteLine($"{checks} checks passed.");

sealed class FixtureHandler(string fixture) : HttpMessageHandler
{
    public bool WorkspaceHeader { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        WorkspaceHeader = request.Headers.GetValues("X-DashScope-WorkSpace").Single() == "abc";
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(fixture, Encoding.UTF8, "text/event-stream") });
    }
}
