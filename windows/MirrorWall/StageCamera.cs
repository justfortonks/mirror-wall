using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace MirrorWall;

/// <summary>
/// The Stage as a camera: Teams, Zoom and the Camera app list "Mirror Wall Stage" among the PC's
/// cameras, and what they get from it is the Stage, whichever scene is showing. The picture is drawn
/// off screen (<see cref="StageCameraScene"/>) 30 times a second, but only while an app has the camera
/// open, and goes to MirrorCamera.dll, which hands it to Windows' camera service over a pipe (the
/// service can't see the app's windows or memory). Windows 11 only: earlier Windows has no virtual
/// cameras. See windows/MirrorCamera.
/// </summary>
internal sealed class StageCamera
{
    /// <summary>What apps call the camera. The Stage's own camera list leaves it out.</summary>
    public const string CameraName = "Mirror Wall Stage";

    // Windows may add its own suffix, e.g. "Mirror Wall Stage (Windows Virtual Camera)".
    public static bool IsOwnCamera(string name) => name.StartsWith(CameraName, StringComparison.OrdinalIgnoreCase);

    /// <summary>False before Windows 11, or if the app was built without MirrorCamera.dll: the menu item is hidden.</summary>
    public static bool IsAvailable { get; } = DetectAvailability();

    private static bool DetectAvailability()
    {
        if (Environment.OSVersion.Version.Build < 22000) return false;
        try { return Native.Supported() == 1; }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return false; }
    }

    private readonly SlotStore store;
    private readonly Settings settings = Settings.Current;
    private readonly byte[] pixels = new byte[StageCameraScene.Width * StageCameraScene.Height * 4];
    private readonly DispatcherTimer watch = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer frames = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private StageCameraScene? scene;
    private bool on;
    private bool inUse;
    private int drawn;
    private double drawMilliseconds;
    private double slowestMilliseconds;

    public StageCamera(SlotStore store)
    {
        this.store = store;
        watch.Tick += (_, _) => Watch();
        frames.Tick += (_, _) => Draw();
    }

    /// <summary>Whether the camera is in Windows' list (the Stage as Camera menu item is ticked).</summary>
    public bool IsOn => on;

    /// <summary>Whether some app has the camera open right now.</summary>
    public bool InUse => inUse;

    /// <summary>The camera was turned on or off, so the Stage's button can follow.</summary>
    public event Action? Changed;

    /// <summary>Called once the app has started: turns the camera on again if it was on last time.</summary>
    public void StartIfWanted()
    {
        if (settings.StageAsCamera && IsAvailable) TurnOn(null, quiet: true);
    }

    public void Toggle(Window? owner)
    {
        if (on) TurnOff();
        else TurnOn(owner, quiet: false);
    }

    private void TurnOn(Window? owner, bool quiet)
    {
        if (on || !IsAvailable) return;
        try
        {
            if (Native.Registered() != 1 && !Register(owner, quiet)) return;
            int result = Native.Start();
            CameraLog.Write($"start: 0x{result:X8}");
            if (result != 0)
            {
                Failed(owner, quiet, $"Couldn't start the camera (error 0x{result:X8}).");
                return;
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Failed(owner, quiet, "This copy of Mirror Wall has no camera in it.");
            return;
        }
        on = true;
        inUse = false;
        if (!settings.StageAsCamera)
        {
            settings.StageAsCamera = true;
            settings.Save();
        }
        watch.Start();
        Changed?.Invoke();
    }

    public void TurnOff()
    {
        if (!on) return;
        on = false;
        watch.Stop();
        frames.Stop();
        try { Native.Stop(); }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { }
        if (inUse)
        {
            inUse = false;
            store.Stage.SetOutputRunning(false);
        }
        scene = null;
        settings.StageAsCamera = false;
        settings.Save();
        CameraLog.Write("stopped");
        Changed?.Invoke();
    }

    /// <summary>Leaves the camera as it is in settings, for quitting: so it comes back next launch.</summary>
    public void Shutdown()
    {
        if (!on) return;
        watch.Stop();
        frames.Stop();
        try { Native.Stop(); }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { }
        on = false;
    }

    private void Failed(Window? owner, bool quiet, string message)
    {
        CameraLog.Write(message);
        settings.StageAsCamera = false;
        settings.Save();
        if (quiet) return;
        string text = $"{message}\n\nIt needs Windows 11, and Mirror Wall installed with its installer. Help › Collect Logs… saves what happened.";
        if (owner?.IsVisible == true) MessageBox.Show(owner, text, "Stage as Camera", MessageBoxButton.OK, MessageBoxImage.Warning);
        else MessageBox.Show(text, "Stage as Camera", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    /// <summary>The installer registers the camera with Windows. Where that hasn't happened (a copy that was
    /// only unzipped, or moved), this does it, which Windows asks an administrator to allow.</summary>
    private bool Register(Window? owner, bool quiet)
    {
        string dll = Path.Combine(AppPaths.App, "MirrorCamera.dll");
        try
        {
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "regsvr32.exe"), $"/s \"{dll}\"") { Verb = "runas", UseShellExecute = true };
            using var process = Process.Start(start);
            process?.WaitForExit(20000);
            CameraLog.Write($"registered {dll}: exit {process?.ExitCode}");
        }
        catch (Win32Exception error)
        {
            // The administrator prompt was cancelled, or isn't allowed here.
            Failed(owner, quiet, error.NativeErrorCode == 1223 ? "The camera needs administrator permission to be added to Windows." : $"Couldn't add the camera to Windows ({error.Message}).");
            return false;
        }
        if (Native.Registered() == 1) return true;
        Failed(owner, quiet, "Windows didn't take the camera.");
        return false;
    }

    // MARK: While an app has the camera

    /// <summary>Notices an app opening or closing the camera: pictures are drawn only while one has it.</summary>
    private void Watch()
    {
        bool connected;
        try { connected = Native.Connected() == 1; }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { connected = false; }
        if (connected == inUse) return;
        inUse = connected;
        CameraLog.Write(connected ? "an app opened the camera" : "the camera was closed");
        store.Stage.SetOutputRunning(connected);
        if (connected)
        {
            drawn = 0;
            drawMilliseconds = 0;
            slowestMilliseconds = 0;
            frames.Start();
        }
        else
        {
            frames.Stop();
        }
    }

    private void Draw()
    {
        // Settings › Wall & Stage › Stage as Camera › Frame rate, applied at once.
        var wanted = TimeSpan.FromMilliseconds(settings.StageCameraFrameRate == 15 ? 66 : 33);
        if (frames.Interval != wanted) frames.Interval = wanted;
        var timer = Stopwatch.StartNew();
        try
        {
            scene ??= new StageCameraScene(store);
            scene.Render(pixels);
            Native.Send(pixels, StageCameraScene.Width, StageCameraScene.Height, StageCameraScene.Width * 4);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // One bad picture must not take the app down; the camera repeats the last one.
            CameraLog.Write($"couldn't draw a picture: {error.GetType().Name}: {error.Message}");
            scene = null;
            return;
        }
        double elapsed = timer.Elapsed.TotalMilliseconds;
        drawMilliseconds += elapsed;
        slowestMilliseconds = Math.Max(slowestMilliseconds, elapsed);
        if (++drawn % 300 == 0)
        {
            CameraLog.Write($"drew {drawn} pictures, {drawMilliseconds / 300:F1} ms each on average, {slowestMilliseconds:F1} ms at the slowest, in the last 300");
            drawMilliseconds = 0;
            slowestMilliseconds = 0;
        }
    }

    /// <summary>windows/MirrorCamera: the camera, and the sender the app feeds it through.</summary>
    private static class Native
    {
        [DllImport("MirrorCamera.dll", EntryPoint = "mw_camera_supported")]
        public static extern int Supported();

        [DllImport("MirrorCamera.dll", EntryPoint = "mw_camera_registered")]
        public static extern int Registered();

        [DllImport("MirrorCamera.dll", EntryPoint = "mw_camera_start")]
        public static extern int Start();

        [DllImport("MirrorCamera.dll", EntryPoint = "mw_camera_stop")]
        public static extern void Stop();

        [DllImport("MirrorCamera.dll", EntryPoint = "mw_camera_connected")]
        public static extern int Connected();

        [DllImport("MirrorCamera.dll", EntryPoint = "mw_camera_send")]
        public static extern void Send(byte[] bgra, int width, int height, int stride);
    }
}

/// <summary>camera.log in the logs folder: what the app saw (the camera's own log, which the camera service
/// writes, is C:\ProgramData\Mirror Wall\camera.log).</summary>
internal static class CameraLog
{
    private static readonly object Gate = new();

    public static void Write(string message)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(AppPaths.Logs);
                string path = Path.Combine(AppPaths.Logs, "camera.log");
                if (File.Exists(path) && new FileInfo(path).Length > 300_000) File.Move(path, path + ".old", overwrite: true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
