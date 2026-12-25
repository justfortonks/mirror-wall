using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FFmpeg.AutoGen;

namespace MirrorWall;

internal static class FFmpegLibraries
{
    public static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "receiver");
    private static bool loaded;

    public static void Load()
    {
        if (loaded) return;
        DynamicallyLoadedBindings.FunctionResolver = new ReceiverResolver();
        DynamicallyLoadedBindings.ThrowErrorIfFunctionNotFound = true;
        FunctionResolverBase.LibraryDependenciesMap["avcodec"] = new[] { "avutil" };
        ffmpeg.RootPath = Folder;
        // RootPath alone doesn't load anything. Call into each DLL, including the scaler
        // which VideoDecoder otherwise first uses when a phone sends a picture.
        Verify("avutil", ffmpeg.avutil_version());
        Verify("avcodec", ffmpeg.avcodec_version());
        Verify("swscale", ffmpeg.swscale_version());
        Verify("avformat", ffmpeg.avformat_version());
        loaded = true;
    }

    private static void Verify(string library, uint version)
    {
        string expected = Path.Combine(Folder, $"{library}-{version >> 16}.dll");
        using var self = Process.GetCurrentProcess();
        if (!self.Modules.Cast<ProcessModule>().Any(m => string.Equals(m.FileName, expected, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Can’t load {library} from the receiver folder.");
    }

    // AutoGen's default Windows resolver uses ANSI paths. Resolve dependencies
    // beside the packaged DLL or in System32, even under a Unicode user profile.
    private sealed class ReceiverResolver : FFmpeg.AutoGen.Native.WindowsFunctionResolver
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern IntPtr LoadLibraryExW(string path, IntPtr file, uint flags);

        protected override IntPtr LoadNativeLibrary(string path)
        {
            const uint dllLoadDir = 0x100, system32 = 0x800;
            var module = LoadLibraryExW(path, IntPtr.Zero, dllLoadDir | system32);
            if (module == IntPtr.Zero)
                throw new InvalidOperationException($"Can’t load {Path.GetFileName(path)} (Windows error {Marshal.GetLastWin32Error()}).");
            return module;
        }
    }

    public static unsafe string Describe(int status)
    {
        const int size = 256;
        byte* buffer = stackalloc byte[size];
        if (ffmpeg.av_strerror(status, buffer, size) < 0) return status.ToString();
        int length = 0;
        while (length < size && buffer[length] != 0) length++;
        return Encoding.UTF8.GetString(buffer, length);
    }
}
