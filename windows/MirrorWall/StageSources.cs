using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Devices.Enumeration;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace MirrorWall;

// The pictures the Stage shows besides phones: a window (captured with Windows' own screen capture,
// the same way Send a Window to OBS does, but drawn on the Stage) and a camera. A phone's picture
// comes from its slot (Slot.cs). The Mac app's StageSources.swift.

/// <summary>Where a window's or camera's picture stands.</summary>
internal enum StageSourceState
{
    Starting,
    Live,
    /// <summary>A window's capture ended, or couldn't start; see <see cref="StagePictureSource.StoppedReason"/>.</summary>
    Stopped,
    /// <summary>Camera access is off for desktop apps in Windows' privacy settings.</summary>
    NoPermission,
    /// <summary>The camera isn't plugged in, or another app has taken it.</summary>
    NotFound,
}

/// <summary>
/// A picture that comes from outside the slots. The newest picture goes to a bitmap on the UI thread,
/// a picture at a time: if the screen is slower than the capture, older pictures are skipped.
/// </summary>
internal abstract class StagePictureSource : Observable
{
    private readonly Dispatcher dispatcher = Application.Current.Dispatcher;
    private readonly object gate = new();
    // Guarded by `gate`.
    private Picture? latest;
    private bool updatePending;
    private StageSourceState state = StageSourceState.Starting;
    private (int Width, int Height) pixelSize;
    private string? stoppedReason;
    private int generation;

    /// <summary>The newest picture, for whoever shows it. UI thread only.</summary>
    public WriteableBitmap? Bitmap { get; private set; }

    /// <summary>The picture's size in pixels, once one has arrived. UI thread only.</summary>
    public (int Width, int Height) PixelSize => pixelSize;

    public StageSourceState State
    {
        get => state;
        protected set => Set(ref state, value);
    }

    /// <summary>Why a window's capture ended.</summary>
    public string? StoppedReason
    {
        get => stoppedReason;
        protected set => Set(ref stoppedReason, value);
    }

    /// <summary>Called with each picture as it arrives, on the capturing thread, e.g. to send it to OBS.
    /// The picture is only lent for the call: retain it to keep it.</summary>
    public Action<Picture>? OnPicture { get; set; }

    /// <summary>Whether the newest picture is drawn into <see cref="Bitmap"/>. A window sent only to OBS turns
    /// this off until its list is on screen: nothing needs the copy, and a big window at 60 pictures a
    /// second is a lot to copy. The newest picture is kept, so it shows as soon as this is turned on.</summary>
    public bool DrawsPicture
    {
        get { lock (gate) return drawsPicture; }
        set
        {
            int current;
            lock (gate)
            {
                if (drawsPicture == value) return;
                drawsPicture = value;
                if (!value || latest == null || updatePending) return;
                updatePending = true;
                current = generation;
            }
            dispatcher.BeginInvoke(DispatcherPriority.Render, () => ShowLatest(current));
        }
    }

    private bool drawsPicture = true;

    /// <summary>Hands over a new picture, from any thread. Takes over the caller's reference.</summary>
    protected void Deliver(Picture picture)
    {
        OnPicture?.Invoke(picture);
        int current;
        lock (gate)
        {
            latest?.Release();
            latest = picture;
            if (updatePending || !drawsPicture) return;
            updatePending = true;
            current = generation;
        }
        dispatcher.BeginInvoke(DispatcherPriority.Render, () => ShowLatest(current));
    }

    /// <summary>Copies the latest picture into the bitmap. Several pictures arriving between two screen
    /// refreshes cost one copy.</summary>
    private void ShowLatest(int forGeneration)
    {
        Picture? picture;
        lock (gate)
        {
            updatePending = false;
            if (forGeneration != generation || !drawsPicture) return;
            picture = latest;
            latest = null;
        }
        if (picture == null) return;
        try
        {
            if (Bitmap == null || Bitmap.PixelWidth != picture.Width || Bitmap.PixelHeight != picture.Height)
            {
                Bitmap = new WriteableBitmap(picture.Width, picture.Height, 96, 96, PixelFormats.Bgr32, null);
                pixelSize = (picture.Width, picture.Height);
                Changed(nameof(Bitmap));
                Changed(nameof(PixelSize));
            }
            Bitmap.WritePixels(new Int32Rect(0, 0, picture.Width, picture.Height), picture.Pixels, picture.Stride, 0);
            if (state == StageSourceState.Starting) State = StageSourceState.Live;
        }
        finally
        {
            picture.Release();
        }
    }

