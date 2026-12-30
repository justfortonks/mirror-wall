using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>
/// One window showing every phone that's mirroring, and any windows and cameras added to it,
/// arranged by one of the automatic layouts or freely, for sharing a single window in Teams, Zoom or
/// OBS, or for filling a second screen. Titled "MacMirror-Stage", as on the Mac, so OBS finds it again
/// by name. Like the slots' own windows it is all picture: drag it anywhere to move it, drag its edges
/// to resize it, and right-click for the menu. Moving the pointer over it fades in a control bar, which
/// fades out again a couple of seconds after the pointer stops, so the shared picture stays clean.
/// What's on it is <see cref="StageController"/>'s; this draws it. The Mac app's StageWindow.swift.
/// </summary>
internal sealed class StageWindow : Window
{
    public const string StageTitle = "MacMirror-Stage";

    /// <summary>Where a title bar would be: double-click to fill the screen, drag to move.</summary>
    private const double TitleStripHeight = 28;

    private readonly SlotStore store;
    private readonly Settings settings = Settings.Current;
    private readonly StageMenus menus;
    private readonly StageControls controls;

    private readonly Grid root = new();
    private readonly StageStandby standby;
    private readonly Border backdrop = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly Image backdropImage = new() { Stretch = Stretch.UniformToFill };
    /// <summary>Everything above the caption strip: the pictures, the edit layer, the empty screen.</summary>
    private readonly Grid area = new() { ClipToBounds = true };
    private readonly Canvas canvas = new() { ClipToBounds = true };
    /// <summary>Over the pictures while editing: an outline on each, to drag it, and handles to resize it.</summary>
    private readonly Canvas editLayer = new() { ClipToBounds = true, Background = Brushes.Transparent, Visibility = Visibility.Collapsed };
    /// <summary>Before anything is on the Stage: how to connect each slot's phone.</summary>
    private readonly Border empty = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    /// <summary>The "Live demo" strip along the bottom.</summary>
    private readonly Border caption = new() { Background = new SolidColorBrush(Color.FromArgb(46, 0, 0, 0)) };
    private readonly RowDefinition captionRow = new() { Height = new GridLength(0) };
    private readonly Border titleStrip = new() { Background = Brushes.Transparent, Height = TitleStripHeight, VerticalAlignment = VerticalAlignment.Top };
    /// <summary>The controls, on a card down the Stage's left side. Fades in and out with the pointer.</summary>
    private readonly Grid controlsHost = new() { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Stretch, Margin = new Thickness(12, 36, 0, 12), Opacity = 0, IsHitTestVisible = false };
    private readonly Button closeButton = new();
    private readonly DispatcherTimer hideTimer = new() { Interval = TimeSpan.FromSeconds(2.2) };
    private readonly Dictionary<Guid, ItemView> views = new();
    private readonly Dictionary<Guid, EditItem> edits = new();
    private StagePresenterWindow? controlsWindow;
    private bool controlsVisible;
    private bool redrawPending;
    private bool closed;
    private bool? standbyApplied;
    private string? standbyPictureDrawn;
    /// <summary>What the control bar, empty screen and caption were last built from, so they're only
    /// rebuilt when it changes (slots change with every frame).</summary>
    private string controlsBuiltFrom = "";
    private string emptyBuiltFrom = "";
    private string captionBuiltFrom = "";

