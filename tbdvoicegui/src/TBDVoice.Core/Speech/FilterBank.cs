using System.Numerics;

namespace TBDVoice.Core.Speech;

/// <summary>Kaldi-compatible 16 kHz, 80-bin log-mel frontend (raw PCM scale).</summary>
public sealed class FilterBank
{
    private readonly float[,] _mel = new float[80, 257];
    private readonly double[] _window = Enumerable.Range(0, 400).Select(i => .54 - .46 * Math.Cos(2 * Math.PI * i / 399)).ToArray();
    public FilterBank()
    {
        static double Mel(double hz) => 1127 * Math.Log(1 + hz / 700);
        var low = Mel(20); var high = Mel(8000);
        for (var m = 0; m < 80; m++)
        {
            var left = low + (high - low) * m / 81; var mid = low + (high - low) * (m + 1) / 81;
            var right = low + (high - low) * (m + 2) / 81;
            for (var k = 0; k < 257; k++)
            {
                var x = Mel(k * 16000.0 / 512);
                _mel[m, k] = (float)Math.Max(0, Math.Min((x - left) / (mid - left), (right - x) / (right - mid)));
            }
        }
    }
    public float[] Compute(float[] pcm, int lfrWindow = 7, int lfrShift = 6)
    {
        var frames = (pcm.Length + 80) / 160;
        if (frames < lfrWindow) return [];
        var bank = new float[frames * 80];
        var fft = new Complex[512]; var frame = new double[400];
        for (var t = 0; t < frames; t++)
        {
            var start = t * 160 - 120; double mean = 0;
            for (var i = 0; i < 400; i++)
            {
                var p = start + i;
                while (p < 0 || p >= pcm.Length) p = p < 0 ? -p - 1 : 2 * pcm.Length - p - 1;
                frame[i] = pcm[p]; mean += frame[i];
            }
            mean /= 400;
            for (var i = 399; i >= 0; i--)
                fft[i] = new Complex(((frame[i] - mean) - .97 * (frame[Math.Max(0, i - 1)] - mean)) * _window[i], 0);
            Array.Clear(fft, 400, 112);
            Transform(fft);
            for (var m = 0; m < 80; m++)
            {
                double sum = 0;
                for (var k = 0; k < 257; k++) sum += (fft[k].Real * fft[k].Real + fft[k].Imaginary * fft[k].Imaginary) * _mel[m, k];
                bank[t * 80 + m] = (float)Math.Log(Math.Max(sum, 1.192092896e-7));
            }
        }
        var count = (frames - lfrWindow) / lfrShift + 1;
        var result = new float[count * 80 * lfrWindow];
        for (var i = 0; i < count; i++) Array.Copy(bank, i * lfrShift * 80, result, i * 80 * lfrWindow, 80 * lfrWindow);
        return result;
    }
    private static void Transform(Complex[] data)
    {
        for (int i = 1, j = 0; i < data.Length; i++)
        {
            var bit = data.Length >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) (data[i], data[j]) = (data[j], data[i]);
        }
        for (var size = 2; size <= data.Length; size <<= 1)
        {
            var step = Complex.FromPolarCoordinates(1, -2 * Math.PI / size);
            for (var i = 0; i < data.Length; i += size)
            {
                var w = Complex.One;
                for (var j = 0; j < size / 2; j++)
                {
                    var a = data[i + j]; var b = data[i + j + size / 2] * w;
                    data[i + j] = a + b; data[i + j + size / 2] = a - b; w *= step;
                }
            }
        }
    }
}
