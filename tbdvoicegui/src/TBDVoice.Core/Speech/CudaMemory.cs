using System.Runtime.InteropServices;

namespace TBDVoice.Core.Speech;

internal sealed class CudaBuffer : IDisposable
{
    public nint Pointer { get; private set; }
    public long Bytes { get; }
    public CudaBuffer(long bytes)
    {
        if (bytes <= 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        CudaApi.Check(CudaApi.Malloc(out var pointer, checked((nuint)bytes))); Pointer = pointer; Bytes = bytes;
    }
    public void Dispose()
    {
        if (Pointer == 0) return;
        CudaApi.Free(Pointer); Pointer = 0;
    }
}

internal static class CudaApi
{
    internal static void Check(int result)
    {
        if (result != 0) throw new InvalidOperationException("CUDA: " + Marshal.PtrToStringAnsi(GetErrorString(result)));
    }
    [DllImport("cudart64_12", EntryPoint = "cudaMalloc")]
    internal static extern int Malloc(out nint pointer, nuint bytes);
    [DllImport("cudart64_12", EntryPoint = "cudaFree")]
    internal static extern int Free(nint pointer);
    [DllImport("cudart64_12", EntryPoint = "cudaStreamCreateWithFlags")]
    internal static extern int CreateStream(out nint stream, uint flags);
    [DllImport("cudart64_12", EntryPoint = "cudaStreamDestroy")]
    internal static extern int DestroyStream(nint stream);
    [DllImport("cudart64_12", EntryPoint = "cudaStreamSynchronize")]
    internal static extern int Synchronize(nint stream);
    [DllImport("cudart64_12", EntryPoint = "cudaMemsetAsync")]
    internal static extern int Clear(nint destination, int value, nuint bytes, nint stream);
    [DllImport("cudart64_12", EntryPoint = "cudaMemcpyAsync")]
    internal static extern int Copy(nint destination, nint source, nuint bytes, int kind, nint stream);
    [DllImport("cudart64_12", EntryPoint = "cudaGetErrorString")]
    private static extern nint GetErrorString(int result);
}