    /// <summary>Forgets the picture, so a source that's started again doesn't show its old one. UI thread.</summary>
    protected void ClearPicture()
    {
        lock (gate)
        {
            generation++;
            latest?.Release();
            latest = null;
            updatePending = false;
        }
        if (Bitmap == null && pixelSize == (0, 0)) return;
        Bitmap = null;
        pixelSize = (0, 0);
        Changed(nameof(Bitmap));
        Changed(nameof(PixelSize));
    }

    /// <summary>Runs on the UI thread, now if it's already there.</summary>
    protected void OnUi(Action action)
    {
        if (dispatcher.CheckAccess()) action();
        else dispatcher.BeginInvoke(action);
    }

    public abstract void Start();

    public abstract void Stop();

    /// <summary>Copies a captured frame's rows, <paramref name="width"/> pixels of each of <paramref name="height"/>
    /// rows, out of a buffer with its own stride into a picture.</summary>
    protected static Picture ToPicture(byte[] bgra, int sourceStride, int width, int height)
    {
        var picture = new Picture(width, height, null);
        int rowBytes = width * 4;
        if (sourceStride == picture.Stride)
        {
            Buffer.BlockCopy(bgra, 0, picture.Pixels, 0, sourceStride * height);
        }
        else
        {
            for (int row = 0; row < height; row++) Buffer.BlockCopy(bgra, row * sourceStride, picture.Pixels, row * picture.Stride, rowBytes);
        }
        return picture;
    }
}

// MARK: - A window on the Stage

/// <summary>The graphics card the screen captures run on, shared by every window being captured.</summary>
internal static class CaptureDevice
{
    private static IDirect3DDevice? device;
    private static readonly object Gate = new();

    public static IDirect3DDevice Get()
    {
        lock (Gate) return device ??= Create();
    }

    private static IDirect3DDevice Create()
    {
        // BGRA support is what Windows' capture needs; the hardware driver, falling back to WARP.
        int status = D3D11CreateDevice(IntPtr.Zero, DriverTypeHardware, IntPtr.Zero, CreateBgraSupport, IntPtr.Zero, 0, SdkVersion, out IntPtr d3d, out _, out IntPtr context);
        if (status < 0) status = D3D11CreateDevice(IntPtr.Zero, DriverTypeWarp, IntPtr.Zero, CreateBgraSupport, IntPtr.Zero, 0, SdkVersion, out d3d, out _, out context);
        if (status < 0) Marshal.ThrowExceptionForHR(status);
        IntPtr dxgi = IntPtr.Zero;
        try
        {
            Guid dxgiDevice = new("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(d3d, in dxgiDevice, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out IntPtr abi));
            // The projection keeps its own reference; the few left over live as long as the app.
            return WinRT.MarshalInterface<IDirect3DDevice>.FromAbi(abi);
        }
        finally
        {
            if (dxgi != IntPtr.Zero) Marshal.Release(dxgi);
            if (context != IntPtr.Zero) Marshal.Release(context);
            Marshal.Release(d3d);
        }
    }

    private const int DriverTypeHardware = 1, DriverTypeWarp = 5;
    private const uint CreateBgraSupport = 0x20, SdkVersion = 7;

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr featureLevels, uint featureLevelCount, uint sdkVersion, out IntPtr device, out int featureLevel, out IntPtr context);

    [DllImport("d3d11.dll")]
    private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);
}

/// <summary>
/// One window being captured with Windows' screen capture (Windows.Graphics.Capture) for the Stage. It
/// runs while the Stage is open and is stopped while it's closed (the window stays chosen, so opening
/// the Stage brings it back). What it was is remembered by the Stage controller (program and title), so
/// the window can be found again at the next launch.
///
/// Windows sends a picture whenever the window's contents change, so a window that isn't changing
/// sends none; a minimized window doesn't change at all, and its picture stops, which
/// <see cref="IsMinimized"/> says.
/// </summary>
internal sealed class StageWindowSource : StagePictureSource
{
    /// <summary>The name it goes by in layouts ("Docs – Edge").</summary>
    public string Key { get; }
    private readonly GraphicsCaptureItem item;
    private Direct3D11CaptureFramePool? pool;
    private GraphicsCaptureSession? session;
    private Windows.Graphics.SizeInt32 lastSize;
    private int busy;
    private long lastDelivered;
    private byte[] scratch = [];
    private DispatcherTimer? watcher;
    private bool isMinimized;
    private string? currentTitle;
    /// <summary>Windows says how much each picture it hands over is worth; this much time at least between
    /// two that are read back, so a busy PC drops pictures instead of falling behind.</summary>
    private static readonly long MinimumInterval = Stopwatch.Frequency / 61;

