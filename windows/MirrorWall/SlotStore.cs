using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Net;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>
/// The list of slots, their own windows, the uxplay location, and saving all of them. A port of
/// the Mac app's SlotStore. UI thread only.
/// </summary>
internal sealed class SlotStore : Observable
{
    public ObservableCollection<Slot> Slots { get; } = new();
    public const int MaxSlots = 8;

    private readonly Settings settings = Settings.Current;
    private readonly Dictionary<int, PopOutWindow> popOutWindows = new();
    /// <summary>Recorders still closing, including those from removed slots.</summary>
    private readonly List<Task> recordingFinishes = new();
    private StageWindow? stageWindow;
    private readonly StreamDeckControl streamDeck;
    /// <summary>Set while quitting, so windows closing then are still reopened next launch.</summary>
    private bool terminating;

    public SlotStore()
    {
        Stage = new StageController(this);
        // Names looked up for newer iPhones are kept in phone-models.json beside the settings.
        PhoneModelDirectory.Shared.Configure(Path.Combine(AppPaths.Data, "phone-models.json"), () => settings.LookUpPhoneModels);
        var dispatcher = Application.Current.Dispatcher;
        Network = new NetworkMonitor(dispatcher);
        Network.Observed += (snapshot, began, relist) =>
        {
            foreach (var slot in Slots) slot.NetworkObserved(snapshot, began, relist);
        };
        PhoneModelDirectory.Shared.Learned += () => dispatcher.BeginInvoke(() => Changed(nameof(KnownPhones)));
        var configs = settings.Slots ?? Enumerable.Range(1, 2).Select(id => new SlotConfig(id, SlotConfig.DefaultName(id, ComputerName))).ToList();
        // The Stage starts empty unless it's set to remember the phones chosen last time.
        if (settings.StagePhones != StagePhones.Chosen)
        {
            foreach (var config in configs) config.OnStage = null;
        }
        if (!SlotConfig.FrameRates.Contains(settings.MaxFrameRate)) settings.MaxFrameRate = 30;
        foreach (var config in configs.OrderBy(config => config.Id))
        {
            var slot = new Slot(config, TrackRecordingFinish, Network);
            Watch(slot);
            Slots.Add(slot);
        }
        UxPlayPath = LocateUxPlay(settings.UxPlayPath);
        // After the slots, which decide which phones are on the Stage.
        Stage.Attach();
        streamDeck = new StreamDeckControl(this, () => Changed(nameof(StreamDeckFailed)));
        StreamDeckSetup = new StreamDeckSupport(this, () => Changed(nameof(StreamDeckSetup)));
        Save();
        var titles = WindowTitles;
        foreach (var slot in Slots.Where(WantsObsFeed)) SetSlotObsFeed(slot, true, titles[slot.Id]);
    }

    /// <summary>What's on the Stage: phones, windows and cameras, their arrangement and the scenes.</summary>
    public StageController Stage { get; }

    public NetworkMonitor Network { get; }

    /// <summary>The windows being sent to OBS (File › Send a Window to OBS).</summary>
    public WindowFeedStore WindowFeeds { get; } = new();

    /// <summary>The PC's name, as set in Settings › System › About (with its own capitals).</summary>
    public static string? ComputerName
    {
        get
        {
            try { return Dns.GetHostName(); }
            catch (System.Net.Sockets.SocketException) { return Environment.MachineName; }
        }
    }

    public string? UxPlayPath { get; private set; }

