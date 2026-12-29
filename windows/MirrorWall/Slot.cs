using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Threading;
using MirrorWall.Core;

namespace MirrorWall;

public enum SlotState
{
    Stopped,
    /// <summary>Receiver starting or running, no phone attached.</summary>
    Waiting,
    /// <summary>A phone is connecting; no picture yet.</summary>
    Connecting,
    Live,
    /// <summary>The phone paused its stream, usually because its screen locked.</summary>
    Paused,
    /// <summary>The phone stopped mirroring; it has to reconnect from Screen Mirroring.</summary>
    Disconnected,
    Failed,
}

/// <summary>
/// A running mirroring slot: its uxplay process, the RTP stream it forwards, and the renderer.
/// A port of the Mac app's Slot. Properties change on the UI thread only.
/// </summary>
internal sealed class Slot : Observable
{
    public SlotConfig Config { get; private set; }
    public int Id => Config.Id;
    public string Name => Config.Name;

    private SlotState state = SlotState.Stopped;
    public SlotState State
    {
        get => state;
        private set
        {
            if (value == state) return;
            state = value;
            StateSince = DateTime.Now;
            Changed();
            Changed(nameof(StateSince));
            Changed(nameof(ShowsPicture));
            if (spoutFeed != null) spoutFeed.PassesFrames = CarriesPhoneFrames;
            UpdateListing();
        }
    }
    /// <summary>Why the slot failed, while <see cref="State"/> is Failed.</summary>
    public string? FailureMessage { get; private set; }

    /// <summary>True while a phone is (or is about to be) mirroring, so its frames belong in the OBS feed.</summary>
    public bool CarriesPhoneFrames => State is SlotState.Connecting or SlotState.Live or SlotState.Paused;

    /// <summary>When the current state began, e.g. how long the screen has been off.</summary>
    public DateTime StateSince { get; private set; } = DateTime.Now;

    private DateTime? connectedSince;
    /// <summary>When the current phone connected; null when none is.</summary>
    public DateTime? ConnectedSince { get => connectedSince; private set => Set(ref connectedSince, value); }

    private DateTime? pictureStuckSince;
    /// <summary>When GPU fallback left the picture stuck on its last frame.</summary>
    public DateTime? PictureStuckSince { get => pictureStuckSince; private set => Set(ref pictureStuckSince, value); }
    public bool IsPictureStuck => State == SlotState.Live && PictureStuckSince != null;

    /// <summary>When the last picture arrived; null until the first one. Not announced on every
    /// change: views that show it re-read it on their one-second timer.</summary>
    public DateTime? LastFrameAt { get; private set; }

    private bool hasPicture;
    /// <summary>True once a picture has arrived for the current stream.</summary>
    public bool HasPicture
    {
        get => hasPicture;
        private set { if (Set(ref hasPicture, value)) Changed(nameof(ShowsPicture)); }
    }

    private Size? videoSize;
    /// <summary>Picture size in pixels, for the tile's shape.</summary>
    public Size? VideoSize { get => videoSize; private set => Set(ref videoSize, value); }

    /// <summary>The last picture size seen, kept after the phone leaves, for sizing the OBS feed's
    /// standby picture like the phone's.</summary>
    public Size? LastPictureSize { get; private set; }

    /// <summary>The receiver's recent output, for the log window.</summary>
    public ObservableCollection<string> Log { get; } = new();

    private string? phoneName;
    /// <summary>The connected phone's name, as it introduced itself to uxplay.</summary>
    public string? PhoneName { get => phoneName; private set => Set(ref phoneName, value); }

    private DateTime? recordingSince;
    /// <summary>When recording started; null when not recording.</summary>
    public DateTime? RecordingSince { get => recordingSince; private set => Set(ref recordingSince, value); }

    private string? recordingError;
    /// <summary>The last recording error, shown in the tile until recording restarts.</summary>
    public string? RecordingError { get => recordingError; private set => Set(ref recordingError, value); }

    /// <summary>When the last screenshot was saved, for a moment's confirmation in the tile.</summary>
    public DateTime? ScreenshotSavedAt { get; private set; }

    private string? androidProblem;
    /// <summary>Why Android phones can't reach this slot, shown in place of the QR code.</summary>
    public string? AndroidProblem { get => androidProblem; private set => Set(ref androidProblem, value); }

    public SlotRenderer Renderer { get; } = new();
    /// <summary>The slot's OBS feed, while it's on.</summary>
    private SpoutFeed? spoutFeed;
    /// <summary>The most frames a second phones are asked to send; takes effect when the receiver starts.</summary>
    public int MaxFrameRate { get; set; } = 30;
    /// <summary>Offers phones H.265 for a sharper picture; takes effect when the receiver starts.</summary>
    public bool SharpPicture { get; set; }
    /// <summary>Numbers for the Stats for Nerds overlay.</summary>
    public SlotStats Stats { get; } = new();
    /// <summary>Called when the config changes on its own (a new phone's name), so it can be saved.</summary>
    public Action? OnConfigChanged { get; set; }
    /// <summary>Only phones with these device IDs may connect, or any phone if null. Takes effect
    /// when the receiver starts.</summary>
    public IReadOnlyList<string>? AllowedDevices { get; set; }
    /// <summary>Called when a phone asks to connect, so the store can remember it for the allow-list.</summary>
    public Action<KnownPhone>? OnPhoneSeen { get; set; }
    /// <summary>Called when a mirroring phone drops unexpectedly (not when the slot is stopped).</summary>
    public Action? OnPhoneDropped { get; set; }
    /// <summary>Whether Android phones have to be paired with this PC, and which are; set by the store.</summary>
    internal CastTrust CastTrust { get; set; } = CastTrust.None;
    /// <summary>Called when an Android phone has just paired with this PC, for the store to remember.</summary>
    public Action<PairedPhone>? OnPhonePaired { get; set; }
    /// <summary>Shows the window with an Android phone's pairing code, or with null closes it.</summary>
    internal Action<CastPairingPrompt?>? OnPairingCode { get; set; }

