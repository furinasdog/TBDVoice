using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace TBDVoice.Core.Speech;

public sealed class SileroVad : IDisposable
{
    private readonly InferenceSession _session;
    private float[] _state = new float[256];
    private readonly float[] _context = new float[64];
    private float[] _hidden = new float[128];
    private float[] _cell = new float[128];
    public SileroVad(string path)
    {
        using var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
        _session = new(path, options);
    }
    public float Probability(float[] frame)
    {
        if (frame.Length != 512) throw new ArgumentException("VAD 帧须为 512 采样。");
        if (_session.InputMetadata.ContainsKey("x"))
        {
            using var legacy = _session.Run([
                NamedOnnxValue.CreateFromTensor("x", new DenseTensor<float>(frame.Select(x => x / 32768f).ToArray(), [1, 512])),
                NamedOnnxValue.CreateFromTensor("h", new DenseTensor<float>(_hidden, [2, 1, 64])),
                NamedOnnxValue.CreateFromTensor("c", new DenseTensor<float>(_cell, [2, 1, 64]))]);
            _hidden = legacy[1].AsTensor<float>().ToArray(); _cell = legacy[2].AsTensor<float>().ToArray();
            return legacy[0].AsTensor<float>().First();
        }
        var input = new float[576]; _context.CopyTo(input, 0);
        for (var i = 0; i < 512; i++) input[i + 64] = frame[i] / 32768f;
        using var result = _session.Run([
            NamedOnnxValue.CreateFromTensor("input", new DenseTensor<float>(input, [1, 576])),
            NamedOnnxValue.CreateFromTensor("state", new DenseTensor<float>(_state, [2, 1, 128])),
            NamedOnnxValue.CreateFromTensor("sr", new DenseTensor<long>(new[] { 16000L }, Array.Empty<int>()))]);
        _state = result[1].AsTensor<float>().ToArray();
        Array.Copy(input, input.Length - 64, _context, 0, 64);
        return result[0].AsTensor<float>().First();
    }
    public void Reset() { Array.Clear(_state); Array.Clear(_context); Array.Clear(_hidden); Array.Clear(_cell); }
    public void Dispose() => _session.Dispose();
}
