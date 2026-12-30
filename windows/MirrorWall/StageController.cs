using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Devices.Enumeration;
using Windows.Graphics.Capture;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>
/// What's on the Stage and what's behind each picture: the model (StageModel, which holds the items,
/// layouts and scenes and has the rules) plus the app's side of it: the slots the phones come from,
/// the windows and cameras being captured while the Stage is open, the scenes' names and backgrounds,
/// and saving it all. The Stage window (StageWindow.cs) draws what this says. The Mac app's
/// StageController.swift.
/// </summary>
internal sealed class StageController : IStageHost
{
    private readonly SlotStore store;
    private readonly Settings settings = Settings.Current;
    private readonly Dispatcher dispatcher = Application.Current.Dispatcher;
    private readonly Dictionary<string, StageWindowSource> windowSources = new();
    private readonly Dictionary<string, StageCameraSource> cameraSources = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What each window on the Stage was (program and title), by its key, so it can be found again
    /// after a launch. Kept as long as a scene or the Stage has an item with that key.</summary>
    private readonly Dictionary<string, RememberedWindow> windowMemory;
    private DispatcherTimer? searchTimer;
    private DispatcherTimer? memorySaveTimer;
    private readonly HashSet<Slot> watchedSlots = new();
    private readonly Dictionary<string, BitmapImage> backgroundImages = new();
    private DeviceWatcher? cameraWatcher;
    private CancellationTokenSource? presenterWatch;
    private StagePresenterSources.Snapshot presenterSources = new([], []);
    private bool syncPending;
    private bool importingScenes;
    /// <summary>Whether the Stage window is open, which is when cameras and window captures run.</summary>
    private bool isVisible;

    public StageController(SlotStore store)
    {
        this.store = store;
        var arrangement = settings.StageArrangement ?? new StageArrangement { Automatic = settings.StageLayout };
        Model = new StageModel(arrangement, settings.StageScenes, settings.StageCurrentScene, settings.StageDefaultBackground,
            settings.StageCameraNames, settings.StageOnStandby, settings.StageStandbyPicture);
        windowMemory = settings.StageWindows != null ? new Dictionary<string, RememberedWindow>(settings.StageWindows) : new();
    }

    public StageModel Model { get; }

    /// <summary>The cameras this PC has, for the Add menu.</summary>
    public IReadOnlyList<CameraDevice> Cameras { get; private set; } = [];

    /// <summary>Anything the Stage window should draw again for: the model changed, a slot changed, a
    /// source got its first picture or stopped, a camera came or went.</summary>
    public event Action? Changed;

    /// <summary>Only where pictures are changed (while one is being dragged).</summary>
    public event Action? FramesChanged;

    /// <summary>Starts following the slots, which decide which phones are on the Stage. Call once the
    /// store has its slots.</summary>
    public void Attach()
    {
        Model.StateChanged += Persist;
        Model.Changed += () =>
        {
            ReconcileSources();
            Changed?.Invoke();
        };
        Model.FramesChanged += () => FramesChanged?.Invoke();
        store.Slots.CollectionChanged += (_, _) =>
        {
            WatchSlots();
            ScheduleSync();
        };
        WatchSlots();
        Model.Attach(this);
        ReconcileSources();
    }

    // MARK: Phones

    private void WatchSlots()
    {
        foreach (var slot in watchedSlots.Where(slot => !store.Slots.Contains(slot)).ToList())
        {
            slot.PropertyChanged -= SlotChanged;
            slot.Renderer.PropertyChanged -= SlotPictureChanged;
            watchedSlots.Remove(slot);
        }
        foreach (var slot in store.Slots.Where(slot => watchedSlots.Add(slot)).ToList())
        {
            slot.PropertyChanged += SlotChanged;
            slot.Renderer.PropertyChanged += SlotPictureChanged;
        }
    }

    private void SlotChanged(object? sender, PropertyChangedEventArgs e) => ScheduleSync();

    private void SlotPictureChanged(object? sender, PropertyChangedEventArgs e) => Changed?.Invoke();

    /// <summary>After the change has settled, as the Mac app does: a slot's change often comes in a run.</summary>
    private void ScheduleSync()
    {
        if (syncPending) return;
        syncPending = true;
        dispatcher.BeginInvoke(() =>
        {
            syncPending = false;
            Model.Sync();
            Changed?.Invoke();
        });
    }