    private ReceiverProcess? process;
    /// <summary>Null until this stream's phone introduces itself. Uxplay can report an empty ID.</summary>
    private string? recordingDeviceId;
    /// <summary>A different phone's request can start a new movie while video keeps flowing.</summary>
    private int recordingSession;
    /// <summary>Used on the UDP thread and the UI thread, so guarded by `recorderGate`.</summary>
    private SlotRecorder? recorder;
    private readonly object recorderGate = new();
    private readonly Action<Task> trackRecordingFinish;
    private UdpReceiver? receiver;
    private readonly RequestPairingCooldown requestPairingCooldown = new();
    /// <summary>Listens for Android phones (Mirror Wall Cast) while the slot runs.</summary>
    private CastServer? castServer;
    /// <summary>Lists the slot for the Android app. Kept across receiver restarts, so restarting
    /// doesn't withdraw the name and list it again.</summary>
    private DnsServiceAdvertiser? listing;
    private string? listingName;
    private bool refreshListing;
    /// <summary>The Android phone that has the slot, if any. While one does, the slot's uxplay is
    /// stopped so iPhones don't list it.</summary>
    private CastConnection? castPhone
    {
        get => castPhoneField;
        set
        {
            bool before = castPhoneField != null;
            castPhoneField = value;
            if (before != (value != null)) Changed(nameof(ViaAndroid));
        }
    }
    private CastConnection? castPhoneField;

    /// <summary>Whether an Android phone (Mirror Wall Cast) has the slot, rather than an iPhone.</summary>
    public bool ViaAndroid => castPhoneField != null;
    /// <summary>An Android phone pairing, or proving it's paired, before it can have the slot.</summary>
    private CastConnection? castPhoneChecking;
    /// <summary>The connection whose pairing code is currently shown.</summary>
    private CastConnection? pairingPhone;
    /// <summary>What the connected Android phone said about itself, for naming the log it sends.</summary>
    private CastHello? castPhoneHello;
    /// <summary>When the phone last paused its stream. A locked phone can still send a frame or two
    /// (its lock screen), so frames only count as a resume once they keep coming after this.</summary>
    private DateTime? pausedAt;
    private StreamWriter? logFile;
    /// <summary>The day the log file began.</summary>
    private DateTime logFileDay;
    /// <summary>When the phone last checked in or sent video. A phone on a charger, its screen off,
    /// can go quiet without ending the session, and uxplay never notices; the watchdog does.</summary>
    private DateTime? lastSignOfLifeAt;
    /// <summary>The uxplay this slot runs, kept for giving each new connection a fresh receiver.</summary>
    private string? uxplayPath;
    private DispatcherTimer? watchdog;
    private static readonly TimeSpan SilenceLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ConnectingSilenceLimit = TimeSpan.FromSeconds(30);
    /// <summary>iOS ends Screen Mirroring about a minute after its screen really goes off. A phone
    /// that paused its stream but is still checking in well after that has its screen on, just
    /// dimmed or showing a still picture (iPhones at zero brightness pause the stream too).</summary>
    private static readonly TimeSpan StillScreenLimit = TimeSpan.FromSeconds(75);
    /// <summary>Bumped on every start and stop, so callbacks from an old uxplay process are ignored.</summary>
    private int generation;
    /// <summary>When the receiver last started, to tell a crash after running a while (start a
    /// fresh one) from one that can't run at all (show the error).</summary>
    private double? processStartedAt;
    private readonly ReceiverRestartBudget restartBudget = new();
    private readonly ReceiverNetwork receiverNetwork = new();
    private bool receiverExited;
    public NetworkMonitor Network { get; }
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;

    // Touched only on the UDP thread or an Android phone's reading thread, under `streamGate`.
    // (Only one of them carries video at a time: uxplay is stopped while an Android phone has the
    // slot.)
    private readonly object streamGate = new();
    /// <summary>The token for queued video updates. Changes on the UI thread under `streamGate`
    /// when the stream resets, even when the receiver process stays the same.</summary>
    private int streamSession;
    /// <summary>Only this receiver may deliver RTP. Old socket callbacks can outlive a stop.</summary>
    private int? rtpGeneration;
    private readonly Depacketizer depacketizer = new();
    private readonly StreamMeter meter = new();
    private int lostPacketsCounted;
    private double lastNotified;
    private (int, int)? lastDimensions;
    /// <summary>The Android phone whose video goes to the screen; null until the slot takes one.</summary>
    private CastConnection? streamingPhone;
    /// <summary>The Android phone's codec, read from its keyframes.</summary>
    private VideoCodec castStreamCodec = VideoCodec.H264;
    private double lastLatencyReport;
    public Slot(SlotConfig config, Action<Task> trackRecordingFinish, NetworkMonitor network)
    {
        Config = config;
        this.trackRecordingFinish = trackRecordingFinish;
        Network = network;
        Renderer.OnPicture = picture =>
        {
            lock (recorderGate) recorder?.Append(picture, picture.RtpTimestamp, Clock.Now);
        };
        // Which decoder the video is on, said once in the log (on the UDP thread, so through the dispatcher).
        Renderer.Notice = message =>
        {
            int session = streamSession;
            dispatcher.BeginInvoke(() => { if (streamSession == session) Append(message); });
        };
        Renderer.OnPictureStuck = stuck =>
        {
            int session = streamSession;
            dispatcher.BeginInvoke(() =>
            {
                if (streamSession != session) return;
                PictureStuckSince = stuck ? PictureStuckSince ?? DateTime.Now : null;
            });
        };
    }

    /// <param name="freshLog">false when restarting after a disconnect, to keep what led up to it.</param>
    public void Start(string uxplay, bool freshLog = true)
    {
        if (process != null || watchdog != null) return;
        receiverExited = false;
        int currentGeneration = ++generation;
        uxplayPath = uxplay;
        if (freshLog)
        {
            restartBudget.Reset();
            Log.Clear();
            OpenLogFile();
        }
        // Reserve the slot immediately. Callers may restore Disconnected before launch.
        StartWatchdog();
        FailureMessage = null;
        State = SlotState.Waiting;
        LaunchWhenReady(uxplay, currentGeneration);
    }

