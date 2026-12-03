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
    private readonly Dictionary<string, StageCameraSource> cameraSources = new();
    private readonly HashSet<Slot> watchedSlots = new();
    private readonly Dictionary<string, BitmapImage> backgroundImages = new();
    private DeviceWatcher? cameraWatcher;
    private bool syncPending;
    /// <summary>Whether the Stage window is open, which is when cameras and window captures run.</summary>
    private bool isVisible;

    public StageController(SlotStore store)
    {
        this.store = store;
        var arrangement = settings.StageArrangement ?? new StageArrangement { Automatic = settings.StageLayout };
        Model = new StageModel(arrangement, settings.StageScenes, settings.StageCurrentScene, settings.StageDefaultBackground);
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
        foreach (var slot in store.Slots.Where(slot => watchedSlots.Add(slot)).ToList())
        {
            slot.PropertyChanged += (_, _) => ScheduleSync();
            slot.Renderer.PropertyChanged += (_, _) => Changed?.Invoke();
        }
    }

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

    /// <summary>Opens Windows' own capture picker; the chosen window goes on the Stage.</summary>
    public async void AddWindow(Window owner) => await PickWindowAsync(owner, null);

    /// <summary>Picks the window again for an item, such as one that was closed or restored from a saved
    /// scene (a window can't be remembered from one launch to the next).</summary>
    public async void ChooseWindow(StageItem item, Window owner) => await PickWindowAsync(owner, item.Id);

    private async Task PickWindowAsync(Window owner, Guid? replacing)
    {
        var picked = await WindowPicker.PickAsync(owner);
        if (picked == null) return;
        var taken = Model.Arrangement.Items.Where(item => item.Kind == StageSourceKind.Window && item.Id != replacing).Select(item => item.Key).ToList();
        string key = WindowFeedName.Unique(WindowFeedName.Make(null, picked.DisplayName), taken);
        var source = new StageWindowSource(picked, key);
        string? oldKey = null;
        if (replacing is { } id)
        {
            oldKey = Model.ChangeSource(id, key, key);
            if (oldKey == null) return;
        }
        else
        {
            Model.AddItem(StageSourceKind.Window, key, key);
        }
        if (windowSources.Remove(key, out var existing)) existing.Stop();
        windowSources[key] = source;
        source.PropertyChanged += (_, _) => Changed?.Invoke();
        if (oldKey != null && oldKey != key) ForgetWindowSourceIfUnused(oldKey);
        ReconcileSources();
        Changed?.Invoke();
    }

    private void ForgetWindowSourceIfUnused(string key)
    {
        if (Model.Arrangement.Items.Any(item => item.Kind == StageSourceKind.Window && item.Key == key)) return;
        if (windowSources.Remove(key, out var source)) source.Stop();
    }

    /// <summary>Puts a camera on the Stage.</summary>
    public void AddCamera(CameraDevice device) => Model.AddItem(StageSourceKind.Camera, device.Id, device.Name);

    public void ChooseCamera(CameraDevice device, StageItem item) => Model.ChangeSource(item.Id, device.Id, device.Name);

    /// <summary>Takes an item off the Stage. A phone's slot stays; it's just off the Stage.</summary>
    public void Remove(StageItem item)
    {
        Model.Remove(item.Id);
        // Taken off on purpose: the window isn't kept for a scene to bring back.
        if (item.Kind == StageSourceKind.Window) ForgetWindowSourceIfUnused(item.Key);
    }

    // MARK: Sources

    /// <summary>Makes the running sources match the items: a camera for each camera item, and while the
    /// Stage is open, every window and camera in use running, the rest stopped.</summary>
    private void ReconcileSources()
    {
        // A hidden camera is let go, so its light goes off.
        var cameraKeys = Model.Arrangement.Items.Where(item => item.Kind == StageSourceKind.Camera && !item.IsHidden).Select(item => item.Key).ToHashSet();
        foreach (string key in cameraKeys.Where(key => !cameraSources.ContainsKey(key)))
        {
            string label = Model.Arrangement.Items.First(item => item.Kind == StageSourceKind.Camera && item.Key == key).Label;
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
        foreach (var (key, source) in windowSources)
        {
            if (isVisible && windowKeys.Contains(key))
            {
                if (!source.IsRunning && source.State != StageSourceState.Stopped) source.Start();
            }
            else if (source.IsRunning)
            {
                source.Stop();
            }
        }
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

    // MARK: Scenes

    public void PromptNewScene(Window owner)
    {
        string suggestion = Model.UniqueSceneName($"Scene {Model.Scenes.Count + 1}");
        string message = Model.Scenes.Count == 0
            ? "Scenes are setups you can switch between from the control bar. This one starts as what's on the Stage now, ready to arrange. When it's how you want it, lock it with the lock button to keep it that way."
            : "It starts as a copy of what's on the Stage now, ready to arrange. When it's how you want it, lock it with the lock button to keep it that way.";
        if (StageDialogs.Ask(owner, "New scene", message, suggestion, "Create") is { } name) Model.CreateScene(name);
    }

    public void PromptRename(Window owner)
    {
        if (Model.CurrentScene is not { } current) return;
        if (StageDialogs.Ask(owner, $"Rename “{current.Name}”", "", current.Name, "Rename") is { } name) Model.RenameCurrentScene(name);
    }

    public void PromptDelete(Window owner)
    {
        if (Model.CurrentScene is not { } current) return;
        if (!StageDialogs.Confirm(owner, $"Delete the scene “{current.Name}”?", "The Stage keeps showing what's on it now.", "Delete")) return;
        Model.DeleteCurrentScene();
        ForgetUnusedBackgroundImages();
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
    public StageBackground? ChooseBackgroundPicture(Window owner)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Choose a picture for behind the Stage",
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
    public static string? ChooseBackgroundColor(string? initial)
    {
        var dialog = new System.Windows.Forms.ColorDialog { FullOpen = true, AnyColor = true };
        if (initial != null && StageColor.Components(initial) is { } parts)
        {
            dialog.Color = System.Drawing.Color.FromArgb((int)Math.Round(parts.Red * 255), (int)Math.Round(parts.Green * 255), (int)Math.Round(parts.Blue * 255));
        }
        if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK) return null;
        return $"#{dialog.Color.R:X2}{dialog.Color.G:X2}{dialog.Color.B:X2}";
    }

    /// <summary>A background picture, loaded once.</summary>
    public BitmapImage? BackgroundImage(string name)
    {
        if (backgroundImages.TryGetValue(name, out var cached)) return cached;
        try
        {
            string path = Path.Combine(BackgroundsFolder, name);
            if (!File.Exists(path)) return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            backgroundImages[name] = image;
            return image;
        }
        catch (Exception error) when (error is IOException or NotSupportedException or UnauthorizedAccessException or FileFormatException)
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
        settings.StageArrangement = Model.Arrangement;
        settings.StageScenes = Model.Scenes.ToList();
        settings.StageCurrentScene = Model.CurrentSceneId;
        settings.StageDefaultBackground = Model.DefaultBackground;
        settings.Save();
    }
}

/// <summary>Opens Windows' own picker for a window (or a whole screen) to capture.</summary>
internal static class WindowPicker
{
    /// <summary>The chosen window, or null if none was chosen or this Windows can't capture.</summary>
    public static async Task<GraphicsCaptureItem?> PickAsync(Window owner)
    {
        if (!StageWindowSource.IsSupported)
        {
            MessageBox.Show(owner, "This version of Windows can't capture a window. Windows 10 version 1903 or newer can.", "Mirror Wall", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }
        try
        {
            var picker = new GraphicsCapturePicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker, new WindowInteropHelper(owner).EnsureHandle());
            return await picker.PickSingleItemAsync();
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Window picker: {error.Message}");
            return null;
        }
    }
}

/// <summary>The small questions the Stage asks: a scene's name, and whether to delete one.</summary>
internal static class StageDialogs
{
    public static string? Ask(Window owner, string title, string message, string initial, string button)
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
            if (name.Length == 0) return;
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
