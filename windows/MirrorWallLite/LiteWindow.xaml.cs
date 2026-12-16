using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using MirrorWall.Core;

namespace MirrorWall;

public partial class LiteWindow : Window
{
    private readonly LiteReceiver identity = new(Environment.MachineName);
    private readonly LiteConnection connection = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly bool selfTest;
    private readonly SlotRenderer renderer = new();
    private readonly object streamGate = new();
    private ReceiverProcess? receiver;
    private UdpReceiver? udp;
    private volatile int generation;
    private bool socketReady, advertised, testingMedia;
    private bool? allowed;
    private bool checking;
    private double nextCheck, deadline;
    private string? temp;
    private bool stopped;

    internal bool Passed { get; private set; }

    public LiteWindow(bool selfTest)
    {
        if (selfTest) TestLog.Pin = identity.Pin;
        InitializeComponent();
        this.selfTest = selfTest;
        ReceiverName.Text = identity.Name;
        var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        string tag = version.Split('+')[0];
        VersionLabel.Text = tag.Replace("-beta.", " beta ");
        renderer.PropertyChanged += (_, _) =>
        {
            if (connection.HasPicture) Video.Source = renderer.Bitmap;
        };
        renderer.OnPicture = Append;
        timer.Tick += (_, _) => Tick();
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        int dark = 1;
        var handle = new WindowInteropHelper(this).Handle;
        // DWMWA_USE_IMMERSIVE_DARK_MODE was 19 on earlier Windows 10 builds.
        if (DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int)) < 0)
            DwmSetWindowAttribute(handle, 19, ref dark, sizeof(int));
    }

    public void Start()
    {
        deadline = Clock.Now + 40;
        timer.Start();
        StartReceiver(false);
    }

    private void Retry(object sender, RoutedEventArgs e) => StartReceiver(false);

    private void StartReceiver(bool disconnected)
    {
        StopReceiver();
        socketReady = advertised = false;
        allowed = null;
        nextCheck = 0;
        try
        {
            temp ??= CreateTempFolder();
            if (selfTest) TestLog.Write("Loading FFmpeg libraries.");
            FFmpegLibraries.Load();
            int port = LiteReceiver.BasePort(ReceiverProcess.Available);
            int run = generation;
            var packets = new Depacketizer();
            udp = ReceiverProcess.Listen((data, count) => Receive(data, count, packets, run));
            receiver = new ReceiverProcess();
            connection.Start(Clock.Now, disconnected);
            if (selfTest) TestLog.Write("Starting receiver and waiting for socket and DNS-SD.");
            receiver.Start(identity.Arguments(port, udp.Port), temp,
                line => { if (run == generation) ReadLine(line); },
                code =>
                {
                    if (run != generation) return;
                    if (!selfTest && connection.CanRestart(Clock.Now))
                        StartReceiver(connection.State != LiteState.Waiting);
                    else Fail($"The receiver stopped (exit code {code}).");
                });
            Refresh();
        }
        catch (Exception error)
        {
            Fail(error.Message);
        }
    }

    private void ReadLine(string line)
    {
        if (selfTest)
        {
            if (testingMedia) return;
            if (line.Contains("Missing GStreamer element") || line.Contains("gst_parse_launch failed"))
            {
                Fail("GStreamer could not build the H.264 RTP pipeline.");
                return;
            }
            socketReady |= line.Contains("Initialized server socket");
            advertised |= line.Contains("register_dnssd");
            if (socketReady && advertised && receiver?.Running == true && Clock.Now < deadline)
            {
                testingMedia = true;
                TestLog.Write("Receiver ready. Decoding H.264.");
                try
                {
                    MediaSelfTest.Decode(renderer);
                    Dispatcher.InvokeAsync(CheckMedia, DispatcherPriority.Background);
                }
                catch (Exception error) { Fail(error.Message); }
            }
            return;
        }
        var message = UxPlayEvent.Parse(line);
        if (message == null && line.Contains("Client authentication failure"))
        {
            if (identity.AuthenticationFailed(connection.Mirroring))
                StartReceiver(connection.State == LiteState.Disconnected);
            return;
        }
        if (message == null) return;
        var before = connection.State;
        if (connection.Apply(message, Clock.Now)) StartReceiver(true);
        else if (before != connection.State) Refresh();
    }

    private void CheckMedia()
    {
        if (stopped) return;
        try
        {
            MediaSelfTest.CheckPicture(renderer);
            TestLog.Write("Decoded red bitmap. Recording synthetic frames.");
            MediaSelfTest.Record(temp!, TestLog.Write);
            if (receiver?.Running != true) throw new InvalidOperationException("Receiver exited during media test.");
            Passed = true;
        }
        catch (Exception error) { Fail(error.Message); return; }
        Close();
    }

    // The linked renderer owns the decoded pixels. Only post state changes to the UI
    // after its bitmap update, and ignore queued work from a previous receiver.
    private void Receive(byte[] data, int count, Depacketizer packets, int run)
    {
        if (selfTest) return; // Only the known sample may supply the test bitmap.
        if (RtpPacket.Parse(data.AsSpan(0, count)) is not { } packet) return;
        lock (streamGate)
        {
            if (run != generation) return;
            try
            {
                foreach (var frame in packets.Push(packet))
                {
                    double arrival = Clock.Now;
                    if (frame.Codec != VideoCodec.H264 || !renderer.Render(frame, arrival)) continue;
                    Dispatcher.InvokeAsync(() =>
                    {
                        if (run != generation) return;
                        bool first = !connection.HasPicture;
                        var before = connection.State;
                        connection.Picture(arrival);
                        if (before != connection.State) Refresh();
                        if (first && armed) BeginFile();
                    }, DispatcherPriority.Background);
                }
            }
            catch (Exception error)
            {
                Dispatcher.InvokeAsync(() => { if (run == generation) Fail(error.Message); });
            }
        }
    }

    private void Tick()
    {
        double now = Clock.Now;
        if (selfTest)
        {
            if (now >= deadline) Fail($"Timed out (socket ready={socketReady}, DNS-SD={advertised}, media started={testingMedia}).");
            return;
        }
        if (connection.State != LiteState.Failed && connection.Silent(now))
        {
            StartReceiver(true);
            return;
        }
        if (connection.Waiting && !checking && now >= nextCheck)
        {
            nextCheck = now + 4;
            CheckFirewall(generation);
        }
        Refresh();
    }

    private async void CheckFirewall(int run)
    {
        checking = true;
        var result = await Task.Run(() => Firewall.Allowed(ReceiverProcess.Executable));
        checking = false;
        if (run == generation) allowed = result;
    }

    private void Refresh()
    {
        LiteState state = connection.State;
        Standby.Visibility = VisibleWhen(connection.Waiting);
        Heading.Text = state == LiteState.Disconnected ? "iPhone disconnected" : "Show your iPhone here";
        Digits.Text = string.Join(" ", identity.Pin.ToCharArray());
        Hint.Visibility = VisibleWhen(connection.ShowHint(Clock.Now, allowed));
        Connecting.Visibility = VisibleWhen(state == LiteState.Connecting);
        Failure.Visibility = VisibleWhen(state == LiteState.Failed);
        Paused.Visibility = VisibleWhen(state == LiteState.Paused);
        Video.Visibility = VisibleWhen(connection.HasPicture);
        Video.Source = connection.HasPicture ? renderer.Bitmap : null;
        Video.Opacity = state == LiteState.Paused ? 0.3 : 1;
        UpdateBar();
    }

    private static Visibility VisibleWhen(bool yes) => yes ? Visibility.Visible : Visibility.Collapsed;

    private void Fail(string reason)
    {
        if (selfTest) TestLog.Write("Failed: " + reason);
        StopReceiver();
        connection.Fail();
        Reason.Text = reason.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ');
        Refresh();
        if (selfTest) Close();
    }

    private void StopReceiver()
    {
        generation++;
        EndFile();
        receiver?.Stop();
        receiver = null;
        udp?.Stop();
        udp = null;
        lock (streamGate) renderer.Reset();
    }

    internal void Stop()
    {
        if (stopped) return;
        stopped = true;
        timer.Stop();
        StopReceiver();
        renderer.Dispose();
        if (temp != null) DeleteTemp(temp);
    }

    private static string CreateTempFolder()
    {
        const string prefix = "MirrorWallLite-";
        string root = Path.GetTempPath();
        foreach (string previous in Directory.EnumerateDirectories(root, prefix + "*"))
            if (Guid.TryParseExact(Path.GetFileName(previous).Substring(prefix.Length), "N", out _)) DeleteTemp(previous);
        return Directory.CreateDirectory(Path.Combine(root, prefix + Guid.NewGuid().ToString("N"))).FullName;
    }

    private static void DeleteTemp(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
