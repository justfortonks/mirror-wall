using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>
/// The wall: the menu bar and toolbar, a status strip, then a tile per phone that's mirroring,
/// sized so they all fit the window, and beside them a narrow Free slots column for slots with no
/// phone. With no phone mirroring, or with Settings › Wall &amp; Stage › "Keep empty slots in the wall",
/// every slot is a tile. Double-click a tile (or use its ⋯ menu) to show only that slot. Closing
/// this window quits Mirror Wall, or only hides it while the notification area icon is shown.
/// </summary>
internal sealed class MainWindow : Window
{
    private readonly SlotStore store;
    private readonly StageMenus stageMenus;
    private readonly Dictionary<int, SlotTile> tiles = new();
    private readonly WallStrip strip;
    /// <summary>The Free slots column: slots with no phone, beside the wall.</summary>
    private readonly StackPanel freeCards = new();
    private readonly ScrollViewer freeColumn = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Width = FreeSlotCard.ColumnWidth + 16,
        Padding = new Thickness(0, 16, 16, 16),
    };
    private readonly Dictionary<int, PropertyChangedEventHandler> slotWatchers = new();
    private bool updateQueued;
    private readonly AdaptiveGrid grid = new() { Margin = new Thickness(16) };
    private readonly ScrollViewer scroller = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly ContentControl body = new();
    private readonly Button addButton = new();
    private int? focusedSlotId;

    /// <summary>Brings the wall to the front, e.g. from a slot's own window.</summary>
    public static void ShowMain()
    {
        if (Application.Current.MainWindow is not { } window) return;
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Show();
        window.Activate();
    }

    public MainWindow(SlotStore store)
    {
        this.store = store;
        stageMenus = new StageMenus(store, () => this);
        strip = new WallStrip(store);
        Title = "Mirror Wall";
        // The wall is a video surface, like the Stage: dark whatever Windows' own theme.
        ThemeMode = ThemeMode.Dark;
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/AppIcon.ico"));
        MinWidth = 480;
        MinHeight = 420;
        Width = 900;
        Height = 700;
        RestoreSavedBounds();

        addButton.Content = WallStrip.Labeled(Glyphs.Add, "Add Slot");
        addButton.Padding = new Thickness(10, 4, 10, 4);
        addButton.Margin = new Thickness(0, 0, 6, 0);
        addButton.ToolTip = "Add a slot another phone can mirror to";
        addButton.Click += (_, _) => store.AddSlot();
        var settingsButton = new Button
        {
            Content = WallStrip.Labeled(Glyphs.Settings, "Settings"),
            Padding = new Thickness(10, 4, 10, 4),
            ToolTip = "Settings: who can mirror, standby pictures, the Stage, OBS and updates",
        };
        settingsButton.Click += (_, _) => SettingsWindow.Show(this, store);

        var savedLabel = WallStrip.Labeled(Glyphs.Folder, "Saved Files");
        savedLabel.Children.Add(new TextBlock { FontFamily = (FontFamily)Application.Current.Resources["Icons"], Text = Glyphs.ChevronDown, FontSize = 10, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var savedButton = new Button
        {
            Content = savedLabel,
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "Open the folder screenshots, recordings or logs are saved to",
        };
        savedButton.ContextMenu = Menus.Context(() => Menus.SavedFilesItems());
        savedButton.Click += (_, _) =>
        {
            savedButton.ContextMenu.PlacementTarget = savedButton;
            savedButton.ContextMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            savedButton.ContextMenu.IsOpen = true;
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 8, 4), VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(addButton);
        buttons.Children.Add(savedButton);
        buttons.Children.Add(settingsButton);
        var bar = new DockPanel();
        DockPanel.SetDock(buttons, Dock.Right);
        bar.Children.Add(buttons);
        bar.Children.Add(MenuBar());

        scroller.Content = grid;
        scroller.SizeChanged += (_, _) => FitToWindow();
        // Fills the window, so right-clicking anywhere between or below the tiles offers a new
        // slot (the background makes the empty parts clickable). Tiles keep their own menus.
        scroller.Background = Brushes.Transparent;
        scroller.ContextMenu = Menus.Context(() => new object[]
        {
            Menus.Item("Add Slot", store.AddSlot, enabled: store.CanAddSlot),
            Menus.Item("Open Stage", store.ShowStage),
        }.Concat(Menus.WindowFeedItems(store, this)).Append(new Separator()).Concat(Menus.SavedFilesItems()));
        freeColumn.Content = freeCards;
        var root = new DockPanel();
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);
        var stripRow = new StackPanel();
        stripRow.Children.Add(strip);
        stripRow.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)) });
        DockPanel.SetDock(stripRow, Dock.Top);
        root.Children.Add(stripRow);
        root.Children.Add(body);
        Content = root;
        // View › Show Stage, as ⌘1 is on the Mac.
        InputBindings.Add(new KeyBinding(new RelayCommand(store.ShowStage), Key.D1, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(store.ToggleStageStandby), Key.D1, ModifierKeys.Control | ModifierKeys.Shift));

        foreach (var slot in store.Slots) AddTile(slot);
        WatchSlots();
        store.Slots.CollectionChanged += SlotsChanged;
        store.PropertyChanged += StoreChanged;
        Closing += (_, e) =>
        {
            SaveBounds();
            if (store.ShowsTrayIcon && !App.Current.Quitting)
            {
                // Mirror Wall keeps running, and mirroring, behind its icon.
                e.Cancel = true;
                Hide();
                App.Current.Tray?.TellAboutHiding();
                return;
            }
            store.BeginExit();
        };
        Update();
    }

    private Menu MenuBar()
    {
        var menu = new Menu { VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent };
        menu.Items.Add(Menus.Dynamic("_File", FileItems));
        menu.Items.Add(Menus.Dynamic("_View", () => new object[]
        {
            Menus.Item("Stats for Nerds", () => store.ShowStats = !store.ShowStats, isChecked: store.ShowStats),
            new Separator(),
            Menus.Submenu("Frame Rate Limit", SlotConfig.FrameRates.Select(rate =>
                (object)Menus.Item($"{rate} frames a second", () => store.SetMaxFrameRate(rate), isChecked: store.MaxFrameRate == rate))),
            Menus.Item("Smoother Motion", () => store.SetSmoothMotion(!store.SmoothMotion), isChecked: store.SmoothMotion),
            Menus.Item("Sharper Picture (H.265)", () => store.ConfirmSharpPicture(!store.SharpPicture, this), isChecked: store.SharpPicture),
            new Separator(),
            Menus.Submenu("Own Window Size", Menus.PopOutSizeItems(store)),
            new Separator(),
            Menus.Item("Show Stage", store.ShowStage, shortcut: "Ctrl+1"),
            stageMenus.Standby("Ctrl+Shift+1"),
            stageMenus.PresenterView(),
            Menus.Submenu("Stage Layout", stageMenus.Layout(), enabled: !store.Stage.Model.IsLocked && !store.Stage.Model.IsOnStandby),
            Menus.Submenu("Stage Scenes", stageMenus.Scenes()),
            Menus.Submenu("Add to Stage", stageMenus.Add(), enabled: !store.Stage.Model.IsLocked && !store.Stage.Model.IsOnStandby),
            Menus.Submenu("Phones on Stage", stageMenus.PhonesOnStage()),
        }));
        menu.Items.Add(Menus.Dynamic("_Window", () => WindowItems()));
        menu.Items.Add(Menus.Dynamic("_Help", () => new object[]
        {
            Menus.Item("Check for Update…", () => Updater.Check(this)),
            Menus.Item("Open Logs Folder", Menus.ShowLogsFolder),
            Menus.Item("Collect Logs…", Menus.CollectLogs),
            new Separator(),
            Menus.Item("About Mirror Wall", () => AboutWindow.Show(this)),
        }));
        return menu;
    }

    private IEnumerable<object> FileItems()
    {
        yield return Menus.Item("Add Slot", store.AddSlot, enabled: store.CanAddSlot);
        yield return Menus.Item("Choose uxplay…", store.ChooseUxPlay);
        yield return new Separator();
        yield return Menus.Item("Record All", store.StartAllRecordings, enabled: store.Slots.Any(slot => slot.ShowsPicture && slot.RecordingSince == null));
        yield return Menus.Item("Stop All Recordings", store.StopAllRecordings, enabled: store.IsAnyRecording);
        yield return Menus.Item("Open Recordings Folder", () => Native.ShowFolder(SaveFolders.Recordings));
        yield return new Separator();
        yield return Menus.Item("Screenshot All", store.ScreenshotAll, enabled: store.Slots.Any(slot => slot.ShowsPicture));
        yield return Menus.Item("Open Screenshots Folder", () => Native.ShowFolder(SaveFolders.Screenshots));
        if (SpoutFeed.IsAvailable)
        {
            yield return new Separator();
            foreach (var item in Menus.WindowFeedItems(store, this)) yield return item;
        }
        yield return new Separator();
        yield return Menus.Item("Settings…", () => SettingsWindow.Show(this, store));
        yield return new Separator();
        yield return Menus.Item("Exit", App.Current.Quit);
    }

    /// <summary>Each slot's own window: ticked when open, click to open or bring it forward.</summary>
    private IEnumerable<object> WindowItems()
    {
        foreach (var slot in store.Slots)
        {
            int id = slot.Id;
            yield return Menus.Item($"{slot.Name} in Own Window", () => store.OpenOwnWindow(id), isChecked: store.IsPoppedOut(slot));
        }
        if (focusedSlotId != null)
        {
            yield return new Separator();
            yield return Menus.Item("Back to All Slots", () => SetFocus(null));
        }
    }

    private void SlotsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var id in tiles.Keys.Where(id => store.Slots.All(slot => slot.Id != id)).ToList())
        {
            tiles[id].Detach();
            tiles.Remove(id);
        }
        foreach (var slot in store.Slots.Where(slot => !tiles.ContainsKey(slot.Id))) AddTile(slot);
        if (focusedSlotId is int focused && !tiles.ContainsKey(focused)) focusedSlotId = null;
        WatchSlots();
        Update();
    }

    /// <summary>Re-lays the wall when a slot's phone comes or goes, so it moves between the wall
    /// and the Free slots column, and keeps the status strip's counts current.</summary>
    private void WatchSlots()
    {
        foreach (var (id, handler) in slotWatchers.ToList())
        {
            var slot = store.Slots.FirstOrDefault(s => s.Id == id);
            if (slot != null) continue;
            slotWatchers.Remove(id);
        }
        foreach (var slot in store.Slots)
        {
            if (slotWatchers.ContainsKey(slot.Id)) continue;
            PropertyChangedEventHandler handler = (_, e) =>
            {
                if (e.PropertyName is nameof(Slot.State) or nameof(Slot.RecordingSince) or nameof(Slot.ShowsPicture)
                    or nameof(Slot.HasPicture) or nameof(Slot.PictureStuckSince))
                    QueueUpdate();
            };
            slot.PropertyChanged += handler;
            slotWatchers[slot.Id] = handler;
        }
    }

    /// <summary>One re-layout for a burst of changes.</summary>
    private void QueueUpdate()
    {
        if (updateQueued) return;
        updateQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            updateQueued = false;
            Update();
        });
    }

    private void StoreChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SlotStore.UxPlayPath) or nameof(SlotStore.CanAddSlot) or nameof(SlotStore.EmptySlotsInWall)
            or nameof(SlotStore.ShowsAndroidQr)) QueueUpdate();
    }

    private void AddTile(Slot slot) => tiles[slot.Id] = new SlotTile(slot, store, ToggleFocus);

    private void ToggleFocus(Slot slot) => SetFocus(focusedSlotId == null ? slot.Id : null);

    private void SetFocus(int? id)
    {
        focusedSlotId = id;
        Update();
    }

    /// <summary>Shows the wall (or the one focused slot), or the setup screen when uxplay is missing.</summary>
    private void Update()
    {
        addButton.IsEnabled = store.CanAddSlot;
        strip.Update();
        if (store.UxPlayPath == null)
        {
            body.Content = SetupView();
            return;
        }
        var (onWall, free) = Placement();
        grid.Children.Clear();
        foreach (var slot in onWall)
        {
            var tile = tiles[slot.Id];
            tile.IsFocusedSlot = focusedSlotId != null;
            grid.Children.Add(tile);
        }
        foreach (var card in freeCards.Children.OfType<FreeSlotCard>()) card.Detach();
        freeCards.Children.Clear();
        if (free.Count > 0)
        {
            freeCards.Children.Add(new TextBlock { Text = "FREE SLOTS", FontSize = 10.5, FontWeight = FontWeights.SemiBold, Opacity = 0.6, Margin = new Thickness(0, 0, 0, 8) });
            foreach (var slot in free) freeCards.Children.Add(new FreeSlotCard(slot, store));
            if (store.CanAddSlot)
            {
                var add = new Button { Content = WallStrip.Labeled(Glyphs.Add, "Add Slot"), HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 6, 8, 6) };
                add.Click += (_, _) => store.AddSlot();
                freeCards.Children.Add(add);
            }
        }
        if (body.Content is not DockPanel)
        {
            var wall = new DockPanel();
            DockPanel.SetDock(freeColumn, Dock.Right);
            wall.Children.Add(freeColumn);
            wall.Children.Add(scroller);
            body.Content = wall;
        }
        freeColumn.Visibility = free.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        FitToWindow();
    }

    /// <summary>Which slots are tiles and which wait in the Free slots column.</summary>
    private (List<Slot> OnWall, List<Slot> Free) Placement()
    {
        if (focusedSlotId is int id) return (store.Slots.Where(slot => slot.Id == id).ToList(), []);
        var onWall = store.Slots.Where(slot => slot.CarriesPhoneFrames).ToList();
        var free = store.Slots.Where(slot => !slot.CarriesPhoneFrames).ToList();
        // With no phone mirroring the wall would be empty, so every slot stays a tile.
        if (store.EmptySlotsInWall || onWall.Count == 0 || free.Count == 0) return (store.Slots.ToList(), []);
        return (onWall, free);
    }

    /// <summary>
    /// Sizes the tiles so the whole wall fits the window, footers included (WallFit, the same
    /// rule as the Mac's). With many slots in a small window the tiles stop shrinking at a
    /// readable size and the wall scrolls.
    /// </summary>
    private void FitToWindow()
    {
        const double margin = 16;
        int count = grid.Children.Count;
        double width = scroller.ActualWidth - 2 * margin - SystemParameters.VerticalScrollBarWidth;
        double height = scroller.ActualHeight - 2 * margin;
        if (count == 0 || width <= 0 || height <= 0) return;
        var fit = WallFit.Best(count, width, height, spacing: 16, footer: 60, smallest: 160);
        grid.FixedColumns = fit.Columns;
        foreach (SlotTile tile in grid.Children) tile.MaxPictureHeight = fit.PictureHeight;
    }

    private UIElement SetupView()
    {
        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 420, Margin = new Thickness(40) };
        panel.Children.Add(new TextBlock { FontFamily = (FontFamily)Application.Current.Resources["Icons"], Text = Glyphs.Warning, FontSize = 40, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Center });
        panel.Children.Add(new TextBlock { Text = "Mirror Wall needs uxplay", FontSize = 22, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0) });
        panel.Children.Add(new TextBlock
        {
            Text = "The receiver that comes with Mirror Wall is missing, so reinstalling should fix this. Or point it at a uxplay.exe you built.",
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Opacity = 0.7,
            Margin = new Thickness(0, 14, 0, 0),
        });
        var choose = new Button { Content = "Choose uxplay…", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 0), Padding = new Thickness(14, 6, 14, 6) };
        choose.Click += (_, _) => store.ChooseUxPlay();
        panel.Children.Add(choose);
        return panel;
    }

    // MARK: Window position

    private void RestoreSavedBounds()
    {
        if (Settings.Current.MainWindowBounds is [double left, double top, double width, double height, ..] bounds &&
            left >= SystemParameters.VirtualScreenLeft - 50 && top >= SystemParameters.VirtualScreenTop - 50 &&
            left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
            top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
            Width = Math.Max(MinWidth, width);
            Height = Math.Max(MinHeight, height);
            if (bounds.Length > 4 && bounds[4] == 1) WindowState = WindowState.Maximized;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
    }

    private void SaveBounds()
    {
        var normal = RestoreBounds;
        if (normal.IsEmpty) return;
        Settings.Current.MainWindowBounds = new[] { normal.Left, normal.Top, normal.Width, normal.Height, WindowState == WindowState.Maximized ? 1.0 : 0 };
        Settings.Current.Save();
    }
}

