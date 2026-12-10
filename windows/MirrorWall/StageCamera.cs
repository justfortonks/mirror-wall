using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace MirrorWall;

/// <summary>
/// The Stage as a camera: Teams, Zoom and the Camera app list "Mirror Wall Stage" among the PC's
/// cameras, and what they get from it is the Stage, whichever scene is showing. There is a second one,
/// "Mirror Wall Stage (Small)" (640 × 360, 15 pictures a second), to pick on a poor connection. The
/// picture is drawn off screen (<see cref="StageCameraScene"/>) 30 times a second, but only while an app
/// has a camera open, and goes to MirrorCamera.dll (MirrorCameraSmall.dll for the small one), which hands
/// it to Windows' camera service over a pipe (the service can't see the app's windows or memory).
/// Windows 11 only: earlier Windows has no virtual cameras. See windows/MirrorCamera.
/// </summary>
internal sealed class StageCamera
{
    /// <summary>What apps call the camera (the small one adds " (Small)"). The Stage's own camera list leaves both out.</summary>
    public const string CameraName = "Mirror Wall Stage";

    // Windows may add its own suffix, e.g. "Mirror Wall Stage (Windows Virtual Camera)".
    public static bool IsOwnCamera(string name) => name.StartsWith(CameraName, StringComparison.OrdinalIgnoreCase);

    /// <summary>False before Windows 11, or if the app was built without MirrorCamera.dll: the menu item is hidden.</summary>
    public static bool IsAvailable { get; } = DetectAvailability();

    private static bool DetectAvailability()
    {
        if (Environment.OSVersion.Version.Build < 22000) return false;
        return new StandardDll().Present();
    }

