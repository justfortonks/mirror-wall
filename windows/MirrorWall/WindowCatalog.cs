using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Windows.Graphics.Capture;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>
/// One window (or a whole screen) that can be captured, as the window list shows it and as the Stage
/// looks for it again after a launch. <see cref="Handle"/> is a window handle, or a monitor handle for a
/// screen, and only means something while that window or screen is there.
/// </summary>
internal sealed record OpenWindow(IntPtr Handle, string Title, string Program, string ProgramName, string? ProgramPath, bool IsMinimized, bool IsScreen, int Width, int Height)
{
    /// <summary>What's remembered of it: the program and the title.</summary>
    public RememberedWindow ToRemembered() => new()
    {
        Program = Program,
        ProgramName = ProgramName,
        Titles = Title.Trim().Length == 0 ? [] : [Title.Trim()],
    };

    public WindowCandidate ToCandidate() => new(IsScreen ? $"screen:{Handle}" : Handle.ToString(), Program, Title);

    /// <summary>The name the Stage and OBS call it by ("Docs - Microsoft Edge", "Screen 2").</summary>
    public string DisplayName => Title.Trim().Length > 0 ? Title.Trim() : ProgramName;
}

/// <summary>
/// The windows open on this PC, for Mirror Wall's own window list (WindowPickerWindow.cs) and for finding
/// a remembered window again. Windows' own capture picker can't do either: it hands over one window
/// and forgets it. Also makes the capture item Windows' screen capture needs from a window or a screen.
/// </summary>
internal static class WindowCatalog
{
    private static readonly Dictionary<string, string> ProgramNames = new(StringComparer.OrdinalIgnoreCase);

    // MARK: Listing

    /// <summary>The windows a person would call windows: visible, with a title, not a tool palette or a
    /// popup, not hidden on another desktop, not Mirror Wall's own. Front to back, minimized ones where
    /// they are in that order.</summary>
    public static List<OpenWindow> Windows()
    {
        var found = new List<OpenWindow>();
        uint own = (uint)Environment.ProcessId;
        EnumWindows((handle, _) =>
        {
            try
            {
                if (Describe(handle, own) is { } window) found.Add(window);
            }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
            {
                // A window that closed while it was being looked at.
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>The screens, numbered the way Windows' display settings number them.</summary>
    public static List<OpenWindow> Screens()
    {
        var found = new List<OpenWindow>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref Rect bounds, IntPtr _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref info)) return true;
            string device = info.Device ?? "";
            string digits = new(device.Where(char.IsAsciiDigit).ToArray());
            string number = digits.Length > 0 ? digits : (found.Count + 1).ToString();
            bool main = (info.Flags & 1) != 0;
            found.Add(new OpenWindow(monitor, main ? $"Screen {number} (main)" : $"Screen {number}", RememberedWindow.ScreenProgram, "Screen", null, false, true,
                bounds.Right - bounds.Left, bounds.Bottom - bounds.Top));
            return true;
        }, IntPtr.Zero);
        found.Sort((a, b) => string.CompareOrdinal(a.Title, b.Title));
        return found;
    }

