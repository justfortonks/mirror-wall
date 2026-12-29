using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using MirrorWall.Core;

namespace MirrorWall;

// File › Send a Window to OBS (Spout): any window, such as Remote Desktop, a browser or a game, goes to OBS as
// a Spout feed ("[Mirror Wall] <window name>" in a Spout2 Capture source), by capturing just that window
// with Windows' own screen capture. The window is picked in Mirror Wall's own window list
// (WindowPickerWindow.cs). The Mac app's WindowFeed.swift.
//
// Windows only sends a picture when the window's contents change, and a minimized window doesn't change at
// all, so a window has to stay open for its feed to move: behind other windows or on another screen is fine.
// Each feed says whether pictures are arriving in the list, and how fast.

/// <summary>
/// %LOCALAPPDATA%\Mirror Wall\Logs\window-feeds.log: what each feed's pictures did, so a window that freezes
/// can be explained afterwards. The log before the last launch is window-feeds.previous.log.
/// </summary>
internal static class WindowFeedLog
{
    private static readonly object Gate = new();
    private static StreamWriter? writer;
    private static bool tried;

    public static void Write(string message)
    {
        lock (Gate)
        {
            try
            {
                if (!tried)
                {
                    tried = true;
                    writer = Open();
                    if (writer != null) writer.AutoFlush = true;
                }
                writer?.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static StreamWriter Open()
    {
        Directory.CreateDirectory(AppPaths.Logs);
        string path = System.IO.Path.Combine(AppPaths.Logs, "window-feeds.log");
        string previous = System.IO.Path.Combine(AppPaths.Logs, "window-feeds.previous.log");
        if (File.Exists(path))
        {
            File.Delete(previous);
            File.Move(path, previous);
        }
        // Shared, so Collect Logs… can read it while it's open.
        return new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite));
    }
}

/// <summary>How one window's feed is doing, as "Windows Sent to OBS" shows it.</summary>
internal enum WindowFeedKind
{
    Starting,
    /// <summary>New pictures are arriving.</summary>
    Live,
    /// <summary>Windows has sent nothing for a while: the window isn't changing, or it's minimized.</summary>
    Quiet,
    /// <summary>The capture ended, with the reason.</summary>
    Stopped,
}

/// <summary>
/// One window going to OBS: its capture and its Spout feed, and how they're doing. Pictures go straight from
/// the capture to Spout; they're only drawn here, for the list's thumbnail, while the list is showing.
/// </summary>
internal sealed class WindowFeed : Observable
{
    /// <summary>What OBS's list shows before the window's name.</summary>
    public const string Prefix = "[Mirror Wall] ";

    private readonly StageWindowSource source;
    private readonly SpoutFeed spout;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string name;
    private WindowFeedKind kind = WindowFeedKind.Starting;
    private string statusText = "Starting…";
    private (int Width, int Height) pixelSize;
    private bool showsPointer;
    private bool spoutReady;
    private bool closed;
    private long lastTick = Stopwatch.GetTimestamp();
    private long lastActivity = Stopwatch.GetTimestamp();
    // Written on the capturing thread.
    private int frames;
    private long width;
    private long height;

