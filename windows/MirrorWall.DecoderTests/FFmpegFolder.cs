using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace MirrorWall;

internal static class FFmpegFolder
{
    public static void Load()
    {
#if WINDOWS
        FFmpegLibraries.Load(FromEnvironment());
#else
        FFmpegLibraries.Load();
#endif
    }

    internal static string FromEnvironment()
    {
        string? folder = Environment.GetEnvironmentVariable("MIRRORWALL_FFMPEG_DIR");
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            throw new InvalidOperationException("Set MIRRORWALL_FFMPEG_DIR to the folder with FFmpeg 9's libraries (avcodec-63.dll, or libavcodec.so.63).");
        return folder;
    }
}

#if !WINDOWS
/// <summary>Stands in for the app's FFmpegLibraries (which reads the app's settings) in the tests.</summary>
internal static class FFmpegLibraries
{
    private static bool loaded;

    /// <summary>Points FFmpeg.AutoGen at the folder named by MIRRORWALL_FFMPEG_DIR.</summary>
    public static void Load()
    {
        if (loaded) return;
        string folder = FFmpegFolder.FromEnvironment();
        ffmpeg.RootPath = folder;
        // As the app does, so the libraries FFmpeg's own libraries load are found in the same folder.
        if (OperatingSystem.IsWindows()) SetDllDirectory(folder);
        loaded = true;
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string path);

    public static unsafe string Describe(int status)
    {
        const int size = 256;
        byte* buffer = stackalloc byte[size];
        ffmpeg.av_strerror(status, buffer, size);
        return Marshal.PtrToStringUTF8((IntPtr)buffer) ?? status.ToString();
    }
}
#endif