    public StageWindowSource(GraphicsCaptureItem item, string key, OpenWindow? window = null)
    {
        this.item = item;
        Key = key;
        Handle = window?.Handle ?? IntPtr.Zero;
        IsScreen = window?.IsScreen ?? false;
        currentTitle = window?.Title;
    }

    public bool IsRunning => pool != null;

    /// <summary>The window's handle (a monitor's, for a screen), when it was chosen from Mirror Wall's own
    /// list. Zero otherwise.</summary>
    public IntPtr Handle { get; }

    /// <summary>A whole screen rather than a window.</summary>
    public bool IsScreen { get; }

    /// <summary>When the picker gave no handle, keep treating the capture as occupied.</summary>
    public bool WindowExists => Handle == IntPtr.Zero || (IsScreen ? WindowCatalog.ScreenExists(Handle) : WindowCatalog.Exists(Handle));

    /// <summary>The window is minimized, so Windows isn't drawing it and its picture has stopped. Checked
    /// every second while the capture runs.</summary>
    public bool IsMinimized
    {
        get => isMinimized;
        private set => Set(ref isMinimized, value);
    }

    /// <summary>The window's title as it last was, which changes with a browser's tab or a document's name.</summary>
    public string? CurrentTitle => currentTitle;

    /// <summary>The window's title changed (not the first time it's read).</summary>
    public event Action<string>? TitleChanged;

    /// <summary>The window is gone: closed, or its program quit. The capture has ended.</summary>
    public event Action? WindowClosed;

    /// <summary>Whether the mouse pointer is drawn in the picture, when it's over the window. Off by default: it would be in the picture whenever it passes the window's place.</summary>
    public bool ShowsPointer
    {
        get => showsPointer;
        set
        {
            showsPointer = value;
            ApplyPointer(session);
        }
    }

    private bool showsPointer;

    /// <summary>What this capture's lines in window-feeds.log start with, to tell the Stage's from the feeds'.</summary>
    public string LogPrefix { get; init; } = "stage: ";

    private void ApplyPointer(GraphicsCaptureSession? captureSession)
    {
        if (captureSession == null) return;
        try { captureSession.IsCursorCaptureEnabled = showsPointer; }
        catch (Exception) { }
    }

    /// <summary>Whether this Windows can capture windows at all (Windows 10 version 1903 or newer).</summary>
    public static bool IsSupported
    {
        get
        {
            try { return GraphicsCaptureSession.IsSupported(); }
            catch (Exception) { return false; }
        }
    }

    public override void Start()
    {
        if (pool != null) return;
        try
        {
            var device = CaptureDevice.Get();
            var size = item.Size;
            lastSize = size;
            var framePool = Direct3D11CaptureFramePool.CreateFreeThreaded(device, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
            var captureSession = framePool.CreateCaptureSession(item);
            // The yellow border Windows 11 draws around a captured window can be turned off; where it
            // can't be (Windows 10, or Windows refusing), the border stays.
            try
            {
                if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) captureSession.IsBorderRequired = false;
            }
            catch (Exception)
            {
            }
            ApplyPointer(captureSession);
            pool = framePool;
            session = captureSession;
            framePool.FrameArrived += OnFrameArrived;
            item.Closed += OnItemClosed;
            State = StageSourceState.Starting;
            StoppedReason = null;
            captureSession.StartCapture();
            StartWatching();
            WindowFeedLog.Write($"{LogPrefix}capturing \"{Key}\", {size.Width}×{size.Height}");
        }
        catch (Exception error)
        {
            Finish($"Couldn't start capturing: {error.Message}");
        }
    }

    /// <summary>Stops capturing, keeping the window chosen so <see cref="Start"/> can bring it back.</summary>
    public override void Stop()
    {
        if (pool == null) return;
        Release();
        if (State == StageSourceState.Live) State = StageSourceState.Starting;
        ClearPicture();
    }