    public WindowFeed(PickedWindow picked, string name, SpoutFeed spout)
    {
        this.name = name;
        this.spout = spout;
        AppTitle = picked.Window.DisplayName;
        source = new StageWindowSource(picked.Item, name, picked.Window) { LogPrefix = "feed: " };
        source.OnPicture = OnPicture;
        // Nothing is drawn until the list is showing.
        source.DrawsPicture = false;
        source.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StagePictureSource.Bitmap)) Changed(nameof(Preview));
        };
        timer.Tick += (_, _) => Tick();
    }

    public Guid Id { get; } = Guid.NewGuid();

    /// <summary>The name OBS lists the feed under, after <see cref="Prefix"/>.</summary>
    public string Name => name;

    /// <summary>The window's title when it was picked, for the list.</summary>
    public string AppTitle { get; }

    public WindowFeedKind Kind
    {
        get => kind;
        private set => Set(ref kind, value);
    }

    public string StatusText
    {
        get => statusText;
        private set => Set(ref statusText, value);
    }

    /// <summary>The picture's size in pixels, once one has arrived.</summary>
    public (int Width, int Height) PixelSize
    {
        get => pixelSize;
        private set => Set(ref pixelSize, value);
    }

    public bool IsStopped => kind == WindowFeedKind.Stopped;

    /// <summary>The newest picture, for the list's thumbnail, while <see cref="WantsPreview"/>.</summary>
    public WriteableBitmap? Preview => source.Bitmap;

    /// <summary>Whether the pointer is in the picture, when it's over the window. On by default.</summary>
    public bool ShowsPointer
    {
        get => showsPointer;
        set
        {
            if (!Set(ref showsPointer, value)) return;
            source.ShowsPointer = value;
        }
    }

    /// <summary>The list is showing, so the pictures are drawn for its thumbnails.</summary>
    public bool WantsPreview
    {
        set => source.DrawsPicture = value;
    }

    public void Start()
    {
        WindowFeedLog.Write($"sending \"{name}\" (window \"{AppTitle}\")");
        lastTick = lastActivity = Stopwatch.GetTimestamp();
        source.Start();
        timer.Start();
        // Starting can fail on the spot, which says why in the status.
        Tick();
    }

    public void SpoutStarted(string? error, Window owner)
    {
        if (closed) return;
        if (error == null)
        {
            spoutReady = true;
            ObsSpoutPlugin.CheckWhenFeedTurnedOn(owner);
            return;
        }
        StatusText = $"Couldn't start a Spout feed. {error.ReplaceLineEndings(" ")}";
        Kind = WindowFeedKind.Stopped;
        WindowFeedLog.Write($"\"{name}\": {StatusText}");
        ShutDown();
    }

    /// <summary>Stops the feed: OBS's source loses it.</summary>
    public void Stop()
    {
        if (closed) return;
        WindowFeedLog.Write($"stopped sending \"{name}\"");
        ShutDown();
    }

    private void ShutDown()
    {
        if (closed) return;
        closed = true;
        timer.Stop();
        source.OnPicture = null;
        source.Stop();
        spout.Stop();
    }

    /// <summary>Renames the feed in OBS's list. A source in OBS set to the old name loses it.</summary>
    public void Rename(string newName)
    {
        string trimmed = newName.Trim();
        if (trimmed.Length == 0 || trimmed == name || closed) return;
        WindowFeedLog.Write($"renamed \"{name}\" to \"{trimmed}\"");
        name = trimmed;
        spout.Name = Prefix + trimmed;
        Changed(nameof(Name));
    }

    /// <summary>A picture from the capture, on its own thread: on to OBS, and counted.</summary>
    private void OnPicture(Picture picture)
    {
        spout.Publish(picture);
        Interlocked.Increment(ref frames);
        Interlocked.Exchange(ref width, picture.Width);
        Interlocked.Exchange(ref height, picture.Height);
    }

    /// <summary>Once a second: works out how the feed is doing.</summary>
    private void Tick()
    {
        if (closed) return;
        long now = Stopwatch.GetTimestamp();
        double elapsed = Math.Max(0.1, (now - lastTick) / (double)Stopwatch.Frequency);
        lastTick = now;
        int count = Interlocked.Exchange(ref frames, 0);
        var size = ((int)Interlocked.Read(ref width), (int)Interlocked.Read(ref height));
        if (count > 0) lastActivity = now;

        WindowFeedKind newKind = kind;
        string newText = statusText;
        if (source.State == StageSourceState.Stopped)
        {
            newKind = WindowFeedKind.Stopped;
            newText = source.StoppedReason ?? "This window isn't being captured any more.";
        }
        else if (!spoutReady) return;
        else if (count > 0)
        {
            newKind = WindowFeedKind.Live;
            newText = $"Live · {(int)Math.Round(count / elapsed)} frames a second";
        }
        else
        {
            double quiet = (now - lastActivity) / (double)Stopwatch.Frequency;
            if (source.IsMinimized)
            {
                newKind = WindowFeedKind.Quiet;
                newText = "The window is minimized: restore it to update";
            }
            else if (quiet >= 2)
            {
                newKind = WindowFeedKind.Quiet;
                newText = $"Nothing new for {(int)quiet} s: the window isn't changing, or it's minimized";
            }
        }
        // A rising count of seconds isn't a change worth a log line.
        if (newKind != kind || newKind == WindowFeedKind.Stopped && newText != statusText)
        {
            WindowFeedLog.Write($"\"{name}\": {newText} ({count} new pictures in the last {elapsed:0.0} s)");
        }
        Kind = newKind;
        StatusText = newText;
        if (size.Item1 > 0 && size != PixelSize) PixelSize = size;

        if (newKind == WindowFeedKind.Stopped) ShutDown();
    }
}

/// <summary>
/// Every window being sent to OBS, and the picker that adds more. Feeds end when Mirror Wall quits and
/// aren't brought back at the next launch (the Stage's windows are).
/// </summary>
internal sealed class WindowFeedStore : Observable
{
    public ObservableCollection<WindowFeed> Feeds { get; } = new();

    private WindowFeedsWindow? listWindow;
    private bool picking;