    /// <summary>Bind only after the old sender has exited. Its packets on a new socket would
    /// look current. Resume on the dispatcher so Stop can cancel this launch.</summary>
    private async void LaunchWhenReady(string uxplay, int currentGeneration)
    {
        try
        {
            await ReceiverProcess.Stops.WhenReady(Id);
            // A slow first network read shouldn't hold up receiver launches.
            if (!Network.WhenRead.IsCompleted)
                await Task.WhenAny(Network.WhenRead, Task.Delay(TimeSpan.FromSeconds(2)));
        }
        catch (Exception error)
        {
            if (generation == currentGeneration) LaunchFailed($"Couldn't start uxplay: {error.Message}");
            return;
        }
        if (generation != currentGeneration) return;
        var newReceiver = new UdpReceiver(Config.RtpPort, (bytes, count) => Handle(bytes, count, currentGeneration));
        try
        {
            newReceiver.Start();
        }
        catch (SocketException error)
        {
            LaunchFailed($"Couldn't listen on UDP port {Config.RtpPort} ({error.Message}).");
            return;
        }
        receiver = newReceiver;
        lock (streamGate) rtpGeneration = currentGeneration;

        var arguments = Config.UxPlayArguments(MaxFrameRate, AllowedDevices, SharpPicture, Settings.Current.ReceiverTagValue());
        NetworkSnapshot? launchSnapshot;
        try
        {
            process = new ReceiverProcess(uxplay, arguments,
                onLine: line => { if (generation == currentGeneration) Append(line, fromReceiver: true); },
                onExit: status => { if (generation == currentGeneration) ProcessExited(status); });
            launchSnapshot = Network.Latest;
            process.Start();
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException
            or IOException or UnauthorizedAccessException or ArgumentException)
        {
            LaunchFailed($"Couldn't start uxplay: {error.Message}");
            return;
        }
        processStartedAt = Clock.Now;
        receiverNetwork.Launch(launchSnapshot, processStartedAt);
        Network.RequestRead();
        StartCastServer();
        Append("Started: uxplay " + string.Join(' ', arguments.Select(argument => argument.Contains(' ') ? $"\"{argument}\"" : argument)));
        Append($"Expected receiver address: {AddressText(receiverNetwork.LaunchAddress)}");
    }

    private void LaunchFailed(string message)
    {
        Append(message);
        Fail(message);
    }

    public void Stop()
    {
        generation++;
        receiverExited = false;
        watchdog?.Stop();
        watchdog = null;
        StopReceiver();
        ResetStream();
        castPhoneChecking = null;
        ClosePairingCode();
        castServer?.Stop();
        castServer = null;
        AndroidProblem = null;
        castPhone = null;
        castPhoneHello = null;
        PhoneTurns = null;
        PhoneName = null;
        State = SlotState.Stopped;
    }

    private void StopReceiver()
    {
        lock (streamGate) rtpGeneration = null;
        process?.Stop(Id);
        process = null;
        processStartedAt = null;
        if (receiver is { } oldReceiver) ReceiverProcess.Stops.Track(Id, Task.Run(oldReceiver.Stop));
        receiver = null;
    }

    /// <summary>Ends the old stream while leaving the recording armed and the phone's display name in place.</summary>
    private void ResetStream()
    {
        string sourceName = PhoneName ?? Config.LastPhoneName ?? Name;
        lock (streamGate)
        {
            streamSession++;
            streamingPhone = null;
            depacketizer.Reset();
            meter.Reset();
            lostPacketsCounted = depacketizer.LostPackets;
            lastNotified = 0;
            lastDimensions = null;
            lastLatencyReport = 0;
            castStreamCodec = VideoCodec.H264;
            Renderer.Reset();
            lock (recorderGate)
            {
                recordingSession++;
                if (recorder != null)
                {
                    recorder.EndFile();
                    recorder.Source = new RecordingSource(sourceName, "", recordingSession);
                }
            }
        }
        recordingDeviceId = null;
        Stats.ClearStream();
        Stats.Decoder = null;
        lastSignOfLifeAt = null;
        pausedAt = null;
        LastFrameAt = null;
        HasPicture = false;
        PictureStuckSince = null;
        VideoSize = null;
        ConnectedSince = null;
    }

    public void Restart(string uxplay)
    {
        Stop();
        Start(uxplay);
    }

    public void Rename(string name, string? uxplay)
    {
        Config.Name = name;
        Changed(nameof(Name));
        if (uxplay != null && process != null) Restart(uxplay);
    }

    private void Fail(string message, bool exited = false)
    {
        // Close the stream and any pairing window before leaving the tile Failed.
        string? phone = PhoneName;
        Stop();
        receiverExited = exited;
        PhoneName = phone;
        listing?.SetRegistered(false);
        FailureMessage = message;
        Changed(nameof(FailureMessage));
        State = SlotState.Failed;
    }

    // MARK: OBS feed

    /// <summary>Sends the slot's picture to OBS through Spout, under <paramref name="name"/>, or
    /// stops. Reports the result of a new sender to <paramref name="started"/>, if supplied.</summary>
    public void SetObsFeed(bool on, string name, Action<string?>? started = null)
    {
        if (on)
        {
            if (spoutFeed != null)
            {
                spoutFeed.Name = name;
            }
            else if (SpoutFeed.Create(name, (sender, error) =>
            {
                if (spoutFeed != sender) return;
                if (error != null)
                {
                    spoutFeed = null;
                    Renderer.OnShow = null;
                    ObsFeedChanged();
                    Append($"Couldn't start a Spout feed: {error.ReplaceLineEndings(" ")}");
                }
                started?.Invoke(error);
            }) is { } feed)
            {
                spoutFeed = feed;
                feed.PassesFrames = CarriesPhoneFrames;
                UpdateFeedBezel();
                Renderer.OnShow = feed.PublishFrame;
                if (Renderer.CurrentPicture() is { } picture)
                {
                    feed.PublishFrame(picture);
                    picture.Release();
                }
            }
            else
            {
                return;
            }
        }
        else
        {
            Renderer.OnShow = null;
            spoutFeed?.Stop();
            spoutFeed = null;
        }
        ObsFeedChanged();
    }

    private void ObsFeedChanged()
    {
        Changed(nameof(SendsToObs));
        Changed(nameof(ObsFeedName));
    }

    /// <summary>Remembers this slot's own OBS feed choice; null follows the setting for all slots.</summary>
    public void RememberObsFeed(bool? choice) => Config.ObsFeed = choice;

    private bool showsBezel;
    /// <summary>Whether the picture has a phone frame around it, on the wall and in its own window.
    /// Set by the store from the slot's own choice or the setting for all slots.</summary>
    public bool ShowsBezel { get => showsBezel; set => Set(ref showsBezel, value); }