    private Slot? SlotFor(string key) => store.Slots.FirstOrDefault(slot => slot.Id.ToString() == key);

    public Slot? SlotFor(StageItem item) => item.Kind == StageSourceKind.Phone ? SlotFor(item.Key) : null;

    IReadOnlyList<StagePhoneInfo> IStageHost.Phones =>
        store.Slots.Select(slot => new StagePhoneInfo(slot.Id.ToString(), slot.Name, slot.ShowsOnStage)).ToList();

    void IStageHost.SetPhoneOnStage(string key, bool on)
    {
        if (SlotFor(key) is { } slot && slot.ShowsOnStage != on) store.SetShowsOnStage(slot, on);
    }

    /// <summary>A phone's picture: its shape, or a portrait iPhone's until the first picture arrives.</summary>
    public static Size PictureShape(Slot slot) =>
        slot.VideoSize is { Width: > 0, Height: > 0 } size ? size : (slot.LastPictureSize ?? new Size(9, 19.5));

    StagePictureSize? IStageHost.PictureOf(StageItem item)
    {
        switch (item.Kind)
        {
            case StageSourceKind.Phone:
                if (SlotFor(item.Key) is not { ShowsPicture: true } slot) return null;
                var shape = PictureShape(slot);
                var (width, height) = Stage.PhoneSize(slot.Config.LastPhoneModel, shape.Width, shape.Height, slot.ShowsBezel);
                return new StagePictureSize(width, height);
            case StageSourceKind.Window:
                return windowSources.TryGetValue(item.Key, out var window) && window.State != StageSourceState.Stopped ? SizeOf(window) : null;
            default:
                return cameraSources.TryGetValue(item.Key, out var camera) && camera.State == StageSourceState.Live ? SizeOf(camera) : null;
        }
    }

    private static StagePictureSize? SizeOf(StagePictureSource source) =>
        source.PixelSize.Width > 0 && source.PixelSize.Height > 0 ? new StagePictureSize(source.PixelSize.Width, source.PixelSize.Height) : null;

    // MARK: What each item shows

    public StageWindowSource? WindowSource(StageItem item) => windowSources.GetValueOrDefault(item.Key);

    public StageCameraSource? CameraSource(StageItem item) => cameraSources.GetValueOrDefault(item.Key);

    // MARK: Adding and removing

    /// <summary>Opens Mirror Wall's window list; the chosen window goes on the Stage.</summary>
    public void AddWindow(Window owner) => PickWindow(owner, null);

    /// <summary>Picks the window again for an item: one that wasn't found at launch, was closed, or is the
    /// wrong one.</summary>
    public void ChooseWindow(StageItem item, Window owner) => PickWindow(owner, item.Id);

    private async void PickWindow(Window owner, Guid? replacing)
    {
        try { await PickWindowAsync(owner, replacing); }
        catch (Exception error) { Debug.WriteLine($"Stage window picker: {error.Message}"); }
    }

    private async Task PickWindowAsync(Window owner, Guid? replacing)
    {
        if (replacing == null && (Model.IsLocked || Model.IsOnStandby)) return;
        var sceneId = Model.CurrentSceneId;
        var picked = await WindowPicker.PickAsync(owner);
        if (picked == null) return;
        var items = Model.Arrangement.Items;
        if (replacing is { } target)
        {
            // A replacement belongs to the scene it was asked for in (copies share item IDs); a new window
            // goes on whatever the Stage shows by now.
            if (sceneId != Model.CurrentSceneId || !items.Any(item => item.Id == target && item.Kind == StageSourceKind.Window)) return;
        }
        else if (Model.IsLocked || Model.IsOnStandby) return;

        var here = items.Where(item => item.Kind == StageSourceKind.Window && item.Id != replacing).Select(item => item.Key).ToHashSet();
        var elsewhere = Model.Scenes.Where(scene => scene.Id != Model.CurrentSceneId || scene.IsLocked)
            .SelectMany(scene => scene.Arrangement.Items).Where(item => item.Kind == StageSourceKind.Window).Select(item => item.Key).ToHashSet();
        var pickedWindow = picked.Window;
        bool filling = items.Any(item => item.Id == replacing && ScenePreset.IsUnassigned(item.Key));
        string key = ChooseWindowKey(pickedWindow, here, elsewhere, reuseCapture: filling);

        // Remembered first: the model saving what's on the Stage forgets what no item names.
        windowMemory[key] = pickedWindow.ToRemembered();
        if (!filling || !HasWindowCapture(key, pickedWindow))
            AttachWindow(key, new StageWindowSource(picked.Item, key, pickedWindow));
        if (replacing is { } id)
            Model.ChangeSource(id, key, key);
        else
            Model.AddItem(StageSourceKind.Window, key, key);
    }