    private readonly SlotStore store;
    private readonly Settings settings = Settings.Current;
    private readonly List<Channel> channels = new();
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
        channels.Add(new Channel("Mirror Wall Stage", "MirrorCamera.dll", StageCameraScene.Width, StageCameraScene.Height, 0, new StandardDll()));
        var small = new SmallDll();
        // A copy without the small camera (an old install put beside a new app) still has the other.
        if (small.Present()) channels.Add(new Channel("Mirror Wall Stage (Small)", "MirrorCameraSmall.dll", StageCameraScene.Width / 2, StageCameraScene.Height / 2, 15, small));
        watch.Tick += (_, _) => Watch();
        frames.Tick += (_, _) => Draw();
    }

    /// <summary>Whether the camera is in Windows' list (the Stage as Camera menu item is ticked).</summary>
    public bool IsOn => on;

    /// <summary>Whether some app has one of the cameras open right now.</summary>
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
        foreach (var channel in channels)
        {
            // The first, "Mirror Wall Stage", has to work; the small one is left out if it can't.
            bool required = channel == channels[0];
            try
            {
                if (channel.Dll.Registered() != 1 && !Register(channel, owner, quiet, report: required))
                {
                    if (required) return;
                    continue;
                }
                int result = channel.Dll.Start();
                CameraLog.Write($"start {channel.Name}: 0x{result:X8}");
                if (result != 0)
                {
                    if (!required) continue;
                    Failed(owner, quiet, $"Couldn't start the camera (error 0x{result:X8}).");
                    return;
                }
                channel.Started = true;
            }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                if (!required) continue;
                Failed(owner, quiet, "This copy of Mirror Wall has no camera in it.");
                return;
            }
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
        StopChannels();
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
        StopChannels();
        on = false;
    }

    private void StopChannels()
    {
        foreach (var channel in channels)
        {
            channel.InUse = false;
            if (!channel.Started) continue;
            channel.Started = false;
            try { channel.Dll.Stop(); }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { }
        }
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
    private bool Register(Channel channel, Window? owner, bool quiet, bool report)
    {
        string dll = Path.Combine(AppPaths.App, channel.File);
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
            string message = error.NativeErrorCode == 1223 ? "The camera needs administrator permission to be added to Windows." : $"Couldn't add the camera to Windows ({error.Message}).";
            if (report) Failed(owner, quiet, message);
            else CameraLog.Write($"{channel.Name}: {message}");
            return false;
        }
        if (channel.Dll.Registered() == 1) return true;
        if (report) Failed(owner, quiet, "Windows didn't take the camera.");
        else CameraLog.Write($"{channel.Name}: Windows didn't take the camera.");
        return false;
    }

    // MARK: While an app has a camera

    /// <summary>Notices an app opening or closing a camera: pictures are drawn only while one has one.</summary>
    private void Watch()
    {
        bool any = false;
        foreach (var channel in channels)
        {
            bool connected = false;
            try { connected = channel.Started && channel.Dll.Connected() == 1; }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { }
            if (connected != channel.InUse)
            {
                channel.InUse = connected;
                channel.LastDrawn = 0;
                CameraLog.Write(connected ? $"an app opened {channel.Name}" : $"{channel.Name} was closed");
            }
            any |= channel.InUse;
        }
        if (any == inUse) return;
        inUse = any;
        store.Stage.SetOutputRunning(any);
        if (any)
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

    /// <summary>Pictures a second for a camera: 30 or 15 from Settings › Wall &amp; Stage › Stage as Camera › Frame
    /// rate for the first, and always 15 for the small one.</summary>
    private int RateOf(Channel channel) => channel.Rate != 0 ? channel.Rate : settings.StageCameraFrameRate == 15 ? 15 : 30;

    private void Draw()
    {
        long now = Stopwatch.GetTimestamp();
        // The timer runs 30 times a second; a camera that wants fewer skips some ticks.
        var due = channels.Where(channel => channel.InUse && now - channel.LastDrawn >= Stopwatch.Frequency * 0.9 / RateOf(channel)).ToList();
        if (due.Count == 0) return;
        var timer = Stopwatch.StartNew();
        try
        {
            scene ??= new StageCameraScene(store);
            scene.Render(pixels);
            foreach (var channel in due)
            {
                if (channel.Width == StageCameraScene.Width)
                {
                    channel.Dll.Send(pixels, channel.Width, channel.Height, channel.Width * 4);
                }
                else
                {
                    Halve(pixels, channel.Pixels);
                    channel.Dll.Send(channel.Pixels, channel.Width, channel.Height, channel.Width * 4);
                }
                channel.LastDrawn = now;
            }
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

    /// <summary>The Stage's picture (BGRA, 1280 × 720) at half the width and height: each new pixel is the average
    /// of four.</summary>
    private static void Halve(byte[] source, byte[] destination)
    {
        int width = StageCameraScene.Width;
        int height = StageCameraScene.Height;
        for (int y = 0; y < height / 2; y++)
        {
            int top = y * 2 * width * 4;
            int bottom = top + width * 4;
            int output = y * (width / 2) * 4;
            for (int x = 0; x < width / 2; x++)
            {
                int a = top + x * 8;
                int b = bottom + x * 8;
                for (int channel = 0; channel < 4; channel++)
                {
                    destination[output + channel] = (byte)((source[a + channel] + source[a + 4 + channel] + source[b + channel] + source[b + 4 + channel] + 2) >> 2);
                }
                output += 4;
            }
        }
    }

    /// <summary>One of the two cameras.</summary>
    private sealed class Channel
    {
        public Channel(string name, string file, int width, int height, int rate, ICameraDll dll)
        {
            Name = name;
            File = file;
            Width = width;
            Height = height;
            Rate = rate;
            Dll = dll;
            Pixels = new byte[width * height * 4];
        }

        public string Name { get; }
        /// <summary>The DLL's file name, beside the app.</summary>
        public string File { get; }
        public int Width { get; }
        public int Height { get; }
        /// <summary>Pictures a second while an app has it; 0 follows the Frame rate setting.</summary>
        public int Rate { get; }
        public ICameraDll Dll { get; }
        public byte[] Pixels { get; }
        public bool Started { get; set; }
        public bool InUse { get; set; }
        public long LastDrawn { get; set; }
    }

    /// <summary>windows/MirrorCamera: a camera, and the sender the app feeds it through.</summary>
    private interface ICameraDll
    {
        bool Present();
        int Registered();
        int Start();
        void Stop();
        int Connected();
        void Send(byte[] bgra, int width, int height, int stride);
    }

    private sealed class StandardDll : ICameraDll
    {
        [DllImport("MirrorCamera.dll", EntryPoint = "mw_camera_supported")]
        private static extern int NativeSupported();

        [DllImport("MirrorCamera.dll", EntryPoint = "mw_camera_registered")]
        private static extern int NativeRegistered();

        [DllImport("MirrorCamera.dll", EntryPoint = "mw_camera_start")]
        private static extern int NativeStart();

        [DllImport("MirrorCamera.dll", EntryPoint = "mw_camera_stop")]
        private static extern void NativeStop();

        [DllImport("MirrorCamera.dll", EntryPoint = "mw_camera_connected")]
        private static extern int NativeConnected();

        [DllImport("MirrorCamera.dll", EntryPoint = "mw_camera_send")]
        private static extern void NativeSend(byte[] bgra, int width, int height, int stride);

        public bool Present()
        {
            try { return NativeSupported() == 1; }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return false; }
        }

        public int Registered() => NativeRegistered();
        public int Start() => NativeStart();
        public void Stop() => NativeStop();
        public int Connected() => NativeConnected();
        public void Send(byte[] bgra, int width, int height, int stride) => NativeSend(bgra, width, height, stride);
    }

    /// <summary>The same camera built small: MirrorCameraSmall.dll.</summary>
    private sealed class SmallDll : ICameraDll
    {
        [DllImport("MirrorCameraSmall.dll", EntryPoint = "mw_camera_supported")]
        private static extern int NativeSupported();

        [DllImport("MirrorCameraSmall.dll", EntryPoint = "mw_camera_registered")]
        private static extern int NativeRegistered();

        [DllImport("MirrorCameraSmall.dll", EntryPoint = "mw_camera_start")]
        private static extern int NativeStart();

        [DllImport("MirrorCameraSmall.dll", EntryPoint = "mw_camera_stop")]
        private static extern void NativeStop();

        [DllImport("MirrorCameraSmall.dll", EntryPoint = "mw_camera_connected")]
        private static extern int NativeConnected();

        [DllImport("MirrorCameraSmall.dll", EntryPoint = "mw_camera_send")]
        private static extern void NativeSend(byte[] bgra, int width, int height, int stride);

        public bool Present()
        {
            try { return NativeSupported() == 1; }
            catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return false; }
        }

        public int Registered() => NativeRegistered();
        public int Start() => NativeStart();
        public void Stop() => NativeStop();
        public int Connected() => NativeConnected();
        public void Send(byte[] bgra, int width, int height, int stride) => NativeSend(bgra, width, height, stride);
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