    /// <summary>Whether the frame is drawn now: only around a phone's picture, so an empty or
    /// disconnected slot shows its standby picture bare, and the frame comes back styled after
    /// whichever phone connects next.</summary>
    public bool DrawsBezel => ShowsBezel && ShowsPicture;

    /// <summary>Remembers this slot's own bezel choice; null follows the setting for all slots.</summary>
    public void RememberBezel(bool? choice) => Config.Bezel = choice;

    /// <summary>The frame for a picture of this size (the phone's shape), styled after the last phone.</summary>
    public BezelGeometry Bezel(Size picture) => new(Config.LastPhoneModel, picture.Width, picture.Height, PhoneTurns);

    private int? phoneTurns;

    /// <summary>Which way up the Android phone says it's held (see <see cref="CastMessage.Orientation"/>);
    /// null for an iPhone or an older Android app, which don't say.</summary>
    public int? PhoneTurns
    {
        get => phoneTurns;
        private set
        {
            if (!Set(ref phoneTurns, value)) return;
            if (spoutFeed != null) spoutFeed.BezelTurns = value;
        }
    }

    /// <summary>Whether the OBS feed has the phone frame around the picture, with see-through corners.</summary>
    public bool FramesObsFeed => Config.FeedBezel ?? false;

    /// <summary>Puts the phone frame around the OBS feed's picture, or takes it off. The store
    /// re-sends the standby picture.</summary>
    public void SetFramesObsFeed(bool on)
    {
        Config.FeedBezel = on ? true : null;
        UpdateFeedBezel();
        if (ShowsPicture && Renderer.CurrentPicture() is { } picture)
        {
            spoutFeed?.PublishFrame(picture);
            picture.Release();
        }
        Changed(nameof(FramesObsFeed));
    }

    /// <summary>The feed's frame follows the last phone's model.</summary>
    private void UpdateFeedBezel()
    {
        if (spoutFeed == null) return;
        spoutFeed.Bezel = FramesObsFeed ? BezelGeometry.StyleFor(Config.LastPhoneModel) : null;
        spoutFeed.BezelTurns = PhoneTurns;
    }

    /// <summary>Whether the phone appears in the Stage window while it's mirroring. Off until it's
    /// put on the Stage (see <see cref="StagePhones"/>).</summary>
    public bool ShowsOnStage => Config.OnStage ?? false;

    public void SetShowsOnStage(bool on)
    {
        Config.OnStage = on ? true : null;
        Changed(nameof(ShowsOnStage));
    }

    /// <summary>True while the slot is sending its picture to OBS.</summary>
    public bool SendsToObs => spoutFeed != null;
    /// <summary>The name OBS lists the slot's feed under, while it's on.</summary>
    public string? ObsFeedName => spoutFeed?.Name;

    /// <summary>Sends a still picture (the standby picture) down the OBS feed, if it's on, without
    /// the phone frame.</summary>
    public void SendToObs(Picture picture) => spoutFeed?.Publish(picture, framed: false);

    public void SetStandby(StandbyPicture? standby)
    {
        Config.Standby = standby;
        Changed(nameof(Config));
    }

    /// <summary>True while there's a current picture: live, or paused on its last frame.</summary>
    public bool ShowsPicture => HasPicture && State is SlotState.Live or SlotState.Paused;

    // MARK: Screenshots

    public enum ScreenshotOutcome { Saved, NoPicture, Failed }

    /// <summary>Saves the picture on screen now, at the stream's full size, to the screenshots folder.</summary>
    public void TakeScreenshot() => TakeScreenshot(null);

    public void TakeScreenshot(Action<ScreenshotOutcome>? completion)
    {
        if (dispatcher.HasShutdownStarted)
        {
            completion?.Invoke(ScreenshotOutcome.Failed);
            return;
        }
        if (!ShowsPicture || Renderer.CurrentPicture() is not { } picture)
        {
            completion?.Invoke(ScreenshotOutcome.NoPicture);
            return;
        }

        void ShuttingDown(object? sender, EventArgs e) => Complete(ScreenshotOutcome.Failed);
        void Complete(ScreenshotOutcome outcome)
        {
            if (completion == null) return;
            dispatcher.ShutdownStarted -= ShuttingDown;
            var callback = completion;
            completion = null;
            callback(outcome);
        }
        // The dispatcher can stop before the save posts its result.
        if (completion != null) dispatcher.ShutdownStarted += ShuttingDown;

        string baseName = PhoneName ?? Config.LastPhoneName ?? Name;
        _ = Task.Run(() =>
        {
            string? path = null;
            Exception? failure = null;
            try
            {
                path = Screenshots.Save(picture, baseName);
            }
            catch (Exception error)
            {
                failure = error;
            }
            finally { picture.Release(); }

            dispatcher.BeginInvoke(() =>
            {
                try
                {
                    if (failure != null) Append($"Screenshot failed: {failure.Message}");
                    else
                    {
                        ScreenshotSavedAt = DateTime.Now;
                        Changed(nameof(ScreenshotSavedAt));
                        Append($"Saved screenshot {Path.GetFileName(path)}");
                    }
                }
                finally { Complete(failure == null ? ScreenshotOutcome.Saved : ScreenshotOutcome.Failed); }
            });
        });
    }

    // MARK: Recording

    public void StartRecording()
    {
        if (RecordingSince != null) return;
        var newRecorder = new SlotRecorder(SaveFolders.Recordings,
            new RecordingSource(PhoneName ?? Config.LastPhoneName ?? Name, recordingDeviceId ?? "", recordingSession));
        newRecorder.OnError = message => dispatcher.BeginInvoke(() =>
        {
            Append($"Recording: {message}");
            // A recording already stopped can still report finishing its last file.
            if (IsCurrent(newRecorder)) RecordingError = message;
        });
        newRecorder.OnNotice = message => dispatcher.BeginInvoke(() => Append($"Recording: {message}"));
        newRecorder.OnRecovered = () => dispatcher.BeginInvoke(() =>
        {
            if (!IsCurrent(newRecorder)) return;
            RecordingError = null;
            Append("Recording: writing again");
        });
        lock (recorderGate)
        {
            recorder = newRecorder;
            // Start with the picture on screen now: a still screen sends nothing until it changes.
            if (State is (SlotState.Live or SlotState.Paused) && Renderer.CurrentPicture() is { } picture)
            {
                newRecorder.Append(picture, null, Clock.Now);
                picture.Release();
            }
        }
        RecordingError = null;
        RecordingSince = DateTime.Now;
        Append($"Recording to {SaveFolders.Recordings}");
    }