/// <summary>Help › About: the version and the change it was built from.</summary>
internal static class AboutWindow
{
    /// <summary>"0.71", plus the commit and its date when the build recorded them
    /// (InformationalVersion "0.71+abc1234.2026-10-12").</summary>
    public static string Version
    {
        get
        {
            var assembly = Assembly.GetExecutingAssembly();
            string full = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
            string[] parts = full.Split('+', 2);
            // "0.112 beta 7" for "0.112-beta.7".
            string version = BuildNumber.FromTag(parts[0])?.Version ?? parts[0];
            if (parts.Length < 2) return version;
            string[] build = parts[1].Split('.', 2);
            return build.Length == 2 ? $"{version} ({build[0]}, {build[1]})" : $"{version} ({build[0]})";
        }
    }

    public static void Show(Window owner)
    {
        MessageBox.Show(owner,
            $"Mirror Wall {Version}\n\nShows iPhones (AirPlay) and Android phones (Mirror Wall Cast) mirrored over Wi-Fi, a tile per phone, with windows and Spout feeds for OBS.\n\nThe receiver is UxPlay (GPL-3.0), with GStreamer and FFmpeg (LGPL). Spout2 is BSD-licensed.",
            "About Mirror Wall", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}

/// <summary>Runs an action, for a keyboard shortcut.</summary>
internal sealed class RelayCommand(Action action) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public void Execute(object? parameter) => action();
}