    public int MaxFrameRate => settings.MaxFrameRate;
    public bool SmoothMotion => settings.SmoothMotion;
    public bool SharpPicture => settings.SharpPicture;
    public PopOutSize PopOutSize => settings.PopOutSize;
    public bool PopOutSizeLocked => settings.PopOutSizeLocked;
    public IReadOnlyList<KnownPhone> KnownPhones => settings.KnownPhones;
    public bool AllowListEnabled => settings.AllowListEnabled;
    /// <summary>Android phones have to be paired with this PC once before they can share to it, and
    /// are encrypted from then on. Off by default: any Android phone can connect, as before.</summary>
    public bool RequireCastPairing => settings.RequireCastPairing;
    /// <summary>Android phones paired with this PC, newest first. They connect encrypted either way.</summary>
    public IReadOnlyList<PairedPhone> PairedPhones => settings.PairedPhones;
    public IReadOnlyCollection<string> AllowedDeviceIds => settings.AllowedDevices;
    public StandbyPicture DefaultStandby => settings.DefaultStandby;
    /// <summary>Every slot sends its picture to OBS unless turned off in its own menu. Off by default.</summary>
    public bool ObsFeedForAllSlots => settings.ObsFeedForAllSlots;
    /// <summary>Reopens the slots' own windows that were open when Mirror Wall last quit. Off by default.</summary>
    public bool ReopensOwnWindows => settings.ReopenOwnWindows;
    /// <summary>Every slot shows a phone frame around its picture unless turned off in its own menu. Off by default.</summary>
    public bool BezelsForAllSlots => settings.BezelsForAllSlots;
    /// <summary>Keeps the PC and its screen awake while a phone is mirroring or a slot is recording. On by default.</summary>
    public bool KeepsAwake => settings.KeepAwake;
    /// <summary>Shows Mirror Wall's icon in the notification area, and keeps the app running (and
    /// mirroring) when the wall's window is closed. On by default.</summary>
    public bool ShowsTrayIcon => settings.TrayIcon;
    /// <summary>Looks up the names of iPhone models newer than this copy of Mirror Wall online. Off until the person says yes.</summary>
    public bool LooksUpPhoneModels => settings.LookUpPhoneModels;
    /// <summary>Open to the Stage at launch, with the wall tucked away. Off by default.</summary>
    public bool OpensToStage => settings.OpenToStage;
    public bool ShowsAndroidQr => settings.ShowAndroidQr;
    public bool EmptySlotsInWall => settings.EmptySlotsInWall;
    /// <summary>Which phones the Stage shows. None at launch by default.</summary>
    public StagePhones StagePhones => settings.StagePhones;
    public bool StreamDeckEnabled => settings.StreamDeckControl;
    public bool StreamDeckFailed => streamDeck.Failed;
    public StreamDeckSupport StreamDeckSetup { get; }
    /// <summary>The Stage's "Live demo" caption bar. Off by default.</summary>
    public bool ShowsStageCaption => settings.StageCaptionStandard;
    /// <summary>Slots with a phone connected, so a phone only goes on the Stage when it first
    /// connects, and taking it off mid-demo sticks until it reconnects.</summary>
    private readonly HashSet<int> connectedSlotIds = new();

    private bool anySlotInUse;
    /// <summary>True while a phone is connecting, mirroring or has its screen off, or a slot is recording.</summary>
    public bool AnySlotInUse { get => anySlotInUse; private set => Set(ref anySlotInUse, value); }

    public bool ShowStats
    {
        get => settings.ShowStats;
        set
        {
            if (settings.ShowStats == value) return;
            settings.ShowStats = value;
            settings.Save();
            Changed();
        }
    }

    public bool FlashOnDisconnect
    {
        get => settings.FlashOnDisconnect;
        set
        {
            settings.FlashOnDisconnect = value;
            settings.Save();
            Changed();
        }
    }

    /// <summary>Saves a slot's config when it learns a new phone's name, and retitles windows to match.</summary>
    private void Watch(Slot slot)
    {
        slot.MaxFrameRate = settings.MaxFrameRate;
        slot.Renderer.SmoothMotion = settings.SmoothMotion;
        slot.SharpPicture = settings.SharpPicture;
        slot.AllowedDevices = AllowedDevices;
        slot.CastTrust = CastTrust;
        slot.OnPhonePaired = AddPairedPhone;
        slot.OnPairingCode = prompt => ShowPairing(prompt, slot);
        slot.ShowsBezel = slot.Config.Bezel ?? settings.BezelsForAllSlots;
        slot.OnConfigChanged = () =>
        {
            Save();
            UpdateWindowTitles();
        };
        slot.OnPhoneSeen = Remember;
        slot.OnPhoneDropped = AlertPhoneDropped;
        slot.PropertyChanged += SlotChanged;
    }