    private bool IsCurrent(SlotRecorder candidate)
    {
        lock (recorderGate) return ReferenceEquals(recorder, candidate);
    }

    public void StopRecording()
    {
        if (RecordingSince == null) return;
        SlotRecorder? finished;
        lock (recorderGate)
        {
            finished = recorder;
            recorder = null;
        }
        if (finished != null) trackRecordingFinish(Task.Run(finished.Close));
        RecordingSince = null;
        Append("Recording stopped");
    }

    // MARK: UDP thread

    private void Handle(byte[] datagram, int count, int receiverGeneration)
    {
        if (RtpPacket.Parse(datagram.AsSpan(0, count)) is not { } packet) return;
        lock (streamGate)
        {
            if (rtpGeneration != receiverGeneration) return;
            var frames = depacketizer.Push(packet);
            double arrivedAt = Clock.Now;
            meter.Packet(packet.Payload.Length, depacketizer.LostPackets - lostPacketsCounted, arrivedAt);
            lostPacketsCounted = depacketizer.LostPackets;
            Deliver(frames, arrivedAt);
        }
    }

    /// <summary>An Android phone's reading thread: one picture from the phone.</summary>
    private void HandleCastVideo(CastConnection phone, long captureMicros, byte[] accessUnit)
    {
        var nalUnits = CastProtocol.AnnexBNalUnits(accessUnit);
        if (nalUnits.Count == 0) return;
        lock (streamGate)
        {
            if (phone != streamingPhone) return;
            if (CastProtocol.Codec(nalUnits) is VideoCodec codec) castStreamCodec = codec;
            var frame = new VideoFrame(nalUnits, CastProtocol.RtpTimestamp(captureMicros), castStreamCodec);
            double arrivedAt = Clock.Now;
            meter.Packet(accessUnit.Length, 0, arrivedAt);
            Deliver(new[] { frame }, arrivedAt);
            // Arrival minus capture time, on clocks with an unknown offset: only its rise above the
            // best so far means anything, which is what Lag vs best shows.
            if (arrivedAt - lastLatencyReport >= 1)
            {
                lastLatencyReport = arrivedAt;
                double latency = arrivedAt - captureMicros / 1e6;
                int session = streamSession;
                dispatcher.BeginInvoke(() => { if (streamSession == session) Stats.RecordLatency(latency); });
            }
        }
    }

    /// <summary>Under `streamGate`: decodes frames from either kind of phone and keeps the tile up to date.</summary>
    private void Deliver(IReadOnlyList<VideoFrame> frames, double arrivedAt)
    {
        int session = streamSession;
        bool rendered = false;
        foreach (var frame in frames)
        {
            bool shown;
            try
            {
                shown = Renderer.Render(frame, arrivedAt);
            }
            catch (Exception error) when (error is InvalidOperationException or DllNotFoundException or NotSupportedException)
            {
                // FFmpeg missing or unable to open a decoder: say so once rather than for every frame.
                string message = error.Message;
                dispatcher.BeginInvoke(() =>
                {
                    if (streamSession != session || State == SlotState.Failed) return;
                    Append($"Can't decode the video: {message}");
                    Fail($"Can't decode the video: {message}");
                });
                return;
            }
            meter.Frame(arrivedAt, frame.IsKeyframe, shown ? Clock.Now - arrivedAt : null);
            rendered |= shown;
        }
        if (meter.SnapshotIfDue(arrivedAt) is { } snapshot)
        {
            string? codec = Renderer.CodecDescription;
            string? decoder = Renderer.DecoderDescription;
            dispatcher.BeginInvoke(() =>
            {
                if (streamSession != session) return;
                Stats.Stream = snapshot;
                Stats.Codec = codec;
                Stats.Decoder = decoder;
            });
        }
        if (!rendered) return;

        // Tell the UI at most a few times a second; the bitmap shows every frame by itself.
        double now = Clock.Now;
        var dimensions = Renderer.Dimensions;
        bool sizeChanged = dimensions != lastDimensions;
        if (!sizeChanged && now - lastNotified <= 0.5) return;
        lastNotified = now;
        lastDimensions = dimensions;

        dispatcher.BeginInvoke(() =>
        {
            if (streamSession != session) return;
            LastFrameAt = DateTime.Now;
            HasPicture = true;
            if (dimensions is var (width, height))
            {
                var size = new Size(width, height);
                VideoSize = size;
                LastPictureSize = size;
            }
            lastSignOfLifeAt = DateTime.Now;
            bool pauseSettled = pausedAt is not DateTime paused || (DateTime.Now - paused).TotalSeconds > 3;
            if (State is not (SlotState.Live or SlotState.Disconnected) && (State != SlotState.Paused || pauseSettled))
                State = SlotState.Live;
        });
    }

    // MARK: Android phones (Mirror Wall Cast)

    private void StartCastServer()
    {
        AndroidProblem = null;
        var server = new CastServer(Config.CastPort, requestPairingCooldown, CastPhoneConnected);
        try
        {
            server.Start();
            castServer = server;
        }
        catch (SocketException error)
        {
            AndroidProblem = $"Port {Config.CastPort} couldn't be opened";
            listing?.SetRegistered(false);
            Append($"Android phones can't connect to this slot: couldn't listen on port {Config.CastPort} ({error.Message})");
        }
        UpdateListing();
    }

    /// <summary>A free slot is on the Android app's list; one in use drops off it until it's free
    /// again. Leaves the listing alone while the slot is between receivers (Stop, then Start).</summary>
    private void UpdateListing(bool refresh = false)
    {
        if (refresh && watchdog != null && !CarriesPhoneFrames) refreshListing = true;
        if (castServer == null) return;
        bool listed = !CarriesPhoneFrames;
        if (listed && (listing == null || listingName != Name))
        {
            listing?.Dispose();
            listing = DnsServiceAdvertiser.Create(Name, CastServer.ServiceType, Config.CastPort);
            listingName = Name;
        }
        listing?.SetRegistered(listed, refreshListing);
        refreshListing = false;
    }

