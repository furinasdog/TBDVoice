using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TBDVoice.Core.Speech;

internal static class CudaRuntime
{
    private static readonly object Gate = new();
    private static bool _initialized;
    // The search cookie and native libraries deliberately live until process exit.
    private static nint _directoryCookie;
    private static readonly List<nint> Libraries = [];
    private static readonly List<nint> ExtraDirectories = [];

    internal static void AddLibraryDirectory(string directory)
    {
        Initialize();
        lock (Gate)
        {
            var cookie = AddDllDirectory(Path.GetFullPath(directory));
            if (cookie == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            ExtraDirectories.Add(cookie);
        }
    }

    internal static void Initialize()
    {
        if (!OperatingSystem.IsWindows()) return;
        lock (Gate)
        {
            if (_initialized) return;
            var directory = Path.Combine(AppContext.BaseDirectory, "native", "cuda");
            if (Directory.Exists(directory))
            {
                if (!SetDefaultDllDirectories(0x1000)) throw new Win32Exception(Marshal.GetLastWin32Error());
                _directoryCookie = AddDllDirectory(directory);
                if (_directoryCookie == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
                foreach (var name in new[] { "cudart64_12.dll", "cublasLt64_12.dll", "cublas64_12.dll" })
                    Libraries.Add(NativeLibrary.Load(Path.Combine(directory, name)));
            }
            _initialized = true;
        }
    }

    [DllImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetDefaultDllDirectories(uint flags);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint AddDllDirectory(string directory);
}