    /// <summary>Sends the standby picture to OBS when the phone leaves.</summary>
    private void SlotChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(Slot.State) or nameof(Slot.RecordingSince)) UpdateKeepAwake();
        if (sender is Slot connecting && e.PropertyName is nameof(Slot.State)) PutOnStageIfNew(connecting);
        if (sender is Slot slot && e.PropertyName is nameof(Slot.State) or nameof(Slot.HasPicture))
        {
            // After the change has settled, as the Mac app does.
            Application.Current.Dispatcher.BeginInvoke(() => SendStandbyToObs(slot));
        }
    }

    /// <summary>With Settings › Wall &amp; Stage › Stage › Phones on the Stage set to every phone, a phone that
    /// connects goes on the Stage. It can still be taken off from the Stage's control bar; that holds until the phone
    /// disconnects and connects again.</summary>
    private void PutOnStageIfNew(Slot slot)
    {
        bool connected = slot.State is SlotState.Connecting or SlotState.Live or SlotState.Paused;
        if (!connected)
        {
            connectedSlotIds.Remove(slot.Id);
            return;
        }
        if (!connectedSlotIds.Add(slot.Id)) return;
        if (settings.StagePhones == StagePhones.All && !slot.ShowsOnStage) SetShowsOnStage(slot, true);
    }

    // MARK: Allow-list and alerts

    /// <summary>The device IDs receivers are restricted to, or null when any phone may connect.</summary>
    private IReadOnlyList<string>? AllowedDevices =>
        settings.AllowListEnabled ? settings.AllowedDevices.OrderBy(id => id, StringComparer.Ordinal).ToList() : null;

    // MARK: Android pairing

    /// <summary>The window showing a pairing code, for each slot an Android phone is pairing with.</summary>
    private readonly Dictionary<int, CastPairingWindow> pairingWindows = new();

    private CastTrust CastTrust => new(settings.RequireCastPairing, settings.PairedPhones.Select(phone => phone.Key).ToHashSet(),
        settings.PairedPhones.Select(phone => phone.DeviceId).ToHashSet());

    /// <summary>Applies to Android phones that connect from now on; phones sharing now carry on.</summary>
    public void SetRequireCastPairing(bool on)
    {
        if (on == settings.RequireCastPairing) return;
        settings.RequireCastPairing = on;
        settings.Save();
        Changed(nameof(RequireCastPairing));
        ApplyCastTrust();
    }

    /// <summary>The phone has to pair again to connect encrypted (or at all, with pairing required).</summary>
    public void ForgetPairedPhone(PairedPhone phone)
    {
        settings.PairedPhones.RemoveAll(paired => paired.Key == phone.Key);
        SavePairedPhones();
    }

    /// <summary>A phone that paired again (after reinstalling Mirror Wall Cast, say) replaces its old entry.</summary>
    private void AddPairedPhone(PairedPhone phone)
    {
        settings.PairedPhones.RemoveAll(paired => paired.Key == phone.Key || paired.DeviceId == phone.DeviceId);
        settings.PairedPhones.Insert(0, phone);
        SavePairedPhones();
    }

    private void SavePairedPhones()
    {
        settings.Save();
        Changed(nameof(PairedPhones));
        ApplyCastTrust();
    }

    private void ApplyCastTrust()
    {
        var trust = CastTrust;
        foreach (var slot in Slots) slot.CastTrust = trust;
    }

    /// <summary>Shows (or with null closes) the window with the code an Android phone pairing with
    /// <paramref name="slot"/> scans or types.</summary>
    private void ShowPairing(CastPairingPrompt? prompt, Slot slot)
    {
        if (pairingWindows.Remove(slot.Id, out var open)) open.Dismiss();
        if (prompt == null) return;
        int id = slot.Id;
        CastPairingWindow? window = null;
        window = new CastPairingWindow(prompt.PhoneName, prompt.PhoneModel, slot.Name, prompt.Code, () =>
        {
            if (pairingWindows.TryGetValue(id, out var shown) && shown == window) pairingWindows.Remove(id);
            prompt.Cancel();
        });
        pairingWindows[id] = window;
        window.Show();
        window.Activate();
    }

    /// <summary>Phones turned away are remembered too (so they can be allowed), and an Android phone
    /// names its own ID, so the list is capped: past this, the oldest phones not allowed are dropped.</summary>
    public const int KnownPhonesLimit = 100;

    private void Remember(KnownPhone phone)
    {
        settings.KnownPhones.RemoveAll(known => known.DeviceId == phone.DeviceId);
        settings.KnownPhones.Insert(0, phone);
        while (settings.KnownPhones.Count > KnownPhonesLimit)
        {
            int oldest = settings.KnownPhones.FindLastIndex(known => !settings.AllowedDevices.Contains(known.DeviceId));
            if (oldest < 0) break;
            settings.KnownPhones.RemoveAt(oldest);
        }
        settings.Save();
        Changed(nameof(KnownPhones));
    }

    public void Forget(KnownPhone phone)
    {
        settings.KnownPhones.RemoveAll(known => known.DeviceId == phone.DeviceId);
        settings.Save();
        Changed(nameof(KnownPhones));
        SetAllowed(phone, false);
    }

    /// <summary>Turning the allow-list on starts with every known phone ticked, so nobody is locked
    /// out by surprise.</summary>
    public void SetAllowListEnabled(bool enabled)
    {
        if (enabled == settings.AllowListEnabled) return;
        if (enabled && settings.AllowedDevices.Count == 0) settings.AllowedDevices = settings.KnownPhones.Select(phone => phone.DeviceId).ToList();
        settings.AllowListEnabled = enabled;
        settings.Save();
        Changed(nameof(AllowListEnabled));
        Changed(nameof(AllowedDeviceIds));
        ApplyAllowList();
    }

    public void SetAllowed(KnownPhone phone, bool allowed)
    {
        bool has = settings.AllowedDevices.Contains(phone.DeviceId);
        if (has == allowed) return;
        if (allowed) settings.AllowedDevices.Add(phone.DeviceId);
        else settings.AllowedDevices.Remove(phone.DeviceId);
        settings.Save();
        Changed(nameof(AllowedDeviceIds));
        if (settings.AllowListEnabled) ApplyAllowList();
    }

    /// <summary>Receivers read the allow-list when they start, so each one restarts.</summary>
    private void ApplyAllowList()
    {
        foreach (var slot in Slots)
        {
            slot.AllowedDevices = AllowedDevices;
            Restart(slot);
        }
    }

    /// <summary>Flashes the taskbar button until Mirror Wall is clicked (Windows doesn't while
    /// it's in front).</summary>
    private void AlertPhoneDropped()
    {
        if (!settings.FlashOnDisconnect || Application.Current.MainWindow is not { } window) return;
        Native.FlashUntilFocused(new System.Windows.Interop.WindowInteropHelper(window).Handle);
    }

    // MARK: uxplay

    /// <summary>Where to look for uxplay: the one installed with Mirror Wall first (it brings its
    /// own GStreamer, so it works on any PC), then any the user picked, then MSYS2's usual place.</summary>
    public static IEnumerable<string> CandidatePaths(string? savedPath)
    {
        yield return Path.Combine(AppPaths.App, "receiver", PackagedReceiver.ExecutableName);
        if (!string.IsNullOrEmpty(savedPath)) yield return savedPath;
        yield return @"C:\msys64\ucrt64\bin\uxplay.exe";
    }

    public static string? LocateUxPlay(string? savedPath) => CandidatePaths(savedPath).FirstOrDefault(File.Exists);

    public void ChooseUxPlay()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose the uxplay program",
            Filter = "uxplay|uxplay.exe|Programs|*.exe",
        };
        if (dialog.ShowDialog() != true) return;
        settings.UxPlayPath = dialog.FileName;
        settings.Save();
        UxPlayPath = dialog.FileName;
        Changed(nameof(UxPlayPath));
        StopAll();
        StartAll();
    }

    // MARK: Slots

    public void StartAll()
    {
        if (UxPlayPath == null) return;
        foreach (var slot in Slots) slot.Start(UxPlayPath);
    }

    public void StopAll()
    {
        foreach (var slot in Slots) slot.Stop();
    }

    public bool IsAnyRecording => Slots.Any(slot => slot.RecordingSince != null);

    public void StartAllRecordings()
    {
        foreach (var slot in Slots) slot.StartRecording();
    }

    public void StopAllRecordings()
    {
        foreach (var slot in Slots) slot.StopRecording();
    }

    public bool CanAddSlot => Slots.Count < MaxSlots && UxPlayPath != null;

    public void AddSlot() => AddSlot(null);

    public Slot? AddSlot(string? name)
    {
        if (!CanAddSlot) return null;
        var used = Slots.Select(slot => slot.Id).ToHashSet();
        int id = Enumerable.Range(1, MaxSlots).First(candidate => !used.Contains(candidate));
        string tidy = name == null ? "" : SlotConfig.TidyName(name);
        var slot = new Slot(new SlotConfig(id, tidy.Length > 0 ? tidy : SlotConfig.DefaultName(id, ComputerName)), TrackRecordingFinish, Network);
        Watch(slot);
        int index = Slots.TakeWhile(existing => existing.Id < id).Count();
        Slots.Insert(index, slot);
        if (UxPlayPath != null) slot.Start(UxPlayPath);
        Save();
        UpdateWindowTitles();
        if (WantsObsFeed(slot)) SetSlotObsFeed(slot, true, WindowTitles[slot.Id]);
        Changed(nameof(CanAddSlot));
        UpdateKeepAwake();
        return slot;
    }

    public void Remove(Slot slot)
    {
        LogWindow.CloseFor(slot);
        CloseOwnWindow(slot);
        slot.SetObsFeed(false, "");
        slot.Shutdown();
        slot.PropertyChanged -= SlotChanged;
        connectedSlotIds.Remove(slot.Id);
        StandbyPictures.Discard(slot.Config.Standby);
        Slots.Remove(slot);
        settings.PopOutCustomLongSides.Remove(slot.Id);
        settings.PopOutPositions.Remove(slot.Id);
        Save();
        UpdateWindowTitles();
        Changed(nameof(CanAddSlot));
    }

    /// <summary>Changes the frame rate phones are asked for. Each receiver restarts to apply it, so
    /// phones mirroring now have to reconnect.</summary>
    public void SetMaxFrameRate(int rate)
    {
        if (rate == settings.MaxFrameRate || !SlotConfig.FrameRates.Contains(rate)) return;
        settings.MaxFrameRate = rate;
        settings.Save();
        Changed(nameof(MaxFrameRate));
        foreach (var slot in Slots)
        {
            slot.MaxFrameRate = rate;
            Restart(slot);
        }
    }

    /// <summary>Turns Smoother Motion on or off for every slot. Takes effect at once; nothing restarts.</summary>
    public void SetSmoothMotion(bool on)
    {
        if (on == settings.SmoothMotion) return;
        settings.SmoothMotion = on;
        settings.Save();
        Changed(nameof(SmoothMotion));
        foreach (var slot in Slots) slot.Renderer.SmoothMotion = on;
    }

    /// <summary>View › Sharper Picture: asks first when phones are mirroring, since the change
    /// restarts every receiver and drops them. With no phone on any slot it just switches.</summary>
    public void ConfirmSharpPicture(bool on, Window? owner)
    {
        if (on == settings.SharpPicture) return;
        var phones = Slots.Where(slot => slot.CarriesPhoneFrames).ToList();
        if (phones.Count > 0)
        {
            string names = string.Join(", ", phones.Select(slot => $"{slot.PhoneName ?? "the phone"} ({slot.Name})"));
            int last = names.LastIndexOf(", ", StringComparison.Ordinal);
            if (last >= 0) names = names[..last] + " and " + names[(last + 2)..];
            string text = $"Every slot restarts to apply this, so {names} will disconnect. "
                + "iPhones have to start Screen Mirroring again; the Android app reconnects on its own.\n\n"
                + $"Turn {(on ? "on" : "off")} Sharper Picture?";
            string title = "Sharper Picture";
            var answer = owner != null
                ? MessageBox.Show(owner, text, title, MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel)
                : MessageBox.Show(text, title, MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
            if (answer != MessageBoxResult.OK) return;
        }
        SetSharpPicture(on);
    }

    /// <summary>Turns the sharper picture on or off. Each receiver restarts to apply it, so phones
    /// mirroring now have to reconnect.</summary>
    public void SetSharpPicture(bool on)
    {
        if (on == settings.SharpPicture) return;
        settings.SharpPicture = on;
        settings.Save();
        Changed(nameof(SharpPicture));
        foreach (var slot in Slots)
        {
            slot.SharpPicture = on;
            Restart(slot);
        }
    }

    public void Restart(Slot slot)
    {
        if (UxPlayPath != null) slot.Restart(UxPlayPath);
    }

    public void Rename(Slot slot, string name)
    {
        string tidy = SlotConfig.TidyName(name);
        if (tidy.Length == 0 || tidy == slot.Name) return;
        slot.Rename(tidy, UxPlayPath);
        Save();
        UpdateWindowTitles();
    }

    public void ResetName(Slot slot) => Rename(slot, SlotConfig.DefaultName(slot.Id, ComputerName));

    // MARK: Standby pictures and screenshots

    public void SetStandby(Slot slot, StandbyPicture? standby)
    {
        var old = slot.Config.Standby;
        if (standby == old) return;
        slot.SetStandby(standby);
        StandbyPictures.Discard(old);
        Save();
        SendStandbyToObs(slot);
    }

    public void ChooseStandbyImage(Slot slot)
    {
        if (StandbyPictures.Choose($"slot-{slot.Id}") is { } picture) SetStandby(slot, picture);
    }

    /// <summary>What <paramref name="slot"/> shows while no phone is mirroring: its own choice, or the one for all slots.</summary>
    public StandbyPicture StandbyFor(Slot slot) => slot.Config.Standby ?? settings.DefaultStandby;

    public void SetDefaultStandby(StandbyPicture standby)
    {
        var old = settings.DefaultStandby;
        if (standby == old) return;
        settings.DefaultStandby = standby;
        settings.Save();
        StandbyPictures.Discard(old);
        Changed(nameof(DefaultStandby));
        foreach (var slot in Slots) SendStandbyToObs(slot);
    }

    public void ChooseDefaultStandbyImage()
    {
        if (StandbyPictures.Choose("all-slots") is { } picture) SetDefaultStandby(picture);
    }

    public void ScreenshotAll()
    {
        foreach (var slot in Slots) slot.TakeScreenshot();
    }

    // MARK: Own windows

    public bool IsPoppedOut(Slot slot) => popOutWindows.ContainsKey(slot.Id);

    public void SetPopOutSize(PopOutSize size)
    {
        if (size == settings.PopOutSize) return;
        settings.PopOutSize = size;
        settings.Save();
        Changed(nameof(PopOutSize));
        foreach (var window in popOutWindows.Values) window.Fit();
    }

    public void SetPopOutSizeLocked(bool locked)
    {
        if (locked == settings.PopOutSizeLocked) return;
        settings.PopOutSizeLocked = locked;
        settings.Save();
        Changed(nameof(PopOutSizeLocked));
        foreach (var window in popOutWindows.Values) window.UpdateResizable();
    }

    /// <summary>Each slot's own Custom size: its window's longer side.</summary>
    public double? CustomLongSide(Slot slot) => settings.PopOutCustomLongSides.TryGetValue(slot.Id, out double side) ? side : null;

    public void SetCustomLongSide(Slot slot, double side)
    {
        settings.PopOutCustomLongSides[slot.Id] = side;
        settings.Save();
    }

    public double[]? PopOutPosition(Slot slot) => settings.PopOutPositions.TryGetValue(slot.Id, out var place) ? place : null;

    /// <summary>Remembers where a slot's window is; saved to disk once <paramref name="save"/> (after a move ends).</summary>
    public void SetPopOutPosition(Slot slot, double left, double top, bool save)
    {
        settings.PopOutPositions[slot.Id] = new[] { left, top };
        if (save && !terminating) settings.Save();
    }

    public void OpenOwnWindow(Slot slot)
    {
        if (popOutWindows.TryGetValue(slot.Id, out var existing))
        {
            existing.BringForward();
            return;
        }
        string title = WindowTitles.GetValueOrDefault(slot.Id, $"MacMirror-{slot.Name}");
        var window = new PopOutWindow(slot, this, title);
        int id = slot.Id;
        window.Closed += (_, _) => OwnWindowClosed(id);
        popOutWindows[id] = window;
        window.Show();
        SavePoppedOut();
        Changed(nameof(IsPoppedOut));
    }

    public void OpenOwnWindow(int id)
    {
        if (Slots.FirstOrDefault(slot => slot.Id == id) is { } slot) OpenOwnWindow(slot);
    }

    // MARK: Stage

    public bool StageIsOpen => stageWindow != null;

    public void ShowStage()
    {
        if (stageWindow == null)
        {
            stageWindow = new StageWindow(this);
            stageWindow.Closed += (_, _) =>
            {
                stageWindow = null;
                streamDeck.Update();
                // Opened to the Stage with no notification area icon: closing the Stage mustn't
                // leave Mirror Wall running with nothing on screen to get back to it from.
                if (!ShowsTrayIcon && !App.Current.Quitting && Application.Current.MainWindow is { IsVisible: false })
                {
                    MainWindow.ShowMain();
                }
            };
            stageWindow.Show();
            streamDeck.Update();
        }
        if (stageWindow.WindowState == WindowState.Minimized) stageWindow.WindowState = WindowState.Normal;
        stageWindow.Activate();
    }

    public void ShowStageForStreamDeck()
    {
        if (stageWindow == null) ShowStage();
        else stageWindow.RestoreWithoutActivating();
    }

    public void ToggleStageStandby() => SetStageStandby(!Stage.Model.IsOnStandby);

    public void SetStageStandby(bool on)
    {
        Stage.Model.SetStandby(on);
        if (on) ShowStageForStreamDeck();
    }

    public void SetPresenterView(bool on)
    {
        Stage.SetControlsPoppedOut(on);
        if (on && stageWindow == null) ShowStage();
    }

    public void SetShowsOnStage(Slot slot, bool on)
    {
        slot.SetShowsOnStage(on);
        Save();
    }

    public void CloseOwnWindow(Slot slot)
    {
        if (popOutWindows.TryGetValue(slot.Id, out var window)) window.Close();
    }

    /// <summary>Reopens the windows that were open when the app last quit, if that's turned on.</summary>
    public void RestoreOwnWindows()
    {
        if (!settings.ReopenOwnWindows) return;
        var ids = settings.PoppedOut.ToHashSet();
        foreach (var slot in Slots.Where(slot => ids.Contains(slot.Id)).ToList()) OpenOwnWindow(slot);
    }

    /// <summary>Called as the wall closes, before Windows closes the slots' own windows, so they
    /// are still reopened next launch.</summary>
    public void BeginExit()
    {
        terminating = true;
        StreamDeckSetup.Stop();
        streamDeck.Stop();
        settings.Save();
    }

    public void PrepareForExit()
    {
        BeginExit();
        Network.Dispose();
        foreach (var slot in Slots) slot.AskReceiverToQuit();
        // Cameras (and their lights) and window captures stop.
        Stage.Suspend();
        WindowFeeds.StopAll();
        // Also covers updater quit and receivers from slots no longer in the list.
        foreach (var slot in Slots) slot.Shutdown();
        ReceiverProcess.Stops.WaitForAll();
        DnsServiceAdvertiser.WaitForWithdrawals(TimeSpan.FromSeconds(1.5));
        try
        {
            // Longer than any one recorder needs to close its file.
            Task.WaitAll(recordingFinishes.ToArray(), TimeSpan.FromSeconds(16));
        }
        catch (AggregateException error)
        {
            System.Diagnostics.Trace.TraceError($"Recording: {error.Flatten()}");
        }
    }

    private void TrackRecordingFinish(Task finish)
    {
        recordingFinishes.RemoveAll(task => task.IsCompletedSuccessfully);
        recordingFinishes.Add(finish);
    }

    private Dictionary<int, string> WindowTitles => SlotConfig.WindowTitles(Slots.Select(slot => slot.Config));

    /// <summary>Keeps the slots' own windows and OBS feeds named after their phones. A feed goes by
    /// the same name as the window, so an OBS scene can switch between the two without renaming.</summary>
    private void UpdateWindowTitles()
    {
        var titles = WindowTitles;
        foreach (var (id, window) in popOutWindows)
        {
            if (titles.TryGetValue(id, out var title) && window.Title != title) window.Title = title;
        }
        foreach (var slot in Slots.Where(slot => slot.SendsToObs))
        {
            if (titles.TryGetValue(slot.Id, out var title) && slot.ObsFeedName != title)
            {
                SetSlotObsFeed(slot, true, title);
            }
        }
    }

    /// <summary>Whether a slot should send to OBS: its own choice, or the setting for all slots.</summary>
    private bool WantsObsFeed(Slot slot) => slot.Config.ObsFeed ?? settings.ObsFeedForAllSlots;

    /// <summary>Turns a slot's OBS feed (Spout) on or off. Remembered per slot, as a choice of its
    /// own only when it differs from the setting for all slots.</summary>
    public void SetObsFeed(Slot slot, bool on, Window owner)
    {
        if (!Slots.Contains(slot)) return;
        slot.RememberObsFeed(on != settings.ObsFeedForAllSlots ? (bool?)on : null);
        Save();
        SetSlotObsFeed(slot, on, WindowTitles[slot.Id], on ? ObsFeedNotice(owner) : null);
    }

    /// <summary>Turns every slot's OBS feed on or off, including slots added later. A slot's own
    /// menu can still change it afterwards.</summary>
    public void SetObsFeedForAllSlots(bool on, Window owner)
    {
        if (on == settings.ObsFeedForAllSlots) return;
        settings.ObsFeedForAllSlots = on;
        var titles = WindowTitles;
        var started = on ? ObsFeedNotice(owner) : null;
        foreach (var slot in Slots)
        {
            slot.RememberObsFeed(null);
            SetSlotObsFeed(slot, on, titles[slot.Id], started);
        }
        Save();
        Changed(nameof(ObsFeedForAllSlots));
    }

    private void SetSlotObsFeed(Slot slot, bool on, string title, Action<string?>? started = null)
    {
        slot.SetObsFeed(on, title, started);
        SendStandbyToObs(slot);
    }

    /// <summary>One warning and one plugin check per request, even when starting several slots.</summary>
    private static Action<string?> ObsFeedNotice(Window owner)
    {
        bool warned = false, checkedPlugin = false;
        return error =>
        {
            if (error == null)
            {
                if (checkedPlugin) return;
                checkedPlugin = true;
                ObsSpoutPlugin.CheckWhenFeedTurnedOn(owner);
                return;
            }
            if (warned) return;
            warned = true;
            const string title = "Send to OBS (Spout)";
            string text = $"Mirror Wall couldn't start a Spout feed.\n\n{error}";
            if (owner.IsVisible) MessageBox.Show(owner, text, title, MessageBoxButton.OK, MessageBoxImage.Warning);
            else MessageBox.Show(text, title, MessageBoxButton.OK, MessageBoxImage.Warning);
        };
    }

    public void SetReopensOwnWindows(bool on)
    {
        if (on == settings.ReopenOwnWindows) return;
        settings.ReopenOwnWindows = on;
        settings.Save();
        Changed(nameof(ReopensOwnWindows));
    }

    // MARK: Phone bezels

    /// <summary>Turns a slot's phone frame on or off. Remembered per slot, unless it matches the
    /// setting for all slots.</summary>
    public void SetBezel(Slot slot, bool on)
    {
        slot.RememberBezel(on == settings.BezelsForAllSlots ? null : on);
        slot.ShowsBezel = on;
        Save();
    }

    /// <summary>Turns every slot's phone frame on or off, including slots added later. A slot's own
    /// menu can still change it afterwards.</summary>
    public void SetBezelsForAllSlots(bool on)
    {
        if (on == settings.BezelsForAllSlots) return;
        settings.BezelsForAllSlots = on;
        foreach (var slot in Slots)
        {
            slot.RememberBezel(null);
            slot.ShowsBezel = on;
        }
        Save();
        Changed(nameof(BezelsForAllSlots));
    }

    /// <summary>Puts the phone frame around a slot's OBS feed, or takes it off. Remembered per slot.</summary>
    public void SetFramesObsFeed(Slot slot, bool on)
    {
        slot.SetFramesObsFeed(on);
        Save();
        SendStandbyToObs(slot);
    }

    // MARK: Keeping the PC awake, and the tray icon

    public void SetKeepsAwake(bool on)
    {
        if (on == settings.KeepAwake) return;
        settings.KeepAwake = on;
        settings.Save();
        Changed(nameof(KeepsAwake));
        UpdateKeepAwake();
    }

    /// <summary>Stops the PC (and its screen) going to sleep on its own while a slot is in use, and
    /// lets it again once none is. Choosing Sleep or closing a laptop's lid still works.</summary>
    private void UpdateKeepAwake()
    {
        AnySlotInUse = Slots.Any(slot => slot.RecordingSince != null || slot.State is SlotState.Connecting or SlotState.Live or SlotState.Paused);
        Native.KeepAwake(settings.KeepAwake && AnySlotInUse);
    }

    /// <summary>Turns phone-name lookups on or off. Choosing also answers the one-time question about them.</summary>
    public void SetLooksUpPhoneModels(bool on)
    {
        if (on == settings.LookUpPhoneModels && settings.AskedAboutPhoneModelLookup) return;
        settings.LookUpPhoneModels = on;
        settings.AskedAboutPhoneModelLookup = true;
        settings.Save();
        Changed(nameof(LooksUpPhoneModels));
    }

    public void SetShowsTrayIcon(bool on)
    {
        if (on == settings.TrayIcon) return;
        settings.TrayIcon = on;
        settings.Save();
        Changed(nameof(ShowsTrayIcon));
    }

    public void SetShowsAndroidQr(bool on)
    {
        if (on == settings.ShowAndroidQr) return;
        settings.ShowAndroidQr = on;
        settings.Save();
        Changed(nameof(ShowsAndroidQr));
    }

    public void SetEmptySlotsInWall(bool on)
    {
        if (on == settings.EmptySlotsInWall) return;
        settings.EmptySlotsInWall = on;
        settings.Save();
        Changed(nameof(EmptySlotsInWall));
    }

    public void SetOpensToStage(bool on)
    {
        if (on == settings.OpenToStage) return;
        settings.OpenToStage = on;
        settings.Save();
        Changed(nameof(OpensToStage));
    }

    public void SetStagePhones(StagePhones choice)
    {
        if (choice == settings.StagePhones) return;
        settings.StagePhones = choice;
        settings.Save();
        Changed(nameof(StagePhones));
    }

    public void StartStreamDeck()
    {
        if (StreamDeckEnabled && !terminating) streamDeck.Start();
    }

    public void SetStreamDeckEnabled(bool on)
    {
        if (on == StreamDeckEnabled) return;
        settings.StreamDeckControl = on;
        settings.Save();
        if (on) StartStreamDeck();
        else streamDeck.Stop();
        Changed(nameof(StreamDeckEnabled));
    }

    public void SetShowsStageCaption(bool on)
    {
        settings.StageCaptionStandard = on;
        settings.Save();
        Changed(nameof(ShowsStageCaption));
    }

    /// <summary>
    /// While no phone is mirroring, sends the slot's standby picture down its OBS feed, drawn as its
    /// own window draws it and at the size of the phone's last picture (an iPhone-shaped 1179×2556
    /// before any phone has connected). Live pictures replace it when a phone returns.
    /// </summary>
    public void SendStandbyToObs(Slot slot)
    {
        if (!slot.SendsToObs || slot.ShowsPicture) return;
        var size = slot.LastPictureSize ?? new Size(1179, 2556);
        int width = (int)size.Width, height = (int)size.Height;
        // Laid out at a third of the size and drawn 3× (288 dpi), so the waiting message is about as
        // big relative to the picture as in the slot's own window.
        var content = new System.Windows.Controls.Grid { Width = width / 3.0, Height = height / 3.0, Background = Brushes.Black };
        content.Children.Add(StandbyView.Make(StandbyFor(slot), slot));
        content.Measure(new Size(content.Width, content.Height));
        content.Arrange(new Rect(0, 0, content.Width, content.Height));
        content.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 288, 288, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var picture = new Picture(width, height, null);
        bitmap.CopyPixels(picture.Pixels, picture.Stride, 0);
        slot.SendToObs(picture);
        picture.Release();
    }

    private void OwnWindowClosed(int id)
    {
        popOutWindows.Remove(id);
        if (!terminating) SavePoppedOut();
        Changed(nameof(IsPoppedOut));
    }

    private void SavePoppedOut()
    {
        settings.PoppedOut = popOutWindows.Keys.OrderBy(id => id).ToList();
        settings.Save();
    }

    private void Save()
    {
        settings.Slots = Slots.Select(slot => slot.Config).ToList();
        settings.Save();
    }
}