    /// <summary>Once a second, while capturing: is the window minimized, has its title changed, is it still there.</summary>
    private void StartWatching()
    {
        if (Handle == IntPtr.Zero || IsScreen || watcher != null) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) => Watch();
        watcher = timer;
        timer.Start();
        Watch();
    }

    private void Watch()
    {
        if (pool == null) return;
        if (!WindowCatalog.Exists(Handle))
        {
            WindowGone();
            return;
        }
        IsMinimized = WindowCatalog.IsMinimized(Handle);
        string title = WindowCatalog.TitleOf(Handle);
        if (title.Length > 0 && title != currentTitle)
        {
            currentTitle = title;
            TitleChanged?.Invoke(title);
        }
    }

    private void WindowGone()
    {
        if (pool == null && State == StageSourceState.Stopped) return;
        Finish("The window was closed.");
        WindowClosed?.Invoke();
    }

    private void Release()
    {
        if (watcher != null)
        {
            watcher.Stop();
            watcher = null;
        }
        if (isMinimized) IsMinimized = false;
        item.Closed -= OnItemClosed;
        var framePool = pool;
        var captureSession = session;
        pool = null;
        session = null;
        if (framePool != null) framePool.FrameArrived -= OnFrameArrived;
        try { captureSession?.Dispose(); } catch (Exception) { }
        try { framePool?.Dispose(); } catch (Exception) { }
    }

    /// <summary>The capture ended on its own, or couldn't start.</summary>
    private void Finish(string reason)
    {
        if (pool != null) Release();
        ClearPicture();
        WindowFeedLog.Write($"{LogPrefix}\"{Key}\": {reason}");
        StoppedReason = reason;
        State = StageSourceState.Stopped;
    }

    private void OnItemClosed(GraphicsCaptureItem sender, object args) => OnUi(WindowGone);

    private async void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        using var frame = sender.TryGetNextFrame();
        if (frame == null) return;
        var content = frame.ContentSize;
        if (content.Width != lastSize.Width || content.Height != lastSize.Height)
        {
            // The window was resized: the pool's pictures follow it.
            lastSize = content;
            try { sender.Recreate(CaptureDevice.Get(), DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, content); }
            catch (Exception) { }
        }
        long now = Stopwatch.GetTimestamp();
        if (now - lastDelivered < MinimumInterval) return;
        if (Interlocked.Exchange(ref busy, 1) == 1) return;
        try
        {
            using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(frame.Surface, BitmapAlphaMode.Ignore);
            int width = Math.Min(bitmap.PixelWidth, content.Width), height = Math.Min(bitmap.PixelHeight, content.Height);
            if (width < 1 || height < 1) return;
            int stride;
            using (var locked = bitmap.LockBuffer(BitmapBufferAccessMode.Read))
            {
                stride = locked.GetPlaneDescription(0).Stride;
            }
            int needed = stride * bitmap.PixelHeight;
            if (scratch.Length < needed) scratch = new byte[needed];
            bitmap.CopyToBuffer(scratch.AsBuffer(0, needed));
            lastDelivered = now;
            Deliver(ToPicture(scratch, stride, width, height));
        }
        catch (Exception error)
        {
            // A frame that can't be read back is skipped; one that keeps failing says why.
            Debug.WriteLine($"Stage window capture: {error.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref busy, 0);
        }
    }
}

// MARK: - A camera on the Stage

/// <summary>A camera Windows knows, for the Add menu.</summary>
internal sealed record CameraDevice(string Id, string Name);

/// <summary>
/// One camera, running while the Stage is open (so its light is off while it isn't). Windows lets
/// desktop apps use cameras unless that's turned off in Settings › Privacy &amp; security › Camera.
/// The camera is opened for reading only, so a meeting app can use it at the same time.
/// </summary>
internal sealed class StageCameraSource : StagePictureSource
{
    public string DeviceId { get; }
    private string name;
    private MediaCapture? capture;
    private MediaFrameReader? reader;
    private bool wantsRunning;
    /// <summary>Counts starts, so a start that finishes after a stop or a restart is dropped.</summary>
    private int attempt;
    private byte[] scratch = [];
    private int busy;

    public StageCameraSource(string deviceId, string name)
    {
        DeviceId = deviceId;
        this.name = name;
    }

    public string Name
    {
        get => name;
        private set => Set(ref name, value);
    }

    /// <summary>Whether the camera has been started and not stopped since.</summary>
    public bool IsWanted => wantsRunning;

    /// <summary>The cameras on this PC: built in, plugged in or a desk camera. Empty if Windows can't say.</summary>
    public static async Task<IReadOnlyList<CameraDevice>> DevicesAsync()
    {
        try
        {
            var found = await DeviceInformation.FindAllAsync(DeviceClass.VideoCapture);
            return found.Select(device => new CameraDevice(device.Id, device.Name)).ToList();
        }
        catch (Exception)
        {
            return [];
        }
    }

    public override void Start()
    {
        if (wantsRunning && State == StageSourceState.Live) return;
        wantsRunning = true;
        _ = RunAsync(++attempt);
    }

    public override void Stop()
    {
        wantsRunning = false;
        attempt++;
        _ = CloseAsync();
        if (State == StageSourceState.Live) State = StageSourceState.Starting;
        ClearPicture();
    }