    private static bool SameWindow(StageWindowSource source, OpenWindow window) =>
        source.Handle != IntPtr.Zero && source.Handle == window.Handle && source.IsScreen == window.IsScreen;

    private bool HasWindowCapture(string key, OpenWindow window) =>
        windowSources.TryGetValue(key, out var source) && SameWindow(source, window) && source.WindowExists;

    private string ChooseWindowKey(OpenWindow pickedWindow, IReadOnlySet<string> here, IReadOnlySet<string> elsewhere,
        IReadOnlyList<WindowCandidate>? open = null, bool reuseCapture = false)
    {
        if (reuseCapture)
        {
            foreach (var (savedKey, source) in windowSources)
            {
                if (!here.Contains(savedKey) && SameWindow(source, pickedWindow) && source.WindowExists) return savedKey;
            }
        }
        var candidate = pickedWindow.ToCandidate();
        bool needsCatalog = false;
        bool Holds(string key)
        {
            if (windowSources.TryGetValue(key, out var source) && source.WindowExists)
                return SameWindow(source, pickedWindow);
            if (!windowMemory.TryGetValue(key, out var memory) || !WindowMatcher.IsStrongMatch(memory, candidate)) return false;
            if (open == null)
            {
                needsCatalog = true;
                return false;
            }
            return WindowMatcher.IsOnlyStrongMatch(memory, candidate, open);
        }

        string name = WindowFeedName.Make(null, pickedWindow.DisplayName);
        string key = WindowFeedName.Choose(name, here, elsewhere, Holds);
        if (needsCatalog && !elsewhere.Contains(key))
        {
            try
            {
                open = (pickedWindow.IsScreen ? WindowCatalog.Screens() : WindowCatalog.Windows())
                    .Select(window => window.ToCandidate()).ToList();
                key = WindowFeedName.Choose(name, here, elsewhere, Holds);
            }
            catch (Exception error)
            {
                Debug.WriteLine($"Stage window search: {error.Message}");
            }
        }

        return key;
    }

    /// <summary>Takes a window's capture into use for an item, replacing any it had.</summary>
    private void AttachWindow(string key, StageWindowSource source)
    {
        if (windowSources.Remove(key, out var existing)) existing.Stop();
        windowSources[key] = source;
        source.PropertyChanged += (_, _) => Changed?.Invoke();
        source.TitleChanged += title => RememberTitle(key, title);
        source.WindowClosed += () => OnWindowClosed(key, source);
    }