    private static OpenWindow? Describe(IntPtr handle, uint ownProcess)
    {
        if (!IsWindowVisible(handle)) return null;
        // Hidden on another virtual desktop, or a suspended app's window: listed as visible but not there.
        if (DwmGetWindowAttribute(handle, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return null;
        if (GetWindow(handle, GwOwner) != IntPtr.Zero) return null;
        int style = GetWindowLong(handle, GwlExStyle);
        if ((style & WsExToolWindow) != 0 && (style & WsExAppWindow) == 0) return null;
        if ((style & WsExNoActivate) != 0 && (style & WsExAppWindow) == 0) return null;
        string title = TitleOf(handle);
        if (title.Length == 0) return null;
        GetWindowThreadProcessId(handle, out uint process);
        if (process == ownProcess) return null;
        string className = ClassNameOf(handle);
        if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return null;

        bool minimized = IsIconic(handle);
        GetWindowRect(handle, out Rect bounds);
        int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
        if (!minimized && (width < 40 || height < 40)) return null;

        string? path = PathOf(process);
        string program = path != null ? Path.GetFileName(path).ToLowerInvariant() : "";
        if (program.Length == 0) return null;
        return new OpenWindow(handle, title, program, NameOf(path!, program), path, minimized, false, width, height);
    }

    /// <summary>The program's name as people know it (Google Chrome, not chrome.exe).</summary>
    private static string NameOf(string path, string program)
    {
        lock (ProgramNames)
        {
            if (ProgramNames.TryGetValue(path, out string? known)) return known;
        }
        string name = Path.GetFileNameWithoutExtension(program);
        try
        {
            var version = FileVersionInfo.GetVersionInfo(path);
            if (!string.IsNullOrWhiteSpace(version.FileDescription)) name = version.FileDescription.Trim();
            else if (!string.IsNullOrWhiteSpace(version.ProductName)) name = version.ProductName.Trim();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FileNotFoundException)
        {
        }
        lock (ProgramNames) ProgramNames[path] = name;
        return name;
    }

    // MARK: One window now

    public static bool Exists(IntPtr handle) => IsWindow(handle);

    public static bool ScreenExists(IntPtr handle)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(handle, ref info);
    }

    public static bool IsMinimized(IntPtr handle) => IsIconic(handle);

    /// <summary>Whether a chosen window is being drawn, even when nothing is capturing it.</summary>
    public static StageWindowReadiness Readiness(IntPtr handle, bool isScreen)
    {
        if (isScreen) return ScreenExists(handle) ? StageWindowReadiness.Drawn : StageWindowReadiness.NotOpen;
        if (!Exists(handle)) return StageWindowReadiness.NotOpen;
        if (IsIconic(handle) || !IsWindowVisible(handle) ||
            (DwmGetWindowAttribute(handle, DwmwaCloaked, out int cloaked, sizeof(int)) == 0 && cloaked != 0))
            return StageWindowReadiness.Minimized;
        return GetWindowRect(handle, out var bounds) && bounds.Right > bounds.Left && bounds.Bottom > bounds.Top
            ? StageWindowReadiness.Drawn : StageWindowReadiness.Minimized;
    }

    public static string TitleOf(IntPtr handle)
    {
        int length = GetWindowTextLength(handle);
        if (length <= 0) return "";
        var text = new StringBuilder(length + 1);
        GetWindowText(handle, text, text.Capacity);
        return text.ToString().Trim();
    }

    private static string ClassNameOf(IntPtr handle)
    {
        var text = new StringBuilder(256);
        return GetClassName(handle, text, text.Capacity) > 0 ? text.ToString() : "";
    }

    private static string? PathOf(uint process)
    {
        IntPtr opened = OpenProcess(ProcessQueryLimitedInformation, false, process);
        if (opened == IntPtr.Zero) return null;
        try
        {
            var text = new StringBuilder(1024);
            int size = text.Capacity;
            return QueryFullProcessImageName(opened, 0, text, ref size) ? text.ToString() : null;
        }
        finally
        {
            CloseHandle(opened);
        }
    }

    // MARK: Pictures for the list

    /// <summary>The window's own icon, or its program's. Null if neither can be had.</summary>
    public static BitmapSource? IconOf(OpenWindow window)
    {
        try
        {
            if (!window.IsScreen)
            {
                // The window's own icon, asked politely: a window that doesn't answer in a moment is skipped.
                if (SendMessageTimeout(window.Handle, WmGetIcon, (IntPtr)IconBig, IntPtr.Zero, SmtoAbortIfHung, 100, out IntPtr icon) != IntPtr.Zero && icon != IntPtr.Zero)
                {
                    return FromIcon(icon);
                }
            }
            if (window.ProgramPath != null)
            {
                using var extracted = System.Drawing.Icon.ExtractAssociatedIcon(window.ProgramPath);
                if (extracted != null) return FromIcon(extracted.Handle);
            }
        }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException or COMException or System.ComponentModel.Win32Exception)
        {
        }
        return null;
    }

    private static BitmapSource FromIcon(IntPtr icon)
    {
        var source = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        source.Freeze();
        return source;
    }

    // MARK: Capturing

    /// <summary>The thing Windows' screen capture takes, for a window or a screen. Null if it's gone.</summary>
    public static GraphicsCaptureItem? CreateItem(OpenWindow window) => CreateItem(window.Handle, window.IsScreen);

    public static GraphicsCaptureItem? CreateItem(IntPtr handle, bool isScreen)
    {
        IntPtr factory = IntPtr.Zero, item = IntPtr.Zero;
        try
        {
            if (!isScreen && !IsWindow(handle)) return null;
            Guid factoryId = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
            string name = "Windows.Graphics.Capture.GraphicsCaptureItem";
            Marshal.ThrowExceptionForHR(WindowsCreateString(name, name.Length, out IntPtr text));
            try
            {
                Marshal.ThrowExceptionForHR(RoGetActivationFactory(text, ref factoryId, out factory));
            }
            finally
            {
                WindowsDeleteString(text);
            }
            var interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(factory);
            Guid itemId = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            item = isScreen ? interop.CreateForMonitor(handle, ref itemId) : interop.CreateForWindow(handle, ref itemId);
            return WinRT.MarshalInspectable<GraphicsCaptureItem>.FromAbi(item);
        }
        catch (Exception error)
        {
            // Windows says no for a window that closed a moment ago, or one this app may not capture.
            Debug.WriteLine($"Window capture item: {error.Message}");
            return null;
        }
        finally
        {
            if (item != IntPtr.Zero) Marshal.Release(item);
            if (factory != IntPtr.Zero) Marshal.Release(factory);
        }
    }

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IGraphicsCaptureItemInterop
    {
        IntPtr CreateForWindow(IntPtr window, ref Guid iid);

        IntPtr CreateForMonitor(IntPtr monitor, ref Guid iid);
    }

    // MARK: Windows calls

    private const int GwOwner = 4, GwlExStyle = -20;
    private const int WsExToolWindow = 0x80, WsExAppWindow = 0x40000, WsExNoActivate = 0x08000000;
    private const int DwmwaCloaked = 14;
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint WmGetIcon = 0x7F, SmtoAbortIfHung = 0x2;
    private const int IconBig = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string? Device;
    }

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr data);

    private delegate bool EnumMonitorsProc(IntPtr monitor, IntPtr context, ref Rect bounds, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr context, IntPtr clip, EnumMonitorsProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, int command);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out Rect bounds);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLength(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr window, StringBuilder text, int capacity);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr window, StringBuilder text, int capacity);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint process);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder name, ref int size);

    [DllImport("combase.dll", CharSet = CharSet.Unicode)]
    private static extern int WindowsCreateString(string source, int length, out IntPtr text);

    [DllImport("combase.dll")]
    private static extern int WindowsDeleteString(IntPtr text);

    [DllImport("combase.dll")]
    private static extern int RoGetActivationFactory(IntPtr className, ref Guid iid, out IntPtr factory);
}