    /// <summary>Cameras were plugged in or out: starts this one again if it's back.</summary>
    public async void DevicesChanged()
    {
        if (!wantsRunning) return;
        var devices = await DevicesAsync();
        if (!wantsRunning) return;
        bool there = devices.Any(device => device.Id == DeviceId);
        if (!there)
        {
            await CloseAsync();
            ClearPicture();
            State = StageSourceState.NotFound;
        }
        else if (State is StageSourceState.NotFound or StageSourceState.Starting)
        {
            _ = RunAsync(++attempt);
        }
    }

    private async Task RunAsync(int forAttempt)
    {
        await CloseAsync();
        if (forAttempt != attempt || !wantsRunning) return;
        State = StageSourceState.Starting;
        MediaCapture? opened = null;
        try
        {
            var devices = await DevicesAsync();
            if (forAttempt != attempt) return;
            if (devices.FirstOrDefault(device => device.Id == DeviceId) is { } known) Name = known.Name;
            else
            {
                State = StageSourceState.NotFound;
                return;
            }
            opened = new MediaCapture();
            try
            {
                await opened.InitializeAsync(InitSettings(MediaCaptureSharingMode.SharedReadOnly));
            }
            catch (UnauthorizedAccessException)
            {
                throw;
            }
            catch (Exception)
            {
                // Some cameras can't be shared; take it for ourselves then.
                opened.Dispose();
                opened = new MediaCapture();
                await opened.InitializeAsync(InitSettings(MediaCaptureSharingMode.ExclusiveControl));
            }
            var source = opened.FrameSources.Values.FirstOrDefault(candidate => candidate.Info.SourceKind == MediaFrameSourceKind.Color)
                ?? opened.FrameSources.Values.FirstOrDefault();
            if (source == null) throw new InvalidOperationException("The camera offers no pictures.");
            MediaFrameReader frames;
            try
            {
                frames = await opened.CreateFrameReaderAsync(source, MediaEncodingSubtypes.Bgra8);
            }
            catch (Exception)
            {
                frames = await opened.CreateFrameReaderAsync(source);
            }
            frames.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
            if (forAttempt != attempt || !wantsRunning)
            {
                frames.Dispose();
                opened.Dispose();
                return;
            }
            capture = opened;
            reader = frames;
            frames.FrameArrived += OnFrameArrived;
            var status = await frames.StartAsync();
            if (status != MediaFrameReaderStartStatus.Success)
            {
                await CloseAsync();
                // Without camera access, opening it fails earlier (UnauthorizedAccessException); here it's another app having it, or it's gone.
                State = StageSourceState.NotFound;
            }
        }
        catch (UnauthorizedAccessException)
        {
            opened?.Dispose();
            if (forAttempt == attempt) State = StageSourceState.NoPermission;
        }
        catch (Exception error)
        {
            opened?.Dispose();
            Debug.WriteLine($"Stage camera: {error.Message}");
            if (forAttempt == attempt) State = StageSourceState.NotFound;
        }
    }

    private MediaCaptureInitializationSettings InitSettings(MediaCaptureSharingMode sharing) => new()
    {
        VideoDeviceId = DeviceId,
        StreamingCaptureMode = StreamingCaptureMode.Video,
        SharingMode = sharing,
        MemoryPreference = MediaCaptureMemoryPreference.Cpu,
    };

    private async Task CloseAsync()
    {
        var frames = reader;
        var opened = capture;
        reader = null;
        capture = null;
        if (frames != null)
        {
            frames.FrameArrived -= OnFrameArrived;
            try { await frames.StopAsync(); } catch (Exception) { }
            try { frames.Dispose(); } catch (Exception) { }
        }
        try { opened?.Dispose(); } catch (Exception) { }
    }

    private void OnFrameArrived(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        if (Interlocked.Exchange(ref busy, 1) == 1) return;
        try
        {
            using var frame = sender.TryAcquireLatestFrame();
            var bitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (bitmap == null) return;
            var bgra = bitmap;
            bool converted = false;
            if (bitmap.BitmapPixelFormat != BitmapPixelFormat.Bgra8)
            {
                bgra = SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
                converted = true;
            }
            try
            {
                int width = bgra.PixelWidth, height = bgra.PixelHeight;
                int stride;
                using (var locked = bgra.LockBuffer(BitmapBufferAccessMode.Read))
                {
                    stride = locked.GetPlaneDescription(0).Stride;
                }
                int needed = stride * height;
                if (scratch.Length < needed) scratch = new byte[needed];
                bgra.CopyToBuffer(scratch.AsBuffer(0, needed));
                Deliver(ToPicture(scratch, stride, width, height));
            }
            finally
            {
                if (converted) bgra.Dispose();
            }
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Stage camera frame: {error.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref busy, 0);
        }
    }
}
