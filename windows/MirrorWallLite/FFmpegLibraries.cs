using System.Diagnostics;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace MirrorWall;

internal static class FFmpegLibraries
{
    public static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "receiver");
    private static bool loaded;

    public static void Load()
    {
        if (loaded) return;
        if (!SetDllDirectory(Folder)) throw new InvalidOperationException("Can’t load receiver libraries.");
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool SetDllDirectory(string path);

    public static unsafe string Describe(int status)
    {
        const int size = 256;
        byte* buffer = stackalloc byte[size];
        ffmpeg.av_strerror(status, buffer, size);
        return Marshal.PtrToStringUTF8((IntPtr)buffer) ?? status.ToString();
    }
}