    /// <summary>Opens Mirror Wall's window list. The chosen window starts going to OBS. With
    /// <paramref name="replacing"/>, it takes over that feed's name (for a window that was closed).</summary>
    public async void Pick(Window owner, WindowFeed? replacing = null)
    {
        if (!SpoutFeed.IsAvailable || picking) return;
        picking = true;
        try
        {
            var picked = await WindowPicker.PickAsync(owner);
            if (picked == null) return;
            string wanted = replacing?.Name ?? WindowFeedName.Make(null, picked.Window.DisplayName);
            if (replacing != null) Remove(replacing);
            string name = WindowFeedName.Unique(wanted, Feeds.Select(feed => feed.Name).ToList());
            WindowFeed? feed = null;
            var spout = SpoutFeed.Create(WindowFeed.Prefix + name, (_, error) => feed?.SpoutStarted(error, owner));
            if (spout == null)
            {
                MessageBox.Show(owner.IsVisible ? owner : null!, "Mirror Wall couldn't start a Spout feed. This copy may have been built without Spout, which OBS needs to receive windows.",
                    "Send a Window to OBS", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            feed = new WindowFeed(picked, name, spout) { WantsPreview = listWindow is { IsVisible: true } };
            Feeds.Add(feed);
            feed.Start();
            ShowList(owner);
        }
        finally
        {
            picking = false;
        }
    }

    /// <summary>Stops sending a window and takes it off the list.</summary>
    public void Remove(WindowFeed feed)
    {
        feed.Stop();
        Feeds.Remove(feed);
    }

    public void StopAll()
    {
        foreach (var feed in Feeds.ToList()) feed.Stop();
        Feeds.Clear();
    }

    public void ShowList(Window? owner)
    {
        if (listWindow == null)
        {
            var window = new WindowFeedsWindow(this);
            listWindow = window;
            window.Closed += (_, _) =>
            {
                if (listWindow == window) listWindow = null;
                foreach (var feed in Feeds) feed.WantsPreview = false;
            };
            window.Show();
        }
        if (listWindow.WindowState == WindowState.Minimized) listWindow.WindowState = WindowState.Normal;
        listWindow.Activate();
    }
}

/// <summary>The "Windows Sent to OBS" window: a row per feed, with its thumbnail, name in OBS and status.</summary>
internal sealed class WindowFeedsWindow : Window
{
    private readonly WindowFeedStore store;
    private readonly StackPanel rows = new();
    private readonly TextBlock emptyText = new();
    private readonly Border empty = new();
    private readonly Dictionary<WindowFeed, WindowFeedRow> built = new();

    public WindowFeedsWindow(WindowFeedStore store)
    {
        this.store = store;
        Title = "Windows Sent to OBS";
        Icon = Application.Current.MainWindow?.Icon;
        Width = 600;
        Height = 440;
        MinWidth = 520;
        MinHeight = 300;
        ShowInTaskbar = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var footer = new DockPanel { Margin = new Thickness(12) };
        var send = new Button { Content = "Send a Window…", Padding = new Thickness(14, 4, 14, 4), VerticalAlignment = VerticalAlignment.Center };
        send.Click += (_, _) => store.Pick(this);
        DockPanel.SetDock(send, Dock.Right);
        footer.Children.Add(send);
        footer.Children.Add(new TextBlock
        {
            Text = "Keep a window open to keep its picture moving: Windows stops updating it once it's minimized.",
            FontSize = 11,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        });

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, MaxWidth = 400, Margin = new Thickness(16) };
        stack.Children.Add(new TextBlock { Text = "No windows are going to OBS", FontSize = 16, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
        emptyText.Text = "Pick any window, such as Remote Desktop, a browser or a game. In OBS, add a Spout2 Capture source and choose “[Mirror Wall]” and the window's name.";
        emptyText.TextWrapping = TextWrapping.Wrap;
        emptyText.TextAlignment = TextAlignment.Center;
        emptyText.Opacity = 0.7;
        emptyText.Margin = new Thickness(0, 8, 0, 0);
        stack.Children.Add(emptyText);
        empty.Child = stack;

        var body = new Grid();
        body.Children.Add(empty);
        body.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = rows });
        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        var line = new Separator { Margin = new Thickness(0) };
        DockPanel.SetDock(line, Dock.Bottom);
        root.Children.Add(line);
        root.Children.Add(body);
        Content = root;

        store.Feeds.CollectionChanged += FeedsChanged;
        Closed += (_, _) =>
        {
            store.Feeds.CollectionChanged -= FeedsChanged;
            foreach (var row in built.Values) row.Detach();
        };
        IsVisibleChanged += (_, _) => UpdatePreviews();
        StateChanged += (_, _) => UpdatePreviews();
        Rebuild();
    }

    private void FeedsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    private void UpdatePreviews()
    {
        bool wanted = IsVisible && WindowState != WindowState.Minimized;
        foreach (var feed in store.Feeds) feed.WantsPreview = wanted;
    }

    private void Rebuild()
    {
        foreach (var feed in built.Keys.Where(feed => !store.Feeds.Contains(feed)).ToList())
        {
            built[feed].Detach();
            rows.Children.Remove(built[feed]);
            built.Remove(feed);
        }
        foreach (var feed in store.Feeds)
        {
            if (built.ContainsKey(feed)) continue;
            var row = new WindowFeedRow(feed, store, this);
            built[feed] = row;
            rows.Children.Add(row);
        }
        empty.Visibility = store.Feeds.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdatePreviews();
    }
}

/// <summary>One feed in the list.</summary>
internal sealed class WindowFeedRow : Border
{
    private readonly WindowFeed feed;
    private readonly Image preview = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock glyph = new();
    private readonly TextBox nameBox = new();
    private readonly Ellipse dot = new() { Width = 9, Height = 9, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock detail = new() { FontSize = 11, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button stop = new() { Padding = new Thickness(12, 3, 12, 3) };
    private readonly Button pickAgain = new() { Content = "Pick the Window Again…", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 8, 0) };
    private readonly CheckBox pointer = new() { Content = "Show mouse pointer", Margin = new Thickness(0, 8, 0, 8) };

    public WindowFeedRow(WindowFeed feed, WindowFeedStore store, Window owner)
    {
        this.feed = feed;
        BorderThickness = new Thickness(0, 0, 0, 1);
        BorderBrush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128));
        Padding = new Thickness(12);

