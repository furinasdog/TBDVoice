using NAudio.Wave;

namespace TBDVoice.Desktop.Services;

public sealed class AudioOutput : IDisposable
{
    private readonly BufferedWaveProvider _buffer = new(new WaveFormat(24000, 16, 1))
        { BufferDuration = TimeSpan.FromSeconds(90), DiscardOnBufferOverflow = false, ReadFully = true };
    private readonly WaveOutEvent _output;
    private readonly object _gate = new();
    private bool _stopped, _disposed;
    public bool Playing { get { lock (_gate) return !_stopped && _buffer.BufferedBytes > 0; } }
    public AudioOutput(int device)
    {
        _output = new WaveOutEvent { DeviceNumber = device, DesiredLatency = 80 };
        _output.Init(_buffer); _output.Play();
    }
    public Task AddAsync(byte[] bytes) { lock (_gate) { if (!_stopped) _buffer.AddSamples(bytes, 0, bytes.Length); } return Task.CompletedTask; }
    public async Task DrainAsync(CancellationToken ct)
    {
        while (_buffer.BufferedBytes > 0) await Task.Delay(30, ct);
        await Task.Delay(100, ct);
    }
    public void Stop() { lock (_gate) { if (_stopped) return; _stopped = true; _output.Stop(); _buffer.ClearBuffer(); } }
    public void Dispose() { lock (_gate) { if (_disposed) return; Stop(); _output.Dispose(); _disposed = true; } }
}
