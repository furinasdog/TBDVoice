using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace TBDVoice.RoleStudio.Services;

public sealed record ReferenceClip(string Path, byte[] Data, double Seconds)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Detail => $"{Seconds:0.0} 秒 · WAV";
    public override string ToString() => $"{Name}   {Detail}";
}

public static class ReferenceAudio
{
    public static ReferenceClip Import(string file)
    {
        if (new FileInfo(file).Length > 64 * 1024 * 1024) throw new InvalidDataException("参考音频单个文件不能超过 64 MiB。");
        using var audio = new AudioFileReader(file);
        if (audio.WaveFormat.Channels is not (1 or 2)) throw new InvalidDataException("请选择单声道或双声道参考音频。");
        if (audio.TotalTime.TotalSeconds > 60.1) throw new InvalidDataException("参考音频总时长不能超过 60 秒。");
        ISampleProvider samples = audio;
        if (samples.WaveFormat.Channels == 2) samples = new StereoToMonoSampleProvider(samples);
        samples = new WdlResamplingSampleProvider(samples, 24000);
        using var stream = new MemoryStream();
        long count = 0;
        using (var writer = new WaveFileWriter(new NAudio.Utils.IgnoreDisposeStream(stream), new WaveFormat(24000, 16, 1)))
        {
            var buffer = new float[24000]; int read;
            while ((read = samples.Read(buffer, 0, buffer.Length)) > 0)
            {
                count += read;
                if (count > 60 * 24000) throw new InvalidDataException("参考音频总时长不能超过 60 秒。");
                writer.WriteSamples(buffer, 0, read);
            }
        }
        if (count == 0) throw new InvalidDataException("音频文件没有可用采样。");
        return new("references/" + Guid.NewGuid().ToString("N")[..8] + "-" + SafeName(System.IO.Path.GetFileNameWithoutExtension(file)) + ".wav", stream.ToArray(), count / 24000d);
    }
    private static string SafeName(string name)
    {
        var safe = new string(name.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').Take(48).ToArray());
        return safe.Length == 0 ? "reference" : safe;
    }
    public static ReferenceClip Read(string relative, byte[] data)
    {
        using var reader = new WaveFileReader(new MemoryStream(data));
        if (reader.WaveFormat.Channels is not (1 or 2)) throw new InvalidDataException("参考音频必须是单声道或双声道。");
        return new(relative, data, reader.TotalTime.TotalSeconds);
    }
}

public sealed class ReferencePlayer : IDisposable
{
    private WaveOutEvent? _output;
    private WaveFileReader? _reader;
    public void Play(ReferenceClip clip)
    {
        Stop();
        try
        {
            _reader = new WaveFileReader(new MemoryStream(clip.Data));
            _output = new WaveOutEvent(); _output.Init(_reader); _output.Play();
        }
        catch { Stop(); throw; }
    }
    public void Stop() { _output?.Stop(); _output?.Dispose(); _output = null; _reader?.Dispose(); _reader = null; }
    public void Dispose() => Stop();
}