        RenderOptions.SetBitmapScalingMode(preview, BitmapScalingMode.HighQuality);
        glyph.FontFamily = (FontFamily)Application.Current.Resources["Icons"];
        glyph.Text = Glyphs.Window;
        glyph.FontSize = 28;
        glyph.Opacity = 0.6;
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        var thumbnail = new Border
        {
            Width = 150,
            Height = 96,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Color.FromArgb(40, 0, 0, 0)),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new Grid { Children = { glyph, preview } },
        };

        var nameRow = new DockPanel();
        var prefix = new TextBlock { Text = WindowFeed.Prefix.Trim(), Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        DockPanel.SetDock(prefix, Dock.Left);
        nameRow.Children.Add(prefix);
        nameBox.ToolTip = "The name OBS lists this feed under. Press Enter to rename it; a source in OBS set to the old name loses it.";
        nameBox.Padding = new Thickness(3);
        nameRow.Children.Add(nameBox);
        nameBox.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            Commit();
            Keyboard.ClearFocus();
        };
        nameBox.LostKeyboardFocus += (_, _) => Commit();

        var statusRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        statusRow.Children.Add(dot);
        statusRow.Children.Add(status);

        pointer.IsChecked = feed.ShowsPointer;
        pointer.Click += (_, _) => feed.ShowsPointer = pointer.IsChecked == true;
        pickAgain.Click += (_, _) => store.Pick(owner, feed);
        stop.Click += (_, _) => store.Remove(feed);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(pickAgain);
        buttons.Children.Add(stop);

        var info = new StackPanel { Margin = new Thickness(14, 0, 0, 0) };
        info.Children.Add(nameRow);
        info.Children.Add(statusRow);
        info.Children.Add(detail);
        info.Children.Add(pointer);
        info.Children.Add(buttons);

        var layout = new DockPanel();
        DockPanel.SetDock(thumbnail, Dock.Left);
        layout.Children.Add(thumbnail);
        layout.Children.Add(info);
        Child = layout;

        feed.PropertyChanged += FeedChanged;
        Update();
    }

    public void Detach() => feed.PropertyChanged -= FeedChanged;

    private void FeedChanged(object? sender, PropertyChangedEventArgs e) => Update();

    private void Commit()
    {
        feed.Rename(nameBox.Text);
        nameBox.Text = feed.Name;
    }

    private void Update()
    {
        if (!nameBox.IsKeyboardFocusWithin) nameBox.Text = feed.Name;
        var bitmap = feed.Preview;
        if (preview.Source != bitmap) preview.Source = bitmap;
        glyph.Visibility = bitmap == null ? Visibility.Visible : Visibility.Collapsed;
        dot.Fill = feed.Kind switch
        {
            WindowFeedKind.Starting => Brushes.Gold,
            WindowFeedKind.Live => Brushes.LimeGreen,
            WindowFeedKind.Quiet => Brushes.Orange,
            _ => Brushes.Gray,
        };
        status.Text = feed.StatusText;
        detail.Text = feed.PixelSize.Width > 0 ? $"{feed.AppTitle} · {feed.PixelSize.Width}×{feed.PixelSize.Height}" : feed.AppTitle;
        pointer.IsEnabled = !feed.IsStopped;
        pickAgain.Visibility = feed.IsStopped ? Visibility.Visible : Visibility.Collapsed;
        stop.Content = feed.IsStopped ? "Remove" : "Stop Sending";
    }
}