    /// <summary>The server's thread: wires up a new connection. Nothing is decided until the phone
    /// says hello.</summary>
    private void CastPhoneConnected(CastConnection phone)
    {
        phone.OnMessage = message =>
        {
            if (message is CastMessage.Video video) HandleCastVideo(phone, video.CaptureMicros, video.AccessUnit);
            else dispatcher.BeginInvoke(() => CastMessageArrived(message, phone));
        };
        phone.OnClose = () => dispatcher.BeginInvoke(() => CastPhoneLeft(phone));
    }

    private void CastMessageArrived(CastMessage message, CastConnection phone)
    {
        if (message is CastMessage.Hello hello)
        {
            CastPhoneSaidHello(hello.Info, phone);
            return;
        }
        if (phone != castPhone) return;
        switch (message)
        {
            case CastMessage.Paused:
                Apply(new UxPlayEvent.StreamPaused());
                break;
            case CastMessage.Resumed:
                Apply(new UxPlayEvent.StreamStarted());
                break;
            case CastMessage.Heartbeat:
                Apply(new UxPlayEvent.Heartbeat());
                // A still screen sends no pictures; don't leave the last second's numbers up.
                if (LastFrameAt is DateTime last && (DateTime.Now - last).TotalSeconds > 1.5 &&
                    Stats.Stream is { } stream && stream.FramesPerSecond != 0)
                {
                    Stats.Stream = stream with { FramesPerSecond = 0, BitsPerSecond = 0 };
                }
                phone.Send(new CastMessage.Ping((ulong)Stopwatch.GetTimestamp()));
                break;
            case CastMessage.Pong pong:
                long now = Stopwatch.GetTimestamp();
                if (now > (long)pong.Value) Stats.RoundTrip = (now - (long)pong.Value) / (double)Stopwatch.Frequency;
                break;
            case CastMessage.Bye:
                Append($"{PhoneName ?? "The Android phone"} stopped sharing");
                break;
            case CastMessage.Orientation orientation:
                PhoneTurns = orientation.Turns;
                break;
            case CastMessage.Log log:
                SavePhoneLog(log.Data);
                break;
        }
    }

    /// <summary>The phone sent its recent log (when it connected, or as it stopped sharing). It's saved
    /// next to this slot's log as phone-&lt;name&gt;-&lt;id&gt;.log, replacing that phone's last one, so it can be
    /// read, or collected with the rest by Collect Logs…, without touching the phone.</summary>
    private void SavePhoneLog(byte[] payload)
    {
        if (castPhoneHello is not { } hello) return;
        string slotName = Name;
        Task.Run(() =>
        {
            string message;
            try
            {
                var saved = PhoneLog.Save(payload, hello.Name, hello.Model, hello.DeviceId, slotName, AppPaths.Logs);
                if (saved == null) return;
                message = $"Saved {hello.Name}'s log ({saved.Lines} lines) to {Path.GetFileName(saved.Path)}";
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                message = $"Couldn't save {hello.Name}'s log: {error.Message}";
            }
            dispatcher.BeginInvoke(() => Append(message));
        });
    }

    private void CastPhoneSaidHello(CastHello hello, CastConnection phone)
    {
        if (castServer == null || castPhone != null)
        {
            phone.Refuse($"{Name} is showing another phone.");
            return;
        }
        if (State is SlotState.Connecting or SlotState.Live or SlotState.Paused)
        {
            phone.Refuse($"{Name} is showing {PhoneName ?? "another phone"}.");
            return;
        }
        // With pairing required, being paired is what lets an Android phone in; the allow-list is
        // for everything else.
        if (!CastTrust.RequirePairing && AllowedDevices is { } allowed && !allowed.Contains(hello.DeviceId))
        {
            OnPhoneSeen?.Invoke(new KnownPhone(hello.DeviceId, hello.Name, hello.Model, DateTime.Now));
            Append($"Turned away {hello.Name} ({hello.Model}): not on the allow-list");
            phone.Refuse($"This phone isn't allowed on {Name}. It can be allowed in Mirror Wall's Settings.");
            return;
        }
        var decision = CastTrust.DecideConnection(hello);
        if (castPhoneChecking is { } checking)
        {
            // A newcomer about to be turned away takes nobody's place.
            bool canReplace = decision != CastSecurity.ConnectionDecision.PairedPhoneRequiresEncryption
                && (!CastTrust.RequirePairing || decision == CastSecurity.ConnectionDecision.SecurePaired);
            if (!checking.MakeWayForNewcomer(canReplace))
            {
                phone.Refuse($"{Name} is pairing with another phone. Try again in a minute.");
                return;
            }
            ClosePairingCode();
        }
        castPhoneChecking = phone;
        phone.Authenticate(hello, decision, CastTrust.RequirePairing, Name, SlotStore.ComputerName is { Length: > 0 } computer ? computer : Name,
            code => dispatcher.BeginInvoke(() =>
            {
                if (code is not int shown)
                {
                    if (pairingPhone == phone) ClosePairingCode();
                    return;
                }
                if (castPhoneChecking != phone) return;
                pairingPhone = phone;
                Append($"Pairing an Android phone: {hello.Name} ({hello.Model}), code shown on this PC");
                OnPairingCode?.Invoke(new CastPairingPrompt(hello.Name, hello.Model, shown, phone.CancelPairing));
            }),
            result => dispatcher.BeginInvoke(() =>
            {
                if (castPhoneChecking != phone) return;
                castPhoneChecking = null;
                if (pairingPhone == phone) ClosePairingCode();
                CastPhoneReady(hello, phone, result);
            }));
    }

    private void ClosePairingCode()
    {
        if (pairingPhone == null) return;
        pairingPhone = null;
        OnPairingCode?.Invoke(null);
    }

    /// <summary>The phone is through pairing or the handshake (or needed neither): it takes the slot,
    /// unless something else took it meanwhile.</summary>
    private void CastPhoneReady(CastHello hello, CastConnection phone, CastAuthentication result)
    {
        if (castServer == null || castPhone != null)
        {
            phone.Refuse($"{Name} is showing another phone.");
            return;
        }
        if (State is SlotState.Connecting or SlotState.Live or SlotState.Paused)
        {
            phone.Refuse($"{Name} is showing {PhoneName ?? "another phone"}.");
            return;
        }
        if (result.Secure && result.NewlyPaired && result.PhoneKey is { } key)
        {
            Append($"Paired {hello.Name} ({hello.Model}) with this PC");
            OnPhonePaired?.Invoke(new PairedPhone(key, hello.Name, hello.Model, hello.DeviceId, DateTime.Now));
        }
        castPhone = phone;
        castPhoneHello = hello;
        PhoneTurns = null;
        Append($"Android phone connecting: {hello.Name} ({hello.Model}) from {phone.RemoteDescription}{(result.Secure ? ", paired and encrypted" : "")}");
        // Take the slot off iPhones' Screen Mirroring list while the Android phone has it. The
        // generation bump keeps the stopping uxplay's exit, and any pending restart, from touching
        // the slot.
        generation++;
        StopReceiver();
        ResetStream();
        Apply(new UxPlayEvent.ClientConnecting(hello.Name, hello.Model, hello.DeviceId));
        lock (streamGate) streamingPhone = phone;
        phone.Accept(new CastWelcome(Name, MaxFrameRate, SharpPicture));
    }

