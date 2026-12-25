using System.Runtime.InteropServices;

namespace MirrorWall;

internal static class Instance
{
    public const string AppMutex = @"Local\MirrorWallLite-Running";
    public const string LauncherMutex = @"Local\MirrorWallLite-Unpacking";
    public const string ShowEvent = @"Local\MirrorWallLite-Show";

    public static bool Take(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

    public static void Activate()
    {
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEvent);
        // The freshly launched process can bring the window forward. The event also
        // handles a minimized window or one still being created on the first launch.
        var window = FindWindowW(null, "Mirror Wall Lite");
        if (window != 0) SetForegroundWindow(window);
        show.Set();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint FindWindowW(string? className, string windowName);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);
}
