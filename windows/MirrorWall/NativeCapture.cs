using System.Runtime.InteropServices;

namespace MirrorWall;

internal static partial class Native
{
    /// <summary>
    /// Keeps a window out of screen captures and shares (OBS, Teams, Zoom, the Snipping Tool): they see what's
    /// behind it, as if it weren't there. For the Stage's controls window, so the people watching the
    /// Stage don't see the controls. Needs Windows 10 version 2004 or newer; elsewhere nothing changes.
    /// </summary>
    public static void ExcludeFromCapture(IntPtr window, bool exclude = true)
    {
        if (window == IntPtr.Zero || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) return;
        try { SetWindowDisplayAffinity(window, exclude ? WDA_EXCLUDEFROMCAPTURE : 0); }
        catch (Exception) { }
    }

    private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    [DllImport("user32.dll")]
    private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
}