    /// <summary>The Android phone hung up, or the connection broke. Ends like an iPhone
    /// disconnecting: Disconnected, then a fresh uxplay so iPhones can see the slot again.</summary>
    private void CastPhoneLeft(CastConnection phone)
    {
        if (phone == castPhoneChecking) castPhoneChecking = null;
        if (phone == pairingPhone) ClosePairingCode();
        if (phone != castPhone) return;
        Append($"{PhoneName ?? "The Android phone"} disconnected");
        PhoneDropped();
    }

    // MARK: UI thread

    /// <summary>Logs a line. Only the receiver's own output is read for events: Mirror Wall's lines
    /// can quote a phone's name, and a name like "x connection request from y with deviceID z" must
    /// not look like the receiver reporting a phone.</summary>
    private void Append(string line, bool fromReceiver = false)
    {
        var uxplayEvent = fromReceiver ? UxPlayEvent.Parse(line) : null;
        // Latency reports come every second; they feed the stats overlay, not the log.
        if (uxplayEvent is not UxPlayEvent.VideoLatency)
        {
            var now = DateTime.Now;
            // A new day: start a new file, so History holds one file per slot per day.
            if (logFile != null && now.Date != logFileDay) OpenLogFile();
            try { logFile?.WriteLine(now.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture) + " " + line); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            // The receiver's once-a-second counts go to the file only, so they don't crowd the log window.
            if (!line.Contains("Mirror Wall receiver counts:"))
            {
                Log.Add(line);
                while (Log.Count > 300) Log.RemoveAt(0);
            }
        }
        if (uxplayEvent != null) Apply(uxplayEvent);
    }

    /// <summary>A phone newer than this copy of Mirror Wall's name table connects with a model code that
    /// has no name yet ("iPhone18,9"). Asks <see cref="PhoneModelDirectory"/> for it, which asks AppleDB
    /// once and remembers, then shows the name where the code was.</summary>
    private void LookUpModelName(string model)
    {
        if (model.Length == 0 || PhoneModels.IsKnown(model)) return;
        _ = Task.Run(async () =>
        {
            var result = await PhoneModelDirectory.Shared.LookUpAsync(model).ConfigureAwait(false);
            dispatcher.BeginInvoke(() =>
            {
                switch (result)
                {
                    case PhoneModelLookup.Found found:
                        Append($"Looked up {model} online: {found.Name}");
                        if (Config.LastPhoneModel == model) Stats.PhoneModel = found.Name;
                        break;
                    case PhoneModelLookup.NotFound:
                        Append($"The online list has no name for {model} yet");
                        break;
                    case PhoneModelLookup.Failed failed:
                        Append($"Couldn't look up the name of {model} online: {failed.Reason}");
                        break;
                }
            });
        });
    }

    private void Apply(UxPlayEvent uxplayEvent)
    {
        switch (uxplayEvent)
        {
            case UxPlayEvent.ClientConnecting(var name, var model, var deviceId):
                // A request can follow the first pictures or come from a phone uxplay won't admit.
                // Split the movie for a different phone while keeping the decoder and its callbacks.
                bool differentPhone = recordingDeviceId != null && (recordingDeviceId != deviceId || PhoneName != name);
                var now = DateTime.Now;
                PhoneName = name;
                if (!HasPicture || differentPhone || ConnectedSince == null) ConnectedSince = now;
                recordingDeviceId = deviceId;
                lock (recorderGate)
                {
                    if (differentPhone)
                    {
                        recorder?.EndFile();
                        recordingSession++;
                    }
                    if (recorder != null) recorder.Source = new RecordingSource(name, deviceId, recordingSession);
                }
                Stats.PhoneModel = model.Length == 0 ? null : PhoneModels.Name(model);
                LookUpModelName(model);
                Stats.Connections++;
                if (deviceId.Length > 0) OnPhoneSeen?.Invoke(new KnownPhone(deviceId, name, model, DateTime.Now));
                if (Config.LastPhoneName != name || (model.Length > 0 && Config.LastPhoneModel != model))
                {
                    Config.LastPhoneName = name;
                    if (model.Length > 0) Config.LastPhoneModel = model;
                    UpdateFeedBezel();
                    Changed(nameof(Config));
                    OnConfigChanged?.Invoke();
                }
                lastSignOfLifeAt = HasPicture ? now : null;
                State = HasPicture ? SlotState.Live : SlotState.Connecting;
                break;
            case UxPlayEvent.StreamStarted:
                if (State == SlotState.Paused || (HasPicture && State is (SlotState.Connecting or SlotState.Disconnected)))
                    State = HasPicture ? SlotState.Live : SlotState.Connecting;
                break;
            case UxPlayEvent.StreamPaused:
                pausedAt = DateTime.Now;
                if (State is SlotState.Live or SlotState.Connecting) State = SlotState.Paused;
                break;
            case UxPlayEvent.OpenConnections(0):
            case UxPlayEvent.LostConnection:
                if (State is not (SlotState.Waiting or SlotState.Disconnected)) PhoneDropped();
                break;
            case UxPlayEvent.Heartbeat:
                lastSignOfLifeAt = DateTime.Now;
                Stats.Heartbeat();
                break;
            case UxPlayEvent.NetworkRoundTrip(var seconds):
                Stats.RoundTrip = seconds;
                break;
            case UxPlayEvent.VideoLatency(var seconds):
                Stats.RecordLatency(seconds);
                break;
        }
    }

    private void StartWatchdog()
    {
        watchdog?.Stop();
        watchdog = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        watchdog.Tick += (_, _) =>
        {
            CheckForSilence();
            RefreshReceiverAddress();
        };
        watchdog.Start();
    }

