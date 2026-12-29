using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>Lets WPF finish reapplying styles before handling another settings change.
/// Remove when https://github.com/dotnet/wpf/issues/11530 is fixed.</summary>
internal static class ThemeChangeGuard
{
    private const uint WmSettingChange = 0x001A;
    private const uint WmNcDestroy = 0x0082;
    private const string NotifyWindowTitle = "SystemResourceNotifyWindow";

    private static readonly SettingChangeGate Gate = new();
    private static readonly HashSet<nint> SubclassedWindows = [];
    private static readonly SubclassProc Subclass = WindowProc;

    internal static void Install()
    {
        Application.Current.Dispatcher.VerifyAccess();
        var title = new StringBuilder(NotifyWindowTitle.Length + 2);
        EnumThreadWindows(GetCurrentThreadId(), (window, _) =>
        {
            if (!SubclassedWindows.Contains(window)
                && GetWindowText(window, title, title.Capacity) == NotifyWindowTitle.Length
                && title.ToString() == NotifyWindowTitle
                && SetWindowSubclass(window, Subclass, 0, 0))
            {
                SubclassedWindows.Add(window);
            }
            return true;
        }, 0);
    }

    private static nint WindowProc(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data)
    {
        if (message == WmNcDestroy)
        {
            SubclassedWindows.Remove(window);
            RemoveWindowSubclass(window, Subclass, id);
        }
        if (message != WmSettingChange) return DefSubclassProc(window, message, wParam, lParam);
        if (!Gate.TryEnter(window, wParam)) return 0;

        try
        {
            return DefSubclassProc(window, message, wParam, lParam);
        }
        finally
        {
            var held = Gate.Finish();
            if (held.Count > 0) Dispatcher.CurrentDispatcher.BeginInvoke(() =>
            {
                foreach (var change in held)
                {
                    // The original lParam may point to memory that is already gone.
                    if (SubclassedWindows.Contains(change.Window))
                        SendMessage(change.Window, WmSettingChange, change.WParam, 0);
                }
            });
        }
    }

    private delegate bool EnumWindowProc(nint window, nint lParam);
    private delegate nint SubclassProc(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint data);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint threadId, EnumWindowProc callback, nint lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder text, int maxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessage(nint window, uint message, nuint wParam, nint lParam);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(nint window, SubclassProc callback, nuint id, nuint data);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(nint window, SubclassProc callback, nuint id);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
}
