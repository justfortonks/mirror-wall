using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>
/// One slot on the wall: its picture (or what it shows while no phone is mirroring) and a footer
/// with its name, status, timers and buttons. Double-click the picture to show only this slot.
/// </summary>
internal sealed class SlotTile : UserControl
{
    private readonly Slot slot;
    private readonly SlotStore store;
    private readonly Action<Slot> toggleFocus;
    public bool IsFocusedSlot { get; set; }

    private readonly AspectBox pictureBox = new();
    private readonly Border frame = new() { Background = Brushes.Black, CornerRadius = new CornerRadius(12), ClipToBounds = true };
    /// <summary>Holds <see cref="frame"/> while the slot shows a phone bezel.</summary>
    private readonly PhoneBezelFrame bezelFrame = new();
    private readonly Image picture = new() { Stretch = Stretch.Uniform };
    private readonly Grid standby = new();
    private readonly StackPanel placeholder = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(14) };
    private readonly TextBlock placeholderIcon = new() { FontSize = 28, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Faint };
    private readonly TextBlock placeholderText = new() { FontSize = 13, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Foreground = Faint, Margin = new Thickness(0, 10, 0, 0) };
    private readonly Border pausedBanner = new()
    {
        VerticalAlignment = VerticalAlignment.Bottom,
        Background = new SolidColorBrush(Color.FromArgb(180, 0, 0, 0)),
        Padding = new Thickness(8),
        Child = new TextBlock
        {
            Text = "Screen off. Turn it on within about a minute, or an iPhone stops mirroring.",
            Foreground = Brushes.White, FontSize = 11, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
        },
    };
    private readonly StatsOverlay stats;
    private readonly Button popOutButton = new();
    /// <summary>A QR code for Android phones over an empty slot (this wall's tile only: never the slot's
    /// own window, the Stage or the Spout feed), with its address under it.</summary>
    private readonly Border androidQr = new()
    {
        VerticalAlignment = VerticalAlignment.Bottom,
        HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(0, 0, 0, 10),
        Padding = new Thickness(8, 5, 8, 5),
        CornerRadius = new CornerRadius(8),
        Background = new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)),
        Visibility = Visibility.Collapsed,
    };
    private readonly Image androidQrImage = new() { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock androidQrAddress = new() { FontSize = 10, Foreground = Brushes.White, TextAlignment = TextAlignment.Center, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
    private readonly StackPanel androidQrContent = new();
    private readonly TextBlock androidQrProblem = new() { FontSize = 10, Foreground = Brushes.White, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private bool androidQrWanted;
    private string androidQrLink = "";
    private DateTime androidQrChecked = DateTime.MinValue;

    private readonly Ellipse dot = new() { Width = 8, Height = 8, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock nameText = new() { FontWeight = FontWeights.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock obsIcon = new() { FontFamily = IconFont, Text = Glyphs.Broadcast, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 };
    private readonly Button recordButton = new();
    private readonly Button screenshotButton = new();
    private readonly Button moreButton = new();
    private readonly TextBlock phoneText = new() { FontSize = 12, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock statusText = new() { FontSize = 12, Opacity = 0.7 };
    private readonly TextBlock recordingText = new() { FontSize = 12, Foreground = Brushes.Red, Margin = new Thickness(0, 0, 6, 0) };
    private readonly TextBlock savedText = new() { FontSize = 12, Opacity = 0.7, Text = "Screenshot saved", Margin = new Thickness(0, 0, 6, 0) };
    /// <summary>Wi-Fi or Android: how the phone reached the slot.</summary>
    private readonly Border connectionBadge = new()
    {
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(5, 0, 5, 1),
        Margin = new Thickness(6, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Background = new SolidColorBrush(Color.FromArgb(40, 255, 255, 255)),
        Child = new TextBlock { FontSize = 10, Opacity = 0.8 },
    };
    /// <summary>Over a recording tile's picture, on the wall only: REC and how long.</summary>
    private readonly Border recordingBadge = new()
    {
        VerticalAlignment = VerticalAlignment.Top,
        HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(8),
        Padding = new Thickness(7, 3, 7, 3),
        CornerRadius = new CornerRadius(6),
        Background = new SolidColorBrush(Color.FromArgb(166, 0, 0, 0)),
        Visibility = Visibility.Collapsed,
    };
    private readonly TextBlock recordingBadgeText = new() { Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.SemiBold, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
    private readonly Ellipse recordingBadgeDot = new() { Width = 7, Height = 7, Fill = Brushes.Red, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
    /// <summary>Under an empty slot's message: the full steps, a click away.</summary>
    private readonly TextBlock howToConnect = new() { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
    private static readonly FontFamily TimerFont = new("Cascadia Mono, Consolas");
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };

    private static readonly Brush Faint = new SolidColorBrush(Color.FromArgb(190, 255, 255, 255));
    private static FontFamily IconFont => (FontFamily)Application.Current.Resources["Icons"];

    public SlotTile(Slot slot, SlotStore store, Action<Slot> toggleFocus)
    {
        this.slot = slot;
        this.store = store;
        this.toggleFocus = toggleFocus;
        stats = new StatsOverlay(slot);
        VerticalAlignment = VerticalAlignment.Top;

        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        placeholder.Children.Add(placeholderIcon);
        placeholder.Children.Add(placeholderText);
        var howToLink = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("How to connect")) { Foreground = new SolidColorBrush(Color.FromRgb(0x8A, 0xB4, 0xFF)) };
        howToLink.Click += (_, _) => ConnectHelp.Show(Window.GetWindow(this), slot.Name);
        howToConnect.Inlines.Add(howToLink);
        placeholder.Children.Add(howToConnect);
        placeholderIcon.FontFamily = IconFont;
        var badgeRow = new StackPanel { Orientation = Orientation.Horizontal };
        badgeRow.Children.Add(recordingBadgeDot);
        badgeRow.Children.Add(recordingBadgeText);
        recordingBadge.Child = badgeRow;

        popOutButton.Style = (Style)Application.Current.Resources["IconButton"];
        popOutButton.Foreground = Brushes.White;
        popOutButton.Background = new SolidColorBrush(Color.FromArgb(140, 0, 0, 0));
        popOutButton.Width = popOutButton.Height = 28;
        popOutButton.Margin = new Thickness(8);
        popOutButton.HorizontalAlignment = HorizontalAlignment.Right;
        popOutButton.VerticalAlignment = VerticalAlignment.Top;
        popOutButton.Click += (_, _) =>
        {
            if (store.IsPoppedOut(slot)) store.CloseOwnWindow(slot); else store.OpenOwnWindow(slot);
        };
        // Shows while the mouse is over the picture.
        popOutButton.Opacity = 0;

        var layers = new Grid();
        layers.Children.Add(standby);
        layers.Children.Add(picture);
        layers.Children.Add(placeholder);
        layers.Children.Add(pausedBanner);
        var qrPanel = new StackPanel();
        androidQrContent.Children.Add(androidQrImage);
        androidQrContent.Children.Add(new TextBlock { Text = "Android: scan with Mirror Wall Cast", FontSize = 10, Foreground = Brushes.White, TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
        androidQrContent.Children.Add(androidQrAddress);
        qrPanel.Children.Add(androidQrContent);
        qrPanel.Children.Add(androidQrProblem);
        androidQr.Child = qrPanel;
        layers.Children.Add(androidQr);
        layers.Children.Add(stats);
        layers.Children.Add(recordingBadge);
        layers.Children.Add(popOutButton);
        frame.Child = layers;
        frame.SizeChanged += (_, _) =>
        {
            ClipFrame();
            UpdateAndroidQr(androidQrWanted);
        };
        frame.MouseEnter += (_, _) => popOutButton.Opacity = 1;
        frame.MouseLeave += (_, _) => popOutButton.Opacity = 0;
        frame.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ClickCount == 2) toggleFocus(slot);
        };
        pictureBox.Child = frame;

        SetUpButton(recordButton, () => { if (slot.RecordingSince == null) slot.StartRecording(); else slot.StopRecording(); });
        SetUpButton(screenshotButton, slot.TakeScreenshot);
        screenshotButton.Content = Glyphs.Camera;
        SetUpButton(moreButton, () =>
        {
            var menu = Menus.Context(MenuItems);
            menu.PlacementTarget = moreButton;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        });
        moreButton.Content = Glyphs.More;
        moreButton.ToolTip = "More";

        var top = new DockPanel { LastChildFill = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(recordButton);
        buttons.Children.Add(screenshotButton);
        buttons.Children.Add(moreButton);
        DockPanel.SetDock(buttons, Dock.Right);
        top.Children.Add(buttons);
        DockPanel.SetDock(dot, Dock.Left);
        top.Children.Add(dot);
        DockPanel.SetDock(obsIcon, Dock.Right);
        top.Children.Add(obsIcon);
        top.Children.Add(nameText);

        // The phone's name gives way when space is short; the status never does.
        var bottom = new DockPanel { Margin = new Thickness(14, 0, 4, 0) };
        var status = new StackPanel { Orientation = Orientation.Horizontal };
        status.Children.Add(savedText);
        status.Children.Add(recordingText);
        status.Children.Add(statusText);
        DockPanel.SetDock(status, Dock.Right);
        bottom.Children.Add(status);
        DockPanel.SetDock(phoneText, Dock.Left);
        bottom.Children.Add(phoneText);
        // Stays beside the phone's name, not stretched across.
        bottom.Children.Add(new Border { HorizontalAlignment = HorizontalAlignment.Left, Child = connectionBadge });

        var footer = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        footer.Children.Add(top);
        footer.Children.Add(bottom);

        var root = new DockPanel();
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(pictureBox);
        Content = root;
        ContextMenu = Menus.Context(MenuItems);

        slot.PropertyChanged += SlotChanged;
        slot.Renderer.PropertyChanged += SlotChanged;
        store.PropertyChanged += SlotChanged;
        timer.Tick += (_, _) =>
        {
            UpdateTimes();
            if (DateTime.UtcNow - androidQrChecked >= TimeSpan.FromSeconds(15)) UpdateAndroidQr(androidQrWanted);
        };
        Loaded += (_, _) =>
        {
            store.Network.AddressesChanged += NetworkAddressesChanged;
            NetworkAddressesChanged();
            timer.Start();
        };
        Unloaded += (_, _) =>
        {
            store.Network.AddressesChanged -= NetworkAddressesChanged;
            timer.Stop();
        };
        Update();
    }

    /// <summary>Stops listening, when the tile is removed for good.</summary>
    public void Detach()
    {
        timer.Stop();
        store.Network.AddressesChanged -= NetworkAddressesChanged;
        slot.PropertyChanged -= SlotChanged;
        slot.Renderer.PropertyChanged -= SlotChanged;
        store.PropertyChanged -= SlotChanged;
        stats.Detach();
    }

    /// <summary>Keeps the picture short enough for the wall to fit the window. The tile narrows
    /// to match, so its footer stays under its picture.</summary>
    public double MaxPictureHeight
    {
        get => pictureBox.MaxContentHeight;
        set
        {
            pictureBox.MaxContentHeight = value;
            UpdateMaxWidth();
        }
    }

    private void UpdateMaxWidth() =>
        MaxWidth = double.IsInfinity(pictureBox.MaxContentHeight) ? double.PositiveInfinity : Math.Max(160, pictureBox.MaxContentHeight * pictureBox.Ratio);

    private IEnumerable<object> MenuItems() =>
        Menus.SlotItems(slot, store, (IsFocusedSlot, () => toggleFocus(slot)), Window.GetWindow(this));

    /// <summary>A footer button: a 28 × 26 target, with a background on hover.</summary>
    private static void SetUpButton(Button button, Action action)
    {
        button.Style = (Style)Application.Current.Resources["IconButton"];
        button.Width = 28;
        button.Height = 26;
        button.Click += (_, _) => action();
    }

    private void SlotChanged(object? sender, PropertyChangedEventArgs e) => Update();

    private void NetworkAddressesChanged()
    {
        androidQrChecked = DateTime.MinValue;
        UpdateAndroidQr(androidQrWanted);
    }

    /// <summary>Shows or hides the Android QR code, looking at this PC's addresses at most every 15 seconds
    /// (they rarely change, and this runs on every change to the slot).</summary>
    private void UpdateAndroidQr(bool wanted)
    {
        androidQrWanted = wanted;
        if (!wanted)
        {
            androidQr.Visibility = Visibility.Collapsed;
            return;
        }
        if (slot.AndroidProblem is { } problem)
        {
            androidQrContent.Visibility = Visibility.Collapsed;
            androidQrProblem.Text = $"Android phones can't connect\n{problem}";
            androidQrProblem.Visibility = Visibility.Visible;
            androidQr.Visibility = Visibility.Visible;
            return;
        }
        androidQrContent.Visibility = Visibility.Visible;
        androidQrProblem.Visibility = Visibility.Collapsed;
        if (DateTime.UtcNow - androidQrChecked >= TimeSpan.FromSeconds(15))
        {
            androidQrChecked = DateTime.UtcNow;
            var hosts = store.Network.DisplayAddresses;
            int port = slot.Config.CastPort;
            string link = hosts.Count == 0 ? "" : ConnectLink.Url(hosts, port, slot.Name);
            if (link != androidQrLink)
            {
                androidQrLink = link;
                androidQrImage.Source = link.Length == 0 ? null : QrCodeImage.Make(link);
                androidQrAddress.Text = hosts.Count == 0 ? "" : $"{hosts[0]}:{port}" + (hosts.Count > 1 ? $" (+{hosts.Count - 1} more)" : "");
            }
        }
        // Left out when the tile is too small to scan from.
        double side = Math.Min(Math.Min(frame.ActualWidth * 0.55, frame.ActualHeight * 0.32), 170);
        androidQrImage.Width = androidQrImage.Height = Math.Max(side, 0);
        androidQr.Visibility = androidQrImage.Source != null && side >= 70 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Update()
    {
        bool showsPicture = slot.ShowsPicture;
        var standbyPicture = store.StandbyFor(slot);
        bool hasStandbyImage = standbyPicture.Kind == StandbyKind.Image;

        var shape = slot.VideoSize is { Width: > 0, Height: > 0 } size ? size : new Size(9, 19.5);
        if (slot.DrawsBezel)
        {
            bezelFrame.Update(slot.Bezel(shape), shape);
            if (pictureBox.Child != bezelFrame)
            {
                pictureBox.Child = null;
                bezelFrame.Content = frame;
                pictureBox.Child = bezelFrame;
                ClipFrame();
            }
            pictureBox.Ratio = bezelFrame.Ratio;
        }
        else
        {
            if (pictureBox.Child != frame)
            {
                bezelFrame.Content = null;
                pictureBox.Child = frame;
                ClipFrame();
            }
            pictureBox.Ratio = shape.Width / shape.Height;
        }
        UpdateMaxWidth();
        picture.Source = slot.Renderer.Bitmap;
        picture.Visibility = showsPicture ? Visibility.Visible : Visibility.Hidden;

        // Shown as the slot's own window shows it; the footer still gives the status.
        standby.Children.Clear();
        if (!showsPicture && hasStandbyImage) standby.Children.Add(StandbyView.Make(standbyPicture, slot));
        placeholder.Visibility = !showsPicture && !hasStandbyImage ? Visibility.Visible : Visibility.Collapsed;
        placeholderIcon.Text = slot.State switch
        {
            SlotState.Failed => Glyphs.Warning,
            SlotState.Stopped => Glyphs.Paused,
            _ => Glyphs.Phone,
        };
        placeholderText.Text = slot.State switch
        {
            SlotState.Waiting => $"Waiting for a phone\nPick “{slot.Name}” in Screen Mirroring or Mirror Wall Cast",
            SlotState.Connecting => $"Connecting to {slot.PhoneName ?? "the phone"}…",
            SlotState.Disconnected => $"{slot.PhoneName ?? "The phone"} stopped mirroring. To reconnect, pick “{slot.Name}” again in Screen Mirroring or Mirror Wall Cast.",
            SlotState.Stopped => "Stopped",
            SlotState.Failed => slot.FailureMessage ?? "Error",
            _ => $"Waiting for {slot.PhoneName ?? "the phone"}'s picture…",
        };
        bool waiting = slot.State == SlotState.Waiting;
        howToConnect.Visibility = waiting || slot.State == SlotState.Disconnected ? Visibility.Visible : Visibility.Collapsed;
        // Up top while waiting, clear of the QR code along the bottom.
        placeholder.VerticalAlignment = waiting ? VerticalAlignment.Top : VerticalAlignment.Center;
        placeholder.Margin = new Thickness(14, waiting ? 36 : 14, 14, 14);
        pausedBanner.Visibility = showsPicture && slot.State == SlotState.Paused ? Visibility.Visible : Visibility.Collapsed;
        UpdateAndroidQr(!showsPicture && store.ShowsAndroidQr && slot.State is SlotState.Waiting or SlotState.Disconnected);
        stats.Visibility = store.ShowStats ? Visibility.Visible : Visibility.Collapsed;

        bool poppedOut = store.IsPoppedOut(slot);
        popOutButton.Content = poppedOut ? Glyphs.PopIn : Glyphs.PopOut;
        popOutButton.ToolTip = poppedOut ? "Close this slot's own window" : "Open this slot in its own window, for OBS";

        Themes.PaintStatusDot(dot, slot.State, slot.IsPictureStuck);
        bool recording = slot.RecordingSince != null && showsPicture;
        frame.BorderBrush = Brushes.Red;
        frame.BorderThickness = new Thickness(recording && !slot.DrawsBezel ? 2 : 0);
        recordingBadge.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        connectionBadge.Visibility = slot.CarriesPhoneFrames ? Visibility.Visible : Visibility.Collapsed;
        ((TextBlock)connectionBadge.Child).Text = slot.ViaAndroid ? "Android" : "Wi-Fi";
        connectionBadge.ToolTip = slot.ViaAndroid ? "An Android phone, through Mirror Wall Cast" : "An iPhone over the network";
        nameText.Text = slot.Name;
        obsIcon.Visibility = slot.ObsFeedName != null ? Visibility.Visible : Visibility.Collapsed;
        obsIcon.ToolTip = $"Sending to OBS: add a Spout2 Capture source and pick \"{slot.ObsFeedName}\"";

        recordButton.Content = slot.RecordingSince == null ? Glyphs.Record : Glyphs.Stop;
        recordButton.Foreground = slot.RecordingSince == null ? (Brush)GetValue(ForegroundProperty) : Brushes.Red;
        recordButton.ToolTip = slot.RecordingSince != null ? "Stop recording"
            : slot.ShowsPicture ? $"Start recording to {System.IO.Path.GetFileName(SaveFolders.Recordings)}"
            : $"Record to {System.IO.Path.GetFileName(SaveFolders.Recordings)} when a phone connects";
        screenshotButton.IsEnabled = showsPicture;
        screenshotButton.ToolTip = $"Save a screenshot to {System.IO.Path.GetFileName(SaveFolders.Screenshots)}";
        phoneText.Text = slot.State == SlotState.Disconnected ? "" : slot.PhoneName ?? "";
        UpdateTimes();
    }

    /// <summary>Rounds the picture's corners on the bare wall; in a bezel, the bezel rounds them.</summary>
    private void ClipFrame()
    {
        double radius = slot.DrawsBezel ? 0 : 12;
        frame.CornerRadius = new CornerRadius(radius);
        frame.Clip = new RectangleGeometry(new Rect(frame.RenderSize), radius, radius);
    }

    private void UpdateTimes()
    {
        var now = DateTime.Now;
        savedText.Visibility = slot.ScreenshotSavedAt is DateTime saved && (now - saved).TotalSeconds < 2 ? Visibility.Visible : Visibility.Collapsed;
        if (slot.RecordingSince is DateTime badgeSince)
        {
            recordingBadgeText.Text = $"REC {Format(now - badgeSince)}";
            recordingBadgeDot.Fill = slot.RecordingError == null ? Brushes.Red : Brushes.Orange;
            recordingBadge.ToolTip = slot.RecordingError ?? $"Recording to {SaveFolders.Recordings}";
        }
        // The picture's REC badge shows a recording; the footer only speaks up when there's no
        // picture to badge, or the recording isn't saving.
        if (slot.RecordingSince is DateTime since && (!slot.ShowsPicture || slot.RecordingError != null))
        {
            recordingText.Visibility = Visibility.Visible;
            // A failed recording says so here, not only in the tooltip: it may not be saving until
            // the next file starts.
            bool failing = slot.RecordingError != null;
            recordingText.Text = failing ? $"⚠ REC {Format(now - since)} · not saving" : $"● REC {Format(now - since)}";
            recordingText.Foreground = failing ? Brushes.Orange : Brushes.Red;
            recordingText.ToolTip = slot.RecordingError ?? $"Recording to {SaveFolders.Recordings}";
        }
        else
        {
            recordingText.Visibility = Visibility.Collapsed;
        }
        statusText.Text = StatusText(slot, now);
        // The live timer stands out, in figures that don't jiggle as they change.
        bool timer = slot.State == SlotState.Live && !slot.IsPictureStuck && slot.ConnectedSince != null;
        statusText.FontFamily = timer ? TimerFont : SystemFonts.MessageFontFamily;
        statusText.FontSize = timer ? 13 : 12;
        statusText.Opacity = timer ? 1 : 0.7;
        if (store.ShowStats) stats.Refresh();
    }

    /// <summary>The status beside a slot's name: the live timer, or the state and how long it's lasted.</summary>
    public static string StatusText(Slot slot, DateTime now) => slot.State switch
    {
        SlotState.Stopped => "Stopped",
        SlotState.Failed => "Error",
        SlotState.Waiting => "Waiting",
        SlotState.Connecting => "Connecting",
        SlotState.Disconnected => slot.PhoneName is { } phone ? $"{phone} disconnected" : "Disconnected",
        SlotState.Paused => $"Screen off {Format(now - slot.StateSince)}",
        SlotState.Live when slot.PictureStuckSince is DateTime stuck => $"Picture stuck {Format(now - stuck)}",
        _ => slot.ConnectedSince is DateTime connected ? Format(now - connected) : "Live",
    };

    /// <summary>"0:42", "12:05" or "1:03:20".</summary>
    public static string Format(TimeSpan interval)
    {
        int total = Math.Max(0, (int)interval.TotalSeconds);
        int hours = total / 3600, minutes = total / 60 % 60, seconds = total % 60;
        return hours > 0 ? $"{hours}:{minutes:00}:{seconds:00}" : $"{minutes}:{seconds:00}";
    }
}