    private void CheckForSilence()
    {
        // iPhones only: an Android phone keeps checking in with its screen off, and says itself
        // when its screen comes back on.
        if (State == SlotState.Paused && castPhone == null && pausedAt is DateTime paused && lastSignOfLifeAt is DateTime heard
            && DateTime.Now - paused > StillScreenLimit && DateTime.Now - heard <= SilenceLimit)
        {
            Append($"Still connected {StillScreenLimit.TotalSeconds:0} seconds after the phone paused its stream, so its screen is on; showing it as live");
            State = SlotState.Live;
            return;
        }
        if (!CarriesPhoneFrames) return;
        // A request alone starts the longer clock. A check-in or a picture switches to the
        // normal silence limit. Receiver start/pause messages don't count as check-ins.
        var limit = lastSignOfLifeAt == null ? ConnectingSilenceLimit : SilenceLimit;
        if ((lastSignOfLifeAt ?? ConnectedSince) is not DateTime last || DateTime.Now - last < limit) return;
        Append($"No check-in or video from the phone for {limit.TotalSeconds:0} seconds; treating it as disconnected");
        PhoneDropped();
    }

    private void PhoneDropped()
    {
        bool wasMirroring = CarriesPhoneFrames;
        ResetStream();
        castPhone = null;
        castPhoneHello = null;
        PhoneTurns = null;
        State = SlotState.Disconnected;
        RestartReceiverSoon();
        if (wasMirroring) OnPhoneDropped?.Invoke();
    }

    public void NetworkObserved(NetworkSnapshot snapshot, double began, bool relist)
    {
        if (State == SlotState.Stopped) return;
        receiverNetwork.Observe(snapshot, began);
        if (relist) UpdateListing(refresh: true);
        RefreshReceiverAddress();
    }

    private void RefreshReceiverAddress()
    {
        if (State == SlotState.Stopped || CarriesPhoneFrames || HasPicture || castPhone != null || castPhoneChecking != null) return;
        // A failed receiver has already exited. A null process in any other slot means its
        // replacement is still launching, or the Android phone's receiver hasn't been replaced yet.
        if (process == null && !(State == SlotState.Failed && receiverExited)) return;
        var snapshot = Network.Latest;
        if (uxplayPath == null || !receiverNetwork.ShouldRefresh(snapshot, Network.IsSettled)) return;
        Append($"Receiver address changed from {AddressText(receiverNetwork.LaunchAddress)} to {AddressText(snapshot?.ReceiverAddress)}; restarting uxplay");
        RestartFreeReceiver(uxplayPath);
    }

    private static string AddressText(NetworkAddress? address) => address?.Address ?? "no IPv4 address";

    private void RestartFreeReceiver(string uxplay)
    {
        bool disconnected = State == SlotState.Disconnected;
        string? phone = PhoneName;
        Stop();
        Start(uxplay, freshLog: false);
        if (disconnected && State == SlotState.Waiting)
        {
            PhoneName = phone;
            State = SlotState.Disconnected;
        }
    }

    /// <summary>
    /// After a phone disconnects, uxplay sometimes fails to rebuild its video output. Start a fresh
    /// receiver after a moment if the slot is still disconnected from that same drop.
    /// </summary>
    private void RestartReceiverSoon()
    {
        int currentGeneration = generation;
        int droppedSession = streamSession;
        // A moment for uxplay to finish logging the disconnect.
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (generation != currentGeneration || streamSession != droppedSession
                || State != SlotState.Disconnected) return;
            if (HasPicture)
            {
                ConnectedSince ??= DateTime.Now;
                State = SlotState.Live;
                return;
            }
            if (uxplayPath == null) return;
            Append("Restarting the receiver so the next connection starts fresh");
            RestartFreeReceiver(uxplayPath);
        };
        timer.Start();
    }

    /// <summary>Mirrors the log to %LOCALAPPDATA%\Mirror Wall\Logs\slot-N.log for troubleshooting.
    /// Each start, and each new day, moves the log so far to Logs\History, where logs are kept for
    /// 30 days.</summary>
    private void OpenLogFile()
    {
        CloseLogFile();
        try
        {
            Directory.CreateDirectory(AppPaths.Logs);
            var path = Path.Combine(AppPaths.Logs, $"slot-{Config.Id}.log");
            string history = Path.Combine(AppPaths.Logs, LogHistory.FolderName);
            // Earlier versions kept only the log before last, under this name.
            LogHistory.Archive(Path.Combine(AppPaths.Logs, $"slot-{Config.Id}.previous.log"), Config.Id, history);
            LogHistory.Archive(path, Config.Id, history);
            logFile = new StreamWriter(path, append: false);
            logFile.AutoFlush = true;
            logFileDay = DateTime.Today;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            CloseLogFile();
        }
    }

    private void CloseLogFile()
    {
        try { logFile?.Dispose(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        logFile = null;
    }

    private void ProcessExited(int status)
    {
        Append($"uxplay exited with status {status}");
        process = null;
        double now = Clock.Now;
        if (uxplayPath == null || processStartedAt is not double started || !restartBudget.AllowRestart(now, now - started))
        {
            Fail($"The receiver stopped (exit status {status}). Use Restart, or check the log.", exited: true);
            RefreshReceiverAddress();
            return;
        }
        bool wasMirroring = CarriesPhoneFrames;
        string? phone = PhoneName;
        Append("Starting a fresh receiver");
        Stop();
        Start(uxplayPath, freshLog: false);
        if ((wasMirroring || phone != null) && State == SlotState.Waiting)
        {
            PhoneName = phone;
            State = SlotState.Disconnected;
        }
        if (wasMirroring) OnPhoneDropped?.Invoke();
    }

    /// <summary>Start the grace period for every receiver before waiting on any OBS feed.</summary>
    public void AskReceiverToQuit() => process?.Stop(Id);

    /// <summary>Stops everything for good, when the app quits.</summary>
    public void Shutdown()
    {
        StopRecording();
        // Not SetObsFeed(false): the feed is still on in the saved settings, for next time.
        Renderer.OnShow = null;
        spoutFeed?.Stop();
        spoutFeed = null;
        Stop();
        listing?.Dispose();
        listing = null;
        Renderer.Dispose();
        CloseLogFile();
    }
}
