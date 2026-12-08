using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using TBDVoice.Core;
using TBDVoice.Core.Cloud;

namespace TBDVoice.Desktop.Services;

public sealed class AutomaticVoice(SettingsStore store, Func<AppSettings, string, BailianClient>? clientFactory = null, TimeSpan? pollInterval = null)
{
    public async Task<string> PrepareAsync(AppSettings settings, string key, Role role, Action<string> status, CancellationToken ct)
    {
        using var client = clientFactory?.Invoke(settings, key) ?? new BailianClient(settings, key);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(90));
        var registrationKey = store.VoiceKey(settings, key, role);
        var voice = store.Voice(settings, key, role, registrationKey);
        if (voice is null)
        {
            var files = RoleLibrary.ReferenceFiles(role).Select(p => role.FilePath(p, true)).ToArray();
            if (files.Length == 0) { status("角色未提供参考音频，使用默认音色"); return settings.DefaultVoice; }
            status("正在自动上传角色参考音频…");
            var wav = await Task.Run(() => PrepareReference(files), timeout.Token);
            if (store.VoiceKey(settings, key, role) != registrationKey) throw new IOException("参考音频在准备期间发生了变化，请重试。");
            voice = await client.CreateVoiceAsync(wav, "tbdvoice", timeout.Token);
            // Persist before polling, so a restart resumes the same voice instead of uploading again.
            store.SaveVoice(registrationKey, voice);
        }
        status("正在等待角色音色就绪…");
        while (!await client.VoiceReadyAsync(voice, timeout.Token)) await Task.Delay(pollInterval ?? TimeSpan.FromSeconds(2), timeout.Token);
        status("角色音色已就绪"); return voice;
    }
    private static byte[] PrepareReference(string[] files)
    {
        using var stream = new MemoryStream();
        using (var writer = new WaveFileWriter(new NAudio.Utils.IgnoreDisposeStream(stream), new WaveFormat(24000, 16, 1)))
            foreach (var file in files)
            {
                using var audio = new AudioFileReader(file); ISampleProvider source = audio;
                if (source.WaveFormat.Channels == 2) source = new StereoToMonoSampleProvider(source);
                if (source.WaveFormat.Channels != 1) throw new ArgumentException("参考音频须为单声道或双声道。");
                source = new WdlResamplingSampleProvider(source, 24000);
                var buffer = new float[24000]; int count;
                while ((count = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    writer.WriteSamples(buffer, 0, count);
                    if (writer.Length > 60 * 48000) throw new ArgumentException("参考音频总长不能超过 60 秒。");
                }
            }
        if (stream.Length < 5 * 48000) throw new ArgumentException("参考音频至少需要 5 秒清晰人声。");
        return stream.ToArray();
    }
}
