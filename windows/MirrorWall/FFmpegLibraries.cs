using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace MirrorWall;

/// <summary>Finds FFmpeg's libraries, which ship in the app's "ffmpeg" folder.</summary>
internal static class FFmpegLibraries
{
    private static bool loaded;

    /// <summary>Uses the FFmpeg that comes with the receiver (MSYS2's build), or the one beside a
    /// uxplay picked by hand.</summary>
    public static void Load()
    {
        if (loaded) return;
        var folders = new List<string> { Path.Combine(AppPaths.App, "receiver"), Path.Combine(AppPaths.App, "ffmpeg") };
        if (Path.GetDirectoryName(SlotStore.LocateUxPlay(Settings.Current.UxPlayPath)) is { } uxplayFolder) folders.Add(uxplayFolder);
        string folder = folders.FirstOrDefault(candidate => Directory.Exists(candidate) && Directory.EnumerateFiles(candidate, "avcodec-*.dll").Any())
            ?? AppPaths.App;
        ffmpeg.RootPath = folder;
        // So the libraries FFmpeg's own libraries load are found in the same folder.
        SetDllDirectory(folder);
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