    public StageWindow(SlotStore store)
    {
        this.store = store;
        menus = new StageMenus(store, () => this);
        menus.BindStandbyShortcut(this);
        controls = new StageControls(store, menus, () => this);
        standby = new StageStandby(() => store.SetStageStandby(false));
        Title = StageTitle;
        Icon = Application.Current.MainWindow?.Icon;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            UseAeroCaptionButtons = false,
        });
        Background = Brushes.Black;
        Foreground = Brushes.White;
        ShowInTaskbar = true;
        MinWidth = 320;
        MinHeight = 180;
        PlaceWindow();

        closeButton.Style = (Style)Application.Current.Resources["IconButton"];
        closeButton.Content = Glyphs.Close;
        closeButton.Foreground = Brushes.White;
        closeButton.Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0));
        closeButton.Width = closeButton.Height = 28;
        closeButton.Margin = new Thickness(8);
        closeButton.HorizontalAlignment = HorizontalAlignment.Right;
        closeButton.VerticalAlignment = VerticalAlignment.Top;
        closeButton.ToolTip = "Close the stage";
        closeButton.Visibility = Visibility.Collapsed;
        WindowChrome.SetIsHitTestVisibleInChrome(closeButton, true);
        closeButton.Click += (_, _) => Close();

        RenderOptions.SetBitmapScalingMode(backdropImage, BitmapScalingMode.HighQuality);
        backdrop.Child = backdropImage;

        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(captionRow);
        Grid.SetRowSpan(backdrop, 2);
        Grid.SetRowSpan(standby, 2);
        Grid.SetRow(caption, 1);
        area.Children.Add(canvas);
        area.Children.Add(editLayer);
        area.Children.Add(empty);
        Grid.SetRowSpan(titleStrip, 2);
        Grid.SetRowSpan(controlsHost, 2);
        Grid.SetRowSpan(closeButton, 2);
        root.Children.Add(backdrop);
        root.Children.Add(area);
        root.Children.Add(caption);
        root.Children.Add(standby);
        root.Children.Add(titleStrip);
        root.Children.Add(controlsHost);
        root.Children.Add(closeButton);
        Content = root;

        // The close button only shows under the pointer, so captures stay clean.
        MouseEnter += (_, _) => closeButton.Visibility = Visibility.Visible;
        MouseLeave += (_, _) =>
        {
            closeButton.Visibility = Visibility.Collapsed;
            ScheduleHide();
        };
        PreviewMouseMove += (_, _) => ShowControls();
        hideTimer.Tick += (_, _) =>
        {
            hideTimer.Stop();
            if (controlsHost.IsMouseOver || standby.EndButton.IsMouseOver || controls.IsMenuOpen) ScheduleHide();
            else SetControlsVisible(false);
        };
        titleStrip.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (e.ClickCount == 2) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
            else if (e.ButtonState == MouseButtonState.Pressed) Drag();
        };
        // Anywhere else that isn't a button or the controls moves the window too, like the slots' own windows.
        MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState != MouseButtonState.Pressed || e.OriginalSource is not DependencyObject source) return;
            if (IsInside<System.Windows.Controls.Primitives.ButtonBase>(source) || IsInside(source, controlsHost)) return;
            Drag();
        };
        StateChanged += (_, _) =>
        {
            // A maximized window with no title bar reaches past the screen's edges by its resize border.
            root.Margin = WindowState == WindowState.Maximized ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
        };
        ContextMenu = Menus.Context(StageMenuItems);

        area.SizeChanged += (_, _) => ScheduleRedraw();
        root.SizeChanged += (_, _) => ScheduleRedraw();
        Controller.Changed += OnStageChanged;
        Controller.FramesChanged += Reposition;
        store.PropertyChanged += OnStoreChanged;
        // Open the Presenter View after the Stage has a place on screen.
        Loaded += (_, _) => ScheduleRedraw();
        Closing += (_, _) =>
        {
            SaveBounds();
            controlsWindow?.CloseWithStage();
        };
        Closed += (_, _) =>
        {
            closed = true;
            hideTimer.Stop();
            Controller.Changed -= OnStageChanged;
            Controller.FramesChanged -= Reposition;
            store.PropertyChanged -= OnStoreChanged;
            Controller.Suspend();
            settings.Save();
        };
        // The Stage is showing: cameras and window captures start.
        Controller.Resume();
        Redraw();
    }

    private StageController Controller => store.Stage;
    private StageModel Model => store.Stage.Model;

    public void RestoreWithoutActivating()
    {
        if (WindowState != WindowState.Minimized) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (Native.RestoresMaximized(handle))
        {
            var foreground = Native.GetForegroundWindow();
            WindowState = WindowState.Maximized;
            if (foreground != IntPtr.Zero) Native.SetForegroundWindow(foreground);
        }
        else Native.ShowWindow(handle, Native.SW_SHOWNOACTIVATE);
    }

    private void Drag()
    {
        try { DragMove(); }
        catch (InvalidOperationException) { }
    }

    private static bool IsInside<T>(DependencyObject element) where T : DependencyObject
    {
        for (DependencyObject? current = element; current != null; current = ParentOf(current))
        {
            if (current is T) return true;
        }
        return false;
    }

    private static bool IsInside(DependencyObject element, DependencyObject container)
    {
        for (DependencyObject? current = element; current != null; current = ParentOf(current))
        {
            if (current == container) return true;
        }
        return false;
    }

    private static DependencyObject? ParentOf(DependencyObject element) =>
        element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);

    // MARK: Place and size

    /// <summary>Where the window was last time, if that's still on a screen; else the middle of the screen.</summary>
    private void PlaceWindow()
    {
        if (settings.StageWindowBounds is [double left, double top, double width, double height]
            && width >= MinWidth && height >= MinHeight && width < 20000 && height < 20000 && OnSomeScreen(left, top))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
            Width = width;
            Height = height;
            return;
        }
        Width = 1280;
        Height = 720;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    private void SaveBounds()
    {
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (double.IsFinite(bounds.X) && double.IsFinite(bounds.Y) && bounds.Width > 0 && bounds.Height > 0)
        {
            settings.StageWindowBounds = [bounds.X, bounds.Y, bounds.Width, bounds.Height];
        }
    }

    internal static bool OnSomeScreen(double left, double top) =>
        left >= SystemParameters.VirtualScreenLeft - 50 && top >= SystemParameters.VirtualScreenTop - 50 &&
        left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 50 &&
        top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 50;

    // MARK: Drawing

    private void OnStageChanged()
    {
        ApplyStandby();
        ScheduleRedraw();
    }

    private void OnStoreChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SlotStore.ShowsStageCaption)) ScheduleRedraw();
    }

    /// <summary>Draws again once, after whatever is changing has finished changing: slots change in runs.</summary>
    private void ScheduleRedraw()
    {
        if (redrawPending || closed) return;
        redrawPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, Redraw);
    }

    private (double Width, double Height) AreaSize => (area.ActualWidth, area.ActualHeight);

    private StageRect AreaBounds => new(0, 0, area.ActualWidth, area.ActualHeight);

    /// <summary>Makes what's drawn match what the Stage says: the pictures, the editing overlay, the
    /// background, the empty screen, the caption and the controls.</summary>
    private void Redraw()
    {
        redrawPending = false;
        if (closed) return;
        SizeCaption();
        ApplyStandby();
        var (width, height) = AreaSize;
        if (width > 0 && height > 0) Model.AreaSize = (width, height);
        var placed = Model.PlacedItems(width, height);

        var live = new HashSet<Guid>();
        for (int index = 0; index < placed.Count; index++)
        {
            var entry = placed[index];
            live.Add(entry.Id);
            if (!views.TryGetValue(entry.Id, out var view))
            {
                view = new ItemView(this);
                views[entry.Id] = view;
                canvas.Children.Add(view.Element);
            }
            view.Update(entry);
            view.Place(entry.Rect);
            Panel.SetZIndex(view.Element, index);
        }
        foreach (var id in views.Keys.Where(id => !live.Contains(id)).ToList())
        {
            canvas.Children.Remove(views[id].Element);
            views.Remove(id);
        }

        DrawEditing(placed);
        DrawBackdrop();
        empty.Visibility = placed.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        RebuildEmptyState();
        RebuildCaption(placed);
        RebuildControls();
        UpdateControlsWindow();
        controlsWindow?.Rebuild();
        SetControlsVisible(controlsVisible, animate: false);
    }

    /// <summary>Covers the Stage straight away, including on the first drawing. The live layout keeps its size.</summary>
    private void ApplyStandby()
    {
        bool on = Model.IsOnStandby;
        bool changed = on != standbyApplied;
        if (changed)
        {
            standbyApplied = on;
            backdrop.Visibility = area.Visibility = controlsHost.Visibility = on ? Visibility.Hidden : Visibility.Visible;
            caption.Visibility = on ? Visibility.Hidden : captionRow.Height.Value > 0 ? Visibility.Visible : Visibility.Collapsed;
            standby.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        }
        if (on && (changed || standbyPictureDrawn != Model.StandbyPicture))
        {
            standbyPictureDrawn = Model.StandbyPicture;
            standby.ShowPicture(standbyPictureDrawn is { } name ? Controller.BackgroundImage(name) : null,
                StageBuiltInBackgrounds.IsBuiltIn(standbyPictureDrawn));
        }
        if (!changed) return;
        if (on)
        {
            RebuildControls();
            controlsWindow?.ClosePopups();
            if (ContextMenu.IsOpen) ContextMenu.IsOpen = false;
            foreach (var edit in edits.Values)
            {
                if (edit.Element.ContextMenu.IsOpen) edit.Element.ContextMenu.IsOpen = false;
            }
            if (Mouse.Captured is DependencyObject captured && IsInside(captured, area)) Mouse.Capture(null);
        }
        SetControlsVisible(controlsVisible, animate: false);
    }

    /// <summary>Only moves pictures (while one is being dragged): no need to rebuild anything.</summary>
    private void Reposition()
    {
        if (closed) return;
        var (width, height) = AreaSize;
        foreach (var entry in Model.PlacedItems(width, height))
        {
            if (views.TryGetValue(entry.Id, out var view)) view.Place(entry.Rect);
            if (edits.TryGetValue(entry.Id, out var edit)) edit.Place(entry.Rect);
        }
    }

    private void DrawBackdrop()
    {
        var background = Model.Background;
        Brush fill = Themes.StageBackground();
        if (background?.Color is { } hex && StageColor.Components(hex) is { } parts)
        {
            fill = Themes.Frozen(Color.FromRgb((byte)Math.Round(parts.Red * 255), (byte)Math.Round(parts.Green * 255), (byte)Math.Round(parts.Blue * 255)));
        }
        backdrop.Background = fill;
        var image = background?.Image is { } name ? Controller.BackgroundImage(name) : null;
        if (backdropImage.Source != image) backdropImage.Source = image;
    }

    /// <summary>The outlines and handles over the pictures, while editing the layout.</summary>
    private void DrawEditing(IReadOnlyList<StagePlacedItem> placed)
    {
        bool editing = Model.IsEditing;
        editLayer.Visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        if (!editing)
        {
            if (edits.Count > 0)
            {
                editLayer.Children.Clear();
                edits.Clear();
            }
            return;
        }
        var live = new HashSet<Guid>();
        for (int index = 0; index < placed.Count; index++)
        {
            var entry = placed[index];
            live.Add(entry.Id);
            // Reused by item, so one that's being dragged isn't pulled out from under the pointer when the
            // Stage reports a change (the first drag turns an automatic layout into a free one).
            if (!edits.TryGetValue(entry.Id, out var edit))
            {
                edit = new EditItem(this, entry.Id);
                edits[entry.Id] = edit;
                editLayer.Children.Add(edit.Element);
            }
            edit.Update(entry.Item);
            edit.Place(entry.Rect);
            Panel.SetZIndex(edit.Element, index);
        }
        foreach (var id in edits.Keys.Where(id => !live.Contains(id)).ToList())
        {
            editLayer.Children.Remove(edits[id].Element);
            edits.Remove(id);
        }
    }

    // MARK: Caption

    /// <summary>Sizes the caption bar to the window.</summary>
    private void SizeCaption()
    {
        double height = root.ActualHeight;
        double captionHeight = store.ShowsStageCaption ? Math.Min(64, Math.Max(34, height * 0.085)) : 0;
        if (Math.Abs(captionRow.Height.Value - captionHeight) > 0.5) captionRow.Height = new GridLength(captionHeight);
        caption.Visibility = Model.IsOnStandby ? Visibility.Hidden : captionHeight > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RebuildCaption(IReadOnlyList<StagePlacedItem> placed)
    {
        double height = captionRow.Height.Value;
        if (height <= 0)
        {
            captionBuiltFrom = "";
            caption.Child = null;
            return;
        }
        var names = placed.Select(entry => Controller.SlotFor(entry.Item)).OfType<Slot>().Select(slot => slot.PhoneName ?? slot.Name).ToList();
        string state = $"{Math.Round(height)}|{string.Join("|", names)}";
        if (state == captionBuiltFrom) return;
        captionBuiltFrom = state;
        caption.Child = Caption(height, names);
    }

    /// <summary>"Live demo · Tom's iPhone and Zebra HC50".</summary>
    private static UIElement Caption(double height, List<string> names)
    {
        var row = new DockPanel { Margin = new Thickness(height * 0.5, 0, height * 0.5, 0), VerticalAlignment = VerticalAlignment.Center };
        var bar = new Rectangle { Width = 4, Height = height * 0.5, RadiusX = 2, RadiusY = 2, Fill = Themes.RedBrush(), Margin = new Thickness(0, 0, height * 0.3, 0) };
        DockPanel.SetDock(bar, Dock.Left);
        row.Children.Add(bar);
        var title = new TextBlock { Text = "Live demo", FontWeight = FontWeights.Bold, FontSize = height * 0.36, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(title, Dock.Left);
        row.Children.Add(title);
        if (names.Count > 0)
        {
            string list = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
            row.Children.Add(new TextBlock
            {
                Text = $"· {list}",
                FontSize = height * 0.36,
                Opacity = 0.75,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(height * 0.3, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        return row;
    }

    // MARK: Empty state

    private void RebuildEmptyState()
    {
        string state = string.Join("|", store.Slots.Select(slot => $"{slot.Id},{slot.Name},{slot.State},{slot.IsPictureStuck}")) + $"|{store.StagePhones}";
        if (state == emptyBuiltFrom) return;
        emptyBuiltFrom = state;
        empty.Child = EmptyState();
    }

    /// <summary>The Stage before anything is on it: how to connect, slot by slot, and what else can go on it.
    /// The meeting may see this, so it reads as a friendly "about to start" screen.</summary>
    private UIElement EmptyState()
    {
        var stack = new StackPanel { Margin = new Thickness(16) };
        stack.Children.Add(new TextBlock { Text = "Ready for phones", FontSize = 28, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center });
        string howPhonesJoin = store.StagePhones == StagePhones.All
            ? "Each phone appears here as it connects. Move the mouse and use Add to put a window or a camera next to them."
            : "Phones appear here once you add them: move the mouse, then click a phone's chip or use Add, which also puts a window or a camera here.";
        stack.Children.Add(new TextBlock { Text = howPhonesJoin, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontSize = 15, Opacity = 0.7, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 560, Margin = new Thickness(0, 6, 0, 0) });
        var list = new StackPanel();
        foreach (var slot in store.Slots)
        {
            var row = new DockPanel { Margin = new Thickness(0, list.Children.Count == 0 ? 0 : 10, 0, 0) };
            var dot = new Ellipse { Width = 8, Height = 8, Fill = Themes.StatusBrush(slot.State, slot.IsPictureStuck), Margin = new Thickness(0, 6, 10, 0), VerticalAlignment = VerticalAlignment.Top };
            DockPanel.SetDock(dot, Dock.Left);
            row.Children.Add(dot);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = slot.Name, FontSize = 14, FontWeight = FontWeights.SemiBold });
            text.Children.Add(new TextBlock
            {
                Text = $"iPhone: Control Center › Screen Mirroring › “{slot.Name}”   ·   Android: Mirror Wall Cast",
                FontSize = 12,
                Opacity = 0.65,
                Margin = new Thickness(0, 2, 0, 0),
            });
            row.Children.Add(text);
            list.Children.Add(row);
        }
        var panel = Themes.Panel();
        stack.Children.Add(new Border
        {
            Child = list,
            Padding = new Thickness(16),
            Margin = new Thickness(0, 18, 0, 0),
            CornerRadius = new CornerRadius(12),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(115, panel.R, panel.G, panel.B)),
        });
        return stack;
    }

    // MARK: Controls

    private void ShowControls()
    {
        if (!controlsVisible) SetControlsVisible(true);
        ScheduleHide();
    }

    private void ScheduleHide()
    {
        hideTimer.Stop();
        hideTimer.Start();
    }

    /// <summary>The control bar shows while the pointer moves over the Stage, and stays while editing, unless
    /// it's in a window of its own.</summary>
    private void SetControlsVisible(bool visible, bool animate = true)
    {
        controlsVisible = visible;
        bool docked = !Controller.ControlsPoppedOut;
        Fade(controlsHost, docked && !Model.IsOnStandby && (visible || Model.IsEditing), animate);
        Fade(standby.EndButton, docked && Model.IsOnStandby && visible, animate);
    }

    private static void Fade(UIElement control, bool show, bool animate)
    {
        if (control.IsHitTestVisible == show) return;
        control.IsHitTestVisible = show;
        control.BeginAnimation(OpacityProperty, new DoubleAnimation(show ? 1 : 0,
            TimeSpan.FromSeconds(animate ? (show ? 0.15 : 0.4) : 0)));
    }

    private void RebuildControls()
    {
        if (Controller.ControlsPoppedOut || Model.IsOnStandby)
        {
            controls.ClosePopups();
            controlsHost.Children.Clear();
            controlsBuiltFrom = "";
            return;
        }
        string state = controls.ControlsState();
        if (state == controlsBuiltFrom) return;
        controlsBuiltFrom = state;
        controls.ClosePopups();
        controlsHost.Children.Clear();
        controlsHost.Children.Add(controls.Docked());
    }

    /// <summary>The control bar's own window is open while it's popped out and the Stage is open.</summary>
    private void UpdateControlsWindow()
    {
        if (Controller.ControlsPoppedOut)
        {
            if (controlsWindow != null || new WindowInteropHelper(this).Handle == IntPtr.Zero) return;
            var window = new StagePresenterWindow(this, store);
            controlsWindow = window;
            window.Closed += (_, _) =>
            {
                if (controlsWindow == window) controlsWindow = null;
                // Closed by hand: the control bar goes back onto the Stage.
                if (!window.ClosedWithStage && !App.Current.Quitting) Controller.SetControlsPoppedOut(false);
            };
            window.Show();
        }
        else if (controlsWindow is { } open)
        {
            controlsWindow = null;
            open.CloseWithStage();
        }
    }

    // MARK: Menu

    /// <summary>Right-click anywhere on the Stage that has no menu of its own.</summary>
    private IEnumerable<object> StageMenuItems()
    {
        yield return menus.Standby();
        if (!Model.IsOnStandby)
        {
            yield return Menus.Submenu("Add to Stage", menus.Add(), enabled: !Model.IsLocked);
            yield return Menus.Submenu("Layout", menus.Layout(), enabled: !Model.IsLocked);
            yield return Menus.Submenu("Scenes", menus.Scenes());
            yield return Menus.Submenu("Background", menus.Background());
        }
        yield return menus.StandbyScreen();
        if (!Model.IsOnStandby)
        {
            yield return Menus.Item(Model.IsEditing ? "Done Editing" : "Edit Layout", Model.ToggleEditing);
            yield return Menus.Item("Show Caption Bar", () => store.SetShowsStageCaption(!store.ShowsStageCaption), isChecked: store.ShowsStageCaption);
        }
        yield return menus.PresenterView();
        if (!Model.IsOnStandby)
        {
            yield return new Separator();
            yield return Menus.Submenu("Phones on Stage", menus.PhonesOnStage());
            yield return new Separator();
        }
        yield return Menus.Item("Show Wall", MainWindow.ShowMain);
        yield return Menus.Item("Close Stage", Close);
    }

    // MARK: One picture on the Stage

    /// <summary>
    /// What one item shows: a phone, a window or a camera, or a placeholder saying what's missing. Kept
    /// from one drawing to the next, so a picture isn't rebuilt each time something changes.
    /// </summary>
    private sealed class ItemView
    {
        private readonly StageWindow stage;
        private StageItem item = null!;
        private string mode = "";
        private Image? picture;
        private Border? notice;
        private Grid? screen;
        private PhoneBezelFrame? bezelFrame;
        private Slot? slot;

        public ItemView(StageWindow stage) => this.stage = stage;

        /// <summary>The picture, where the Stage puts it.</summary>
        public Grid Element { get; } = new();

        private StageController Controller => stage.Controller;

        public void Update(StagePlacedItem entry)
        {
            item = entry.Item;
            switch (item.Kind)
            {
                case StageSourceKind.Phone:
                    UpdatePhone();
                    break;
                case StageSourceKind.Window:
                    UpdateWindow();
                    break;
                default:
                    UpdateCamera();
                    break;
            }
        }

        private void Show(string key, Func<UIElement> build)
        {
            if (key == mode) return;
            mode = key;
            picture = null;
            notice = null;
            screen = null;
            bezelFrame = null;
            slot = null;
            Element.Clip = null;
            Element.Children.Clear();
            Element.Children.Add(build());
        }

        // MARK: Phone

        private void UpdatePhone()
        {
            if (Controller.SlotFor(item) is not { } phone)
            {
                Show($"phone-missing:{item.DisplayName}", () => Placeholder(Glyphs.Phone, item.DisplayName, "Waiting for a phone to mirror to it"));
                return;
            }
            if (mode != $"phone:{phone.Id}")
            {
                Show($"phone:{phone.Id}", () =>
                {
                    screen = new Grid { Background = Brushes.Black };
                    picture = new Image { Stretch = Stretch.Uniform };
                    RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
                    screen.Children.Add(picture);
                    bezelFrame = new PhoneBezelFrame();
                    return screen;
                });
                slot = phone;
            }
            if (screen == null || picture == null || bezelFrame == null) return;
            if (phone.ShowsBezel)
            {
                var shape = StageController.PictureShape(phone);
                bezelFrame.Update(phone.Bezel(shape), shape);
                if (bezelFrame.Content != screen)
                {
                    Element.Children.Clear();
                    screen.Clip = null;
                    bezelFrame.Content = screen;
                    Element.Children.Add(bezelFrame);
                }
            }
            else if (!Element.Children.Contains(screen))
            {
                Element.Children.Clear();
                bezelFrame.Content = null;
                Element.Children.Add(screen);
            }
            if (picture.Source != phone.Renderer.Bitmap) picture.Source = phone.Renderer.Bitmap;
        }

        // MARK: Window

        private void UpdateWindow()
        {
            var source = Controller.WindowSource(item);
            if (source == null)
            {
                if (Controller.RememberedFor(item) is { } remembered)
                {
                    string what = remembered.Program == RememberedWindow.ScreenProgram
                        ? "Looking for this screen. It comes back here by itself when it's connected."
                        : $"Looking for this window. When {remembered.ProgramName ?? remembered.Program} has one like it open, it comes back here by itself.";
                    Show($"window-looking:{item.DisplayName}", () => Placeholder(Glyphs.Window, item.DisplayName, what, "Choose Window…",
                        () => Controller.ChooseWindow(item, stage)));
                }
                else
                {
                    Show($"window-missing:{item.DisplayName}", () => Placeholder(Glyphs.Window, item.DisplayName,
                        "Choose the window to show here.", "Choose Window…",
                        () => Controller.ChooseWindow(item, stage)));
                }
            }
            else if (source.State == StageSourceState.Stopped)
            {
                string reason = source.StoppedReason ?? "This window isn't being captured any more.";
                Show($"window-stopped:{item.DisplayName}:{reason}", () => Placeholder(Glyphs.Window, item.DisplayName, reason, "Choose Another Window…",
                    () => Controller.ChooseWindow(item, stage)));
            }
            else
            {
                ShowPicture("window", source);
            }
        }

        // MARK: Camera

        private void UpdateCamera()
        {
            var source = Controller.CameraSource(item);
            if (source == null)
            {
                Show($"camera-starting:{item.DisplayName}", () => Placeholder(Glyphs.Video, item.DisplayName, "Starting…"));
                return;
            }
            switch (source.State)
            {
                case StageSourceState.Live:
                    ShowPicture("camera", source);
                    break;
                case StageSourceState.Starting:
                    Show($"camera-starting:{item.DisplayName}", () => Placeholder(Glyphs.Video, item.DisplayName, "Starting the camera…"));
                    break;
                case StageSourceState.NoPermission:
                    Show($"camera-permission:{item.DisplayName}", () => Placeholder(Glyphs.Video, item.DisplayName,
                        "Camera access is off for Mirror Wall. Turn it on in Settings › Privacy & security › Camera, under “Let desktop apps access your camera”.",
                        "Open Camera Settings", OpenCameraSettings));
                    break;
                default:
                    Show($"camera-missing:{item.DisplayName}", () => Placeholder(Glyphs.Video, item.DisplayName, "This camera isn't plugged in, or another app has it."));
                    break;
            }
        }

        private static void OpenCameraSettings()
        {
            try { Process.Start(new ProcessStartInfo("ms-settings:privacy-webcam") { UseShellExecute = true }); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        }

        // MARK: A window's or camera's picture

        private void ShowPicture(string kind, StagePictureSource source)
        {
            Show($"{kind}-picture", () =>
            {
                picture = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
                var grid = new Grid { Background = Brushes.Black, Children = { picture } };
                if (kind == "window")
                {
                    // Windows doesn't draw a minimized window, so its picture stops; this says why.
                    notice = new Border
                    {
                        Background = new SolidColorBrush(Color.FromArgb(205, 0, 0, 0)),
                        CornerRadius = new CornerRadius(8),
                        Padding = new Thickness(12, 7, 12, 7),
                        Margin = new Thickness(12),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        Visibility = Visibility.Collapsed,
                        IsHitTestVisible = false,
                        Child = new TextBlock
                        {
                            Text = "Minimized. Restore it to update.",
                            Foreground = Brushes.White,
                            FontSize = 13,
                            FontWeight = FontWeights.SemiBold,
                            TextWrapping = TextWrapping.Wrap,
                            TextAlignment = TextAlignment.Center,
                        },
                    };
                    grid.Children.Add(notice);
                }
                return grid;
            });
            if (picture != null && picture.Source != source.Bitmap) picture.Source = source.Bitmap;
            if (notice != null)
            {
                notice.Visibility = source is StageWindowSource { IsMinimized: true } ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        // MARK: Placing

        public void Place(StageRect rect)
        {
            Canvas.SetLeft(Element, rect.X);
            Canvas.SetTop(Element, rect.Y);
            if (Element.Width != rect.Width) Element.Width = rect.Width;
            if (Element.Height != rect.Height) Element.Height = rect.Height;
            if (item == null) return;

            bool isPicture = mode.EndsWith("-picture", StringComparison.Ordinal);
            if (isPicture && picture != null)
            {
                // Turned a quarter turn: the picture is laid out in the turned shape and rotated to fit.
                int turns = item.QuarterTurns;
                bool sideways = turns % 2 == 1;
                picture.Width = sideways ? rect.Height : double.NaN;
                picture.Height = sideways ? rect.Width : double.NaN;
                picture.RenderTransformOrigin = new Point(0.5, 0.5);
                picture.RenderTransform = turns == 0 ? Transform.Identity : new RotateTransform(90 * turns);
            }
            if (isPicture && item.Kind == StageSourceKind.Window)
            {
                Element.Clip = new RectangleGeometry(new Rect(0, 0, rect.Width, rect.Height), 6, 6);
            }
            else if (mode.StartsWith("phone:", StringComparison.Ordinal) && slot is { ShowsBezel: false } && screen != null)
            {
                // Without a frame, the picture gets slightly rounded corners, like a phone's screen.
                double radius = Math.Min(rect.Width, rect.Height) * 0.04;
                screen.Clip = new RectangleGeometry(new Rect(0, 0, rect.Width, rect.Height), radius, radius);
            }
            else if (!mode.StartsWith("phone:", StringComparison.Ordinal))
            {
                Element.Clip = null;
            }
        }

        /// <summary>A dashed box standing where a picture will be, saying why it isn't there yet.</summary>
        private static UIElement Placeholder(string glyph, string title, string detail, string? buttonTitle = null, Action? action = null)
        {
            var panel = Themes.Panel();
            var stack = new StackPanel { Width = 260, Margin = new Thickness(14) };
            stack.Children.Add(new TextBlock
            {
                FontFamily = (FontFamily)Application.Current.Resources["Icons"],
                Text = glyph,
                FontSize = 26,
                Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center,
            });
            stack.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.White,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = 44,
                Margin = new Thickness(0, 8, 0, 0),
            });
            stack.Children.Add(new TextBlock
            {
                Text = detail,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(179, 255, 255, 255)),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0),
            });
            if (buttonTitle != null && action != null)
            {
                var button = new Button { Content = buttonTitle, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
                button.Click += (_, _) => action();
                stack.Children.Add(button);
            }
            var grid = new Grid();
            grid.Children.Add(new Rectangle
            {
                Fill = new SolidColorBrush(Color.FromArgb(140, panel.R, panel.G, panel.B)),
                Stroke = new SolidColorBrush(Color.FromArgb(56, 255, 255, 255)),
                StrokeThickness = 1,
                StrokeDashArray = [6, 5],
                RadiusX = 12,
                RadiusY = 12,
                Margin = new Thickness(1),
            });
            // Shrinks to fit a small picture, but never grows.
            grid.Children.Add(new Viewbox { Child = stack, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly });
            return grid;
        }
    }

    // MARK: Editing the layout

    /// <summary>
    /// An outline over a picture while editing, to drag it, with a handle at each corner to resize it.
    /// Moving or resizing one turns an automatic layout into a free one first, keeping every picture
    /// where it is. A press that doesn't move just selects.
    /// </summary>
    private sealed class EditItem
    {
        private static readonly Brush Accent = Themes.Frozen(Color.FromRgb(0x3B, 0x9B, 0xFF));
        private const double HandleSize = 14;
        private const double GrabSize = 34;

        private readonly StageWindow stage;
        private readonly Guid id;
        private readonly Rectangle outline = new() { IsHitTestVisible = false, Fill = Brushes.Transparent, StrokeThickness = 1 };
        private readonly TextBlock label = new() { FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly Dictionary<StageCorner, Ellipse> dots = new();
        private StageRect rect;
        private Point pressed;
        private StageRect? startRect;
        private StageCorner? corner;
        private bool moved;

        public EditItem(StageWindow stage, Guid id)
        {
            this.stage = stage;
            this.id = id;
            Element = new Grid { Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
            Element.Children.Add(outline);
            Element.Children.Add(new Border
            {
                Child = label,
                Background = new SolidColorBrush(Color.FromArgb(166, 0, 0, 0)),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(6),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                MaxWidth = 240,
                IsHitTestVisible = false,
            });
            foreach (var each in Enum.GetValues<StageCorner>()) Element.Children.Add(Handle(each));
            Element.MouseLeftButtonDown += BeginMove;
            Element.MouseMove += ContinueMove;
            Element.MouseLeftButtonUp += (_, _) => Finish(Element);
            Element.LostMouseCapture += (_, _) => Finish(null);
            Element.MouseRightButtonDown += (_, _) => Model.Select(id);
            Element.ContextMenu = Menus.Context(() =>
                Model.Arrangement.Items.FirstOrDefault(item => item.Id == id) is { } item ? stage.menus.Item(item) : []);
        }

        public Grid Element { get; }

        private StageModel Model => stage.Model;

        public void Update(StageItem item) => label.Text = item.ChipName;

        public void Place(StageRect newRect)
        {
            rect = newRect;
            Canvas.SetLeft(Element, rect.X);
            Canvas.SetTop(Element, rect.Y);
            Element.Width = rect.Width;
            Element.Height = rect.Height;
            bool selected = Model.SelectedId == id;
            outline.Stroke = selected ? Accent : Themes.Frozen(Color.FromArgb(153, 255, 255, 255));
            outline.StrokeThickness = selected ? 2 : 1;
            outline.StrokeDashArray = selected ? [] : [6, 4];
            foreach (var dot in dots.Values)
            {
                dot.Fill = selected ? Accent : Brushes.White;
                dot.Stroke = selected ? Brushes.White : Themes.Frozen(Color.FromArgb(128, 0, 0, 0));
            }
        }

        /// <summary>The dot drawn at a corner, and the square inside the corner that grabs it: big, and inside
        /// the picture, so one click is enough.</summary>
        private UIElement Handle(StageCorner each)
        {
            bool left = each.IsLeft();
            bool top = each.IsTop();
            var dot = new Ellipse { Width = HandleSize, Height = HandleSize, StrokeThickness = 2, IsHitTestVisible = false };
            dot.HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            dot.VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;
            double outward = -HandleSize / 3;
            dot.Margin = new Thickness(left ? outward : 0, top ? outward : 0, left ? 0 : outward, top ? 0 : outward);
            dots[each] = dot;
            var grab = new Grid
            {
                Width = GrabSize,
                Height = GrabSize,
                Background = Brushes.Transparent,
                HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                Cursor = left == top ? Cursors.SizeNWSE : Cursors.SizeNESW,
            };
            // The dot lives in the grab square so they move together.
            grab.Children.Add(dot);
            grab.MouseLeftButtonDown += (_, e) => BeginResize(each, grab, e);
            grab.MouseMove += (_, e) => ContinueResize(grab, e);
            grab.MouseLeftButtonUp += (_, _) => Finish(grab);
            grab.LostMouseCapture += (_, _) => Finish(null);
            return grab;
        }

        // MARK: Moving

        private void BeginMove(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
            Model.Select(id);
            if (Model.IsLocked) return;
            pressed = e.GetPosition(stage.editLayer);
            startRect = rect;
            corner = null;
            moved = false;
            Element.CaptureMouse();
        }

        private void ContinueMove(object sender, MouseEventArgs e)
        {
            if (!Element.IsMouseCaptured || corner != null || startRect is not { } start) return;
            var point = e.GetPosition(stage.editLayer);
            double dx = point.X - pressed.X;
            double dy = point.Y - pressed.Y;
            if (!moved)
            {
                if (Math.Abs(dx) < 3 && Math.Abs(dy) < 3) return;
                moved = true;
                BeginFree();
            }
            var bounds = stage.AreaBounds;
            var target = start.OffsetBy(dx, dy).Clamped(bounds);
            // Edges and middles line up with the Stage's and the other pictures', when close.
            var xTargets = new List<double> { 0, bounds.MidX, bounds.MaxX };
            var yTargets = new List<double> { 0, bounds.MidY, bounds.MaxY };
            foreach (var other in stage.edits.Values.Where(edit => edit.id != id))
            {
                xTargets.AddRange([other.rect.X, other.rect.MidX, other.rect.MaxX]);
                yTargets.AddRange([other.rect.Y, other.rect.MidY, other.rect.MaxY]);
            }
            var snap = MirrorWall.Core.Stage.SnapOffset(target, xTargets, yTargets, 8);
            target = target.OffsetBy(snap.Dx, snap.Dy).Clamped(bounds);
            Model.SetPicture(id, target, bounds.Width, bounds.Height);
        }

        // MARK: Resizing

        private void BeginResize(StageCorner which, Grid grab, MouseButtonEventArgs e)
        {
            e.Handled = true;
            Model.Select(id);
            if (Model.IsLocked) return;
            pressed = e.GetPosition(stage.editLayer);
            startRect = rect;
            corner = which;
            moved = false;
            grab.CaptureMouse();
        }

        private void ContinueResize(Grid grab, MouseEventArgs e)
        {
            if (!grab.IsMouseCaptured || corner is not { } which || startRect is not { } start) return;
            var point = e.GetPosition(stage.editLayer);
            if (!moved)
            {
                moved = true;
                BeginFree();
            }
            var bounds = stage.AreaBounds;
            var resized = start.Resizing(which, point.X - pressed.X, point.Y - pressed.Y, 60, bounds);
            Model.SetPicture(id, resized, bounds.Width, bounds.Height);
        }

        private void BeginFree()
        {
            var (width, height) = stage.AreaSize;
            Model.BeginFreeArrangement(width, height);
        }

        /// <summary>The button came up (or the capture was lost): keep what was done.</summary>
        private void Finish(UIElement? capturing)
        {
            if (startRect == null) return;
            bool changed = moved;
            startRect = null;
            corner = null;
            moved = false;
            capturing?.ReleaseMouseCapture();
            if (changed) Model.CommitChange();
        }
    }
}

/// <summary>
/// The Stage's control bar in a small floating window of its own, so scenes can be switched without the
/// people watching the Stage seeing the controls. It's kept out of screen sharing and recordings where
/// Windows allows it. Closing it puts the control bar back on the Stage.
/// </summary>
internal sealed class StagePresenterWindow : Window
{
    private readonly StageControls controls;
    private readonly Window stage;
    private readonly StageController controller;
    private string builtFrom = "";
    private double sceneOffset;

    public StagePresenterWindow(Window stage, SlotStore store)
    {
        this.stage = stage;
        controller = store.Stage;
        var menus = new StageMenus(store, () => this);
        menus.BindStandbyShortcut(this);
        controls = new StageControls(store, menus, () => this, presenter: true);
        Title = "Presenter View";
        Topmost = true;
        ShowActivated = false;
        Icon = Application.Current.MainWindow?.Icon;
        WindowStyle = WindowStyle.ToolWindow;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = false;
        SizeToContent = SizeToContent.Height;
        Width = 440;
        MinWidth = 300;
        Background = new SolidColorBrush(Themes.Panel());
        Foreground = Brushes.White;
        UseLayoutRounding = true;
        Rebuild();

        var saved = Settings.Current.StageControlsPosition;
        if (saved is [double left, double top] && StageWindow.OnSomeScreen(left, top))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Loaded += (_, _) => PlaceNearStage();
        }
        SourceInitialized += (_, _) => Native.ExcludeFromCapture(new WindowInteropHelper(this).Handle);
        IsVisibleChanged += (_, _) => WatchSources();
        StateChanged += (_, _) => WatchSources();
        Closed += (_, _) =>
        {
            controller.SetPresenterVisible(false);
            ClosePopups();
        };
        LocationChanged += (_, _) =>
        {
            if (IsLoaded && WindowState == WindowState.Normal) Settings.Current.StageControlsPosition = [Left, Top];
        };
    }

    /// <summary>True when this closed because the Stage did (or the control bar went back onto it), not
    /// because the person closed it.</summary>
    public bool ClosedWithStage { get; private set; }

    public void CloseWithStage()
    {
        ClosedWithStage = true;
        Close();
    }

    public void ClosePopups() => controls.ClosePopups();

    /// <summary>Dialogs opened by the Presenter View have their own window handles.</summary>
    public static void SetDialogCaptureExclusion(Window window)
    {
        void Exclude() => Native.ExcludeFromCapture(new WindowInteropHelper(window).Handle, window.Owner is StagePresenterWindow);
        if (new WindowInteropHelper(window).Handle == IntPtr.Zero) window.SourceInitialized += (_, _) => Exclude();
        else Exclude();
    }

    public void Rebuild()
    {
        var readiness = controller.Model.Scenes.Select(controller.Readiness).ToList();
        string state = controls.ControlsState(readiness);
        if (state == builtFrom) return;
        builtFrom = state;
        if (controls.SceneList is { IsLoaded: true } list) sceneOffset = list.VerticalOffset;
        ClosePopups();
        Content = controls.Panel(readiness, sceneOffset);
    }

    private void WatchSources() => controller.SetPresenterVisible(IsVisible && WindowState != WindowState.Minimized);

    /// <summary>The first time: just above the Stage's top left corner, or inside it if there's no room above.</summary>
    private void PlaceNearStage()
    {
        var corner = stage.WindowState == WindowState.Minimized ? stage.RestoreBounds.TopLeft : new Point(stage.Left, stage.Top);
        double left = corner.X + 20;
        double top = corner.Y - ActualHeight - 8;
        if (top < SystemParameters.WorkArea.Top) top = corner.Y + 40;
        Left = Math.Max(SystemParameters.WorkArea.Left, left);
        Top = top;
    }
}