    /// <summary>The window's title changed: remembered, saved a few seconds later.</summary>
    private void RememberTitle(string key, string title)
    {
        if (!windowMemory.TryGetValue(key, out var memory)) return;
        windowMemory[key] = memory.WithTitle(title);
        if (memorySaveTimer != null) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) => SaveWindowMemory();
        memorySaveTimer = timer;
        timer.Start();
    }

    private void SaveWindowMemory()
    {
        memorySaveTimer?.Stop();
        memorySaveTimer = null;
        settings.StageWindows = new Dictionary<string, RememberedWindow>(windowMemory);
        settings.Save();
    }

    /// <summary>A window on the Stage went away (closed, or its program quit). If it's remembered, it's
    /// looked for again, and comes back when it opens.</summary>
    private void OnWindowClosed(string key, StageWindowSource source)
    {
        if (!windowSources.TryGetValue(key, out var current) || current != source || !windowMemory.ContainsKey(key)) return;
        windowSources.Remove(key);
        source.Stop();
        ReconcileSources();
        Changed?.Invoke();
    }

    /// <summary>What a window on the Stage was, when it's remembered, for saying what's being looked for.</summary>
    public RememberedWindow? RememberedFor(StageItem item) => windowMemory.GetValueOrDefault(item.Key);

    /// <summary>Puts a camera on the Stage.</summary>
    public void AddCamera(CameraDevice device) => Model.AddItem(StageSourceKind.Camera, device.Id, device.Name);

    public void ChooseCamera(CameraDevice device, StageItem item) => Model.ChangeSource(item.Id, device.Id, device.Name);

    public string CameraDisplayName(CameraDevice device) => Model.CameraNames.GetValueOrDefault(device.Id) ?? device.Name;

    /// <summary>Takes an item off the Stage. A phone's slot stays; it's just off the Stage.</summary>
    public void Remove(StageItem item) => Model.Remove(item.Id);

    // MARK: Sources

    /// <summary>Makes the running sources match the items: a camera for each camera item, and while the
    /// Stage is open, every window and camera in use running, the rest stopped.</summary>
    private void ReconcileSources()
    {
        // A hidden camera is let go, so its light goes off.
        var cameraKeys = Model.Arrangement.Items.Where(item => item.Kind == StageSourceKind.Camera && !item.IsHidden)
            .Select(item => item.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string key in cameraKeys.Where(key => !cameraSources.ContainsKey(key)))
        {
            string label = Model.Arrangement.Items.First(item => item.Kind == StageSourceKind.Camera && string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase)).Label;
            var source = new StageCameraSource(key, label);
            source.PropertyChanged += (_, _) => Changed?.Invoke();
            cameraSources[key] = source;
        }
        foreach (string key in cameraSources.Keys.Where(key => !cameraKeys.Contains(key)).ToList())
        {
            cameraSources[key].Stop();
            cameraSources.Remove(key);
        }
        foreach (var source in cameraSources.Values)
        {
            if (isVisible && !source.IsWanted) source.Start();
            else if (!isVisible && source.IsWanted) source.Stop();
        }

        var windowKeys = Model.Arrangement.Items.Where(item => item.Kind == StageSourceKind.Window && !item.IsHidden).Select(item => item.Key).ToHashSet();
        foreach (var (key, source) in windowSources.ToList())
        {
            if (isVisible && windowKeys.Contains(key))
            {
                if (source.IsRunning) continue;
                // A retained capture may have lost its window while another scene was showing.
                if (windowMemory.ContainsKey(key) && !source.WindowExists)
                    windowSources.Remove(key);
                else if (source.State != StageSourceState.Stopped)
                    source.Start();
            }
            else if (source.IsRunning)
            {
                source.Stop();
            }
        }
        EnsureSearch();
    }

    // MARK: Finding remembered windows

    /// <summary>Windows on the Stage with nothing to capture yet: remembered, shown, and not found.</summary>
    private List<string> WindowsToFind() =>
        Model.Arrangement.Items
            .Where(item => item.Kind == StageSourceKind.Window && !item.IsHidden && !windowSources.ContainsKey(item.Key) && windowMemory.ContainsKey(item.Key))
            .Select(item => item.Key)
            .Distinct()
            .ToList();

    /// <summary>While the Stage is open and a remembered window hasn't been found, looks for it: now, and
    /// every couple of seconds (its program may start after Mirror Wall does).</summary>
    private void EnsureSearch()
    {
        bool needed = isVisible && WindowsToFind().Count > 0;
        if (needed && searchTimer == null)
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += (_, _) => SearchForWindows();
            searchTimer = timer;
            timer.Start();
            dispatcher.BeginInvoke(SearchForWindows);
        }
        else if (!needed && searchTimer != null)
        {
            searchTimer.Stop();
            searchTimer = null;
        }
    }

    /// <summary>Looks at the windows that are open for each remembered window that's missing. Each open window
    /// goes to the one it fits best.</summary>
    private void SearchForWindows()
    {
        if (!isVisible) return;
        var pending = WindowsToFind();
        if (pending.Count == 0)
        {
            EnsureSearch();
            return;
        }
        List<OpenWindow> free;
        try
        {
            var taken = windowSources.Values.Select(source => (source.Handle, source.IsScreen)).ToHashSet();
            free = WindowCatalog.Windows().Concat(WindowCatalog.Screens()).Where(window => !taken.Contains((window.Handle, window.IsScreen))).ToList();
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Stage window search: {error.Message}");
            return;
        }
        bool found = false;
        var byId = free.ToDictionary(window => window.ToCandidate().Id);
        foreach (var (key, candidate) in WindowMatcher.Matches(pending, windowMemory, free.Select(window => window.ToCandidate())).ToList())
        {
            var window = byId[candidate.Id];
            var item = WindowCatalog.CreateItem(window);
            if (item == null) continue;
            WindowFeedLog.Write($"stage: found \"{key}\" again as \"{window.Title}\" ({window.Program})");
            windowMemory[key] = windowMemory[key].WithTitle(window.Title);
            AttachWindow(key, new StageWindowSource(item, key, window));
            found = true;
        }
        if (!found) return;
        SaveWindowMemory();
        ReconcileSources();
        Changed?.Invoke();
    }

    /// <summary>The Stage window opened: cameras and windows start.</summary>
    public void Resume()
    {
        isVisible = true;
        StartWatchingCameras();
        ReconcileSources();
        _ = RefreshCamerasAsync();
    }

    /// <summary>The Stage window closed: cameras (and their lights) and window captures stop, and start
    /// again when it opens. A chosen window stays chosen.</summary>
    public void Suspend()
    {
        isVisible = false;
        SetPresenterVisible(false);
        if (memorySaveTimer != null) SaveWindowMemory();
        StopWatchingCameras();
        Model.Suspend();
        ReconcileSources();
    }

    private void StartWatchingCameras()
    {
        if (cameraWatcher != null) return;
        try
        {
            var watcher = DeviceInformation.CreateWatcher(DeviceClass.VideoCapture);
            watcher.Added += (_, _) => dispatcher.BeginInvoke(() => _ = RefreshCamerasAsync(notify: true));
            watcher.Removed += (_, _) => dispatcher.BeginInvoke(() => _ = RefreshCamerasAsync(notify: true));
            watcher.Start();
            cameraWatcher = watcher;
        }
        catch (Exception)
        {
            // Without a watcher, the list is refreshed whenever the Stage opens.
        }
    }

    private void StopWatchingCameras()
    {
        var watcher = cameraWatcher;
        cameraWatcher = null;
        if (watcher == null) return;
        try
        {
            if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) watcher.Stop();
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Looks at the cameras again. The watcher reports each camera as it's found at the start, so
    /// the first few calls have nothing new to say.</summary>
    private async Task RefreshCamerasAsync(bool notify = false)
    {
        var found = await StageCameraSource.DevicesAsync();
        bool same = found.Count == Cameras.Count && found.Zip(Cameras).All(pair => pair.First == pair.Second);
        Cameras = found;
        if (same && !notify) return;
        foreach (var source in cameraSources.Values) source.DevicesChanged();
        Changed?.Invoke();
    }

    // MARK: Control bar

    public bool ControlsPoppedOut => settings.StageControlsPoppedOut;

    /// <summary>Moves the control bar into a floating window of its own, or back onto the Stage.</summary>
    public void SetControlsPoppedOut(bool poppedOut)
    {
        if (settings.StageControlsPoppedOut == poppedOut) return;
        settings.StageControlsPoppedOut = poppedOut;
        settings.Save();
        Changed?.Invoke();
    }

    public void SetPresenterVisible(bool visible)
    {
        if (visible == (presenterWatch != null)) return;
        if (visible)
        {
            presenterWatch = new CancellationTokenSource();
            _ = WatchPresenterSources(presenterWatch.Token);
        }
        else
        {
            presenterWatch!.Cancel();
            presenterWatch.Dispose();
            presenterWatch = null;
            presenterSources = new([], []);
        }
    }

    private async Task WatchPresenterSources(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            var scenes = Model.Scenes.ToDictionary(scene => scene.Id, scene =>
                (scene.Id == Model.CurrentSceneId ? Model.Arrangement : scene.Arrangement).Items
                    .Where(item => item.Kind == StageSourceKind.Window && !item.IsHidden).Select(item => item.Key).ToArray());
            var lookup = new StagePresenterSources(scenes,
                windowSources.ToDictionary(pair => pair.Key, pair => (pair.Value.Handle, pair.Value.IsScreen)),
                new Dictionary<string, RememberedWindow>(windowMemory), Cameras);
            try
            {
                var sources = await Task.Run(lookup.Read, stop);
                if (stop.IsCancellationRequested) return;
                if (!sources.SameAs(presenterSources))
                {
                    presenterSources = sources;
                    Changed?.Invoke();
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception error) { Debug.WriteLine($"Presenter View lookup: {error.Message}"); }

            try { await Task.Delay(TimeSpan.FromSeconds(2), stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
        }
    }

    public StageReadiness Readiness(SavedStageLayout scene) =>
        StageReadiness.Summarize(scene, Model.CurrentSceneId, Model.Arrangement, item =>
        {
            switch (item.Kind)
            {
                case StageSourceKind.Phone:
                    var slot = SlotFor(item);
                    return StageReadiness.PhoneReason(slot != null, slot?.ShowsPicture == true);
                case StageSourceKind.Window:
                    return StageReadiness.WindowReason(true, WindowReadiness(scene.Id, item));
                default:
                    var state = scene.Id == Model.CurrentSceneId ? CameraSource(item)?.State : null;
                    return StageReadiness.CameraReason(Cameras.Any(camera => camera.Id == item.Key),
                        state != StageSourceState.NoPermission && !presenterSources.CamerasDenied.Contains(item.Key),
                        state == StageSourceState.NotFound);
            }
        });

    private StageWindowReadiness WindowReadiness(Guid scene, StageItem item)
    {
        var window = WindowSource(item);
        if (window?.State == StageSourceState.Stopped) return StageWindowReadiness.NotOpen;
        if (presenterSources.Windows.TryGetValue((scene, item.Key), out var status)) return status;
        if (window != null)
            return window.IsMinimized ? StageWindowReadiness.Minimized : StageWindowReadiness.Drawn;
        return windowMemory.ContainsKey(item.Key) ? StageWindowReadiness.NotOpen : StageWindowReadiness.NotChosen;
    }

    // MARK: Scenes

    public void PromptNewScene(Window owner)
    {
        string suggestion = Model.UniqueSceneName($"Scene {Model.Scenes.Count + 1}");
        string message = Model.Scenes.Count == 0
            ? "Scenes are setups you can switch between from the Stage's controls. This one starts as what's on the Stage now, ready to arrange. When it's how you want it, press Done to keep it that way."
            : "It starts as a copy of what's on the Stage now, ready to arrange. When it's how you want it, press Done to keep it that way.";
        if (StageDialogs.Ask(owner, "New scene", message, suggestion, "Create") is { } name) Model.CreateScene(name);
    }

    /// <summary>Asks for a name for a window or camera on the Stage, to show on its chip and its place.</summary>
    public void PromptRenameItem(Window owner, StageItem item)
    {
        if (item.Kind == StageSourceKind.Camera)
        {
            PromptRenameCamera(owner, item.Key, item.DisplayName);
            return;
        }
        if (StageDialogs.Ask(owner, "Rename this window", "A short name for its chip and its place on the Stage.", item.DisplayName, "Rename") is { } name)
        {
            Model.RenameItem(item.Id, name);
        }
    }

    public void PromptRenameCamera(Window owner, string key, string initial)
    {
        if (StageDialogs.Ask(owner, "Rename this camera", "This name stays with the camera in every scene.", initial, "Rename", allowBlank: true) is { } name)
            Model.RenameCamera(key, name);
    }

    public void PromptRename(Window owner)
    {
        if (Model.CurrentScene is not { } current) return;
        if (StageDialogs.Ask(owner, $"Rename “{current.Name}”", "", current.Name, "Rename") is { } name) Model.RenameScene(current.Id, name);
    }

    public void PromptDelete(Window owner)
    {
        if (Model.CurrentScene is not { } current) return;
        if (!StageDialogs.Confirm(owner, $"Delete the scene “{current.Name}”?", "The Stage keeps showing what's on it now.", "Delete")) return;
        Model.DeleteScene(current.Id);
        ForgetUnusedBackgroundImages();
    }

    public void ExportScenes(Window owner) => ScenePresetWindow.Export(owner, BackgroundsFolder, imageData =>
    {
        var scenes = Model.Scenes.Count > 0 ? Model.Scenes : [new SavedStageLayout(Guid.NewGuid(), "Stage", Model.Arrangement)];
        return ScenePreset.Export(scenes, Model.DefaultBackground, store.Slots.Select(slot => slot.Config).ToArray(), windowMemory, imageData);
    });

    public async void ImportScenes(Window owner)
    {
        if (importingScenes) return;
        importingScenes = true;
        try { await ScenePresetWindow.ImportAsync(owner, this, store, BackgroundsFolder); }
        catch (Exception error) { ScenePresetWindow.ShowError(owner, "Couldn't import scenes", error.Message); }
        finally { importingScenes = false; }
    }

    internal void AppendImportedScenes(ScenePreset preset, IReadOnlyDictionary<string, int> phones,
        IReadOnlyDictionary<string, OpenWindow> windows, IReadOnlyList<OpenWindow> open,
        IReadOnlyDictionary<string, ScenePreset.ResolvedSource> cameras, IReadOnlyDictionary<string, string> images)
    {
        var taken = Model.Arrangement.Items.Concat(Model.Scenes.SelectMany(scene => scene.Arrangement.Items))
            .Where(item => item.Kind == StageSourceKind.Window).Select(item => item.Key).ToHashSet();
        taken.UnionWith(windowMemory.Keys);
        taken.UnionWith(windowSources.Keys);
        var used = new HashSet<string>();
        var candidates = open.Select(window => window.ToCandidate()).ToArray();
        var choices = new Dictionary<string, ScenePreset.ResolvedSource>();
        foreach (var window in preset.Windows)
        {
            if (!windows.TryGetValue(window.Id, out var picked)) continue;
            string key = ChooseWindowKey(picked, used, taken, candidates, reuseCapture: true);
            if (!HasWindowCapture(key, picked))
            {
                if (WindowCatalog.CreateItem(picked) is not { } item) continue;
                AttachWindow(key, new StageWindowSource(item, key, picked));
            }
            windowMemory[key] = picked.ToRemembered();
            choices.Add(window.Id, new ScenePreset.ResolvedSource(key, key));
            used.Add(key);
        }

        var slotNames = store.Slots.ToDictionary(slot => slot.Id, slot => slot.Name);
        Model.AppendScenes(preset.BuildScenes(phones, slotNames, choices, cameras, images, Model.DefaultBackground != null));
    }

    // MARK: Background

    public void SetDefaultBackground(StageBackground? background)
    {
        Model.SetDefaultBackground(background);
        ForgetUnusedBackgroundImages();
    }

    public void SetSceneBackground(StageBackground? background)
    {
        Model.SetSceneBackground(background);
        ForgetUnusedBackgroundImages();
    }

    private static string BackgroundsFolder => Path.Combine(AppPaths.Data, "Stage Backgrounds");

    /// <summary>Asks for a picture and copies it into Mirror Wall's Stage backgrounds folder, so it stays
    /// even if the original moves. Null if none was chosen or it couldn't be copied.</summary>
    public StageBackground? ChooseBackgroundPicture(Window owner, string title = "Choose a picture for behind the Stage")
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = title,
            Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp|All files|*.*",
        };
        if (dialog.ShowDialog(owner) != true) return null;
        try
        {
            // Opened once, to be sure it's a picture before it's kept.
            var test = new BitmapImage();
            test.BeginInit();
            test.CacheOption = BitmapCacheOption.OnLoad;
            test.UriSource = new Uri(dialog.FileName);
            test.EndInit();
            Directory.CreateDirectory(BackgroundsFolder);
            string name = Guid.NewGuid().ToString("N") + Path.GetExtension(dialog.FileName).ToLowerInvariant();
            File.Copy(dialog.FileName, Path.Combine(BackgroundsFolder, name));
            return new StageBackground(Image: name);
        }
        catch (Exception error) when (error is IOException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException or FileFormatException)
        {
            MessageBox.Show(owner, $"Mirror Wall couldn't use that picture: {error.Message}", "Stage background", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    /// <summary>Asks for a color with Windows' color window; null if cancelled.</summary>
    public static string? ChooseBackgroundColor(Window owner, string? initial)
    {
        using var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true, AnyColor = true };
        if (initial != null && StageColor.Components(initial) is { } parts)
        {
            dialog.Color = System.Drawing.Color.FromArgb((int)Math.Round(parts.Red * 255), (int)Math.Round(parts.Green * 255), (int)Math.Round(parts.Blue * 255));
        }
        if (dialog.ShowDialog(new DialogOwner(new WindowInteropHelper(owner).Handle)) != System.Windows.Forms.DialogResult.OK) return null;
        return $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
    }

    private sealed record DialogOwner(IntPtr Handle) : System.Windows.Forms.IWin32Window;

    public void SetStandbyPicture(string? picture)
    {
        Model.SetStandbyPicture(picture);
        ForgetUnusedBackgroundImages();
    }

    /// <summary>A background picture, loaded once.</summary>
    public BitmapImage? BackgroundImage(string name)
    {
        if (backgroundImages.TryGetValue(name, out var cached)) return cached;
        try
        {
            Uri uri;
            if (StageBuiltInBackgrounds.IsBuiltIn(name))
            {
                if (StageBuiltInBackgrounds.Slug(name) is not { } slug) return null;
                uri = new Uri($"pack://application:,,,/Backgrounds/{slug}.png");
            }
            else
            {
                string path = Path.Combine(BackgroundsFolder, name);
                if (!File.Exists(path)) return null;
                uri = new Uri(path);
            }
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = uri;
            image.EndInit();
            image.Freeze();
            backgroundImages[name] = image;
            return image;
        }
        catch (Exception error) when (error is IOException or NotSupportedException or UnauthorizedAccessException or FileFormatException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Deletes copied pictures no scene and no Stage background uses any more.</summary>
    private void ForgetUnusedBackgroundImages()
    {
        var used = Model.UsedBackgroundImages.ToHashSet();
        foreach (string name in backgroundImages.Keys.Where(name => !used.Contains(name)).ToList()) backgroundImages.Remove(name);
        try
        {
            if (!Directory.Exists(BackgroundsFolder)) return;
            foreach (string path in Directory.GetFiles(BackgroundsFolder))
            {
                if (!used.Contains(Path.GetFileName(path))) File.Delete(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    // MARK: Saving

    private void Persist()
    {
        // Keep the memory and capture for windows still named by another scene.
        var used = Model.Arrangement.Items.Concat(Model.Scenes.SelectMany(scene => scene.Arrangement.Items))
            .Where(item => item.Kind == StageSourceKind.Window).Select(item => item.Key).ToHashSet();
        foreach (string key in windowMemory.Keys.Where(key => !used.Contains(key)).ToList()) windowMemory.Remove(key);
        foreach (string key in windowSources.Keys.Where(key => !used.Contains(key)).ToList())
        {
            if (windowSources.Remove(key, out var source)) source.Stop();
        }
        settings.StageWindows = new Dictionary<string, RememberedWindow>(windowMemory);
        settings.StageCameraNames = Model.CameraNames.Count == 0 ? null : new Dictionary<string, string>(Model.CameraNames, StringComparer.OrdinalIgnoreCase);
        settings.StageArrangement = Model.Arrangement;
        settings.StageScenes = Model.Scenes.ToList();
        settings.StageCurrentScene = Model.CurrentSceneId;
        settings.StageDefaultBackground = Model.DefaultBackground;
        settings.StageOnStandby = Model.IsOnStandby;
        settings.StageStandbyPicture = Model.StandbyPicture;
        settings.Save();
    }
}

/// <summary>The small questions the Stage asks: a scene's name, and whether to delete one.</summary>
internal static class StageDialogs
{
    public static string? Ask(Window owner, string title, string message, string initial, string button, bool allowBlank = false)
    {
        string? result = null;
        var window = new Window
        {
            Title = title,
            Owner = owner.IsVisible ? owner : null,
            WindowStartupLocation = owner.IsVisible ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            SizeToContent = SizeToContent.Height,
            Width = 380,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
        };
        var field = new TextBox { Text = initial, Margin = new Thickness(0, 10, 0, 0), Padding = new Thickness(4) };
        var ok = new Button { Content = button, IsDefault = true, Padding = new Thickness(14, 4, 14, 4), MinWidth = 80 };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(14, 4, 14, 4), MinWidth = 80, Margin = new Thickness(8, 0, 0, 0) };
        ok.Click += (_, _) =>
        {
            string name = field.Text.Trim();
            if (name.Length == 0 && !allowBlank) return;
            result = name;
            window.DialogResult = true;
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var stack = new StackPanel { Margin = new Thickness(16) };
        stack.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (message.Length > 0) stack.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 6, 0, 0) });
        stack.Children.Add(field);
        stack.Children.Add(buttons);
        window.Content = stack;
        if (owner is StagePresenterWindow) StagePresenterWindow.SetDialogCaptureExclusion(window);
        window.Loaded += (_, _) =>
        {
            field.Focus();
            field.SelectAll();
        };
        window.ShowDialog();
        return result;
    }

    public static bool Confirm(Window owner, string title, string message, string button)
    {
        var answer = MessageBox.Show(owner.IsVisible ? owner : null!, message, title, MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
        return answer == MessageBoxResult.OK;
    }
}
