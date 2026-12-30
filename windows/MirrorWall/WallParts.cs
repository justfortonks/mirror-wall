using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MirrorWall.Core;

namespace MirrorWall;

// The wall's pieces beside the tiles themselves (SlotTile.cs): the status strip and the Free
// slots column. As on the Mac (Sources/MirrorWall/WallParts.swift).

/// <summary>
/// Along the top of the wall: how many phones are in each state, then the buttons used every
/// session (record all, screenshot all, the Stage).
/// </summary>
internal sealed class WallStrip : DockPanel
{
    private readonly SlotStore store;
    private readonly WrapPanel chips = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button recordButton = new() { Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0) };
    private readonly Button screenshotButton = new() { Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 0) };

    public WallStrip(SlotStore store)
    {
        this.store = store;
        Margin = new Thickness(16, 8, 16, 8);
        LastChildFill = true;

        recordButton.Click += (_, _) =>
        {
            if (store.IsAnyRecording) store.StopAllRecordings(); else store.StartAllRecordings();
        };
        screenshotButton.Content = Labeled(Glyphs.Camera, "Screenshot All");
        screenshotButton.ToolTip = "Save a screenshot of every phone that's showing a picture";
        screenshotButton.Click += (_, _) => store.ScreenshotAll();
        var stageButton = new Button
        {
            Content = Labeled(Glyphs.Layout, "Open Stage"),
            Padding = new Thickness(10, 4, 10, 4),
            ToolTip = "Open the Stage: phones, windows and cameras in one window, for sharing in Teams, Zoom or OBS (Ctrl+1)",
        };
        // The Windows 11 accent button, where the theme has one.
        if (Application.Current.TryFindResource("AccentButtonStyle") is Style accent) stageButton.Style = accent;
        stageButton.Click += (_, _) => store.ShowStage();

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(recordButton);
        buttons.Children.Add(screenshotButton);
        buttons.Children.Add(stageButton);
        SetDock(buttons, Dock.Right);
        Children.Add(buttons);
        Children.Add(chips);
        Update();
    }

    /// <summary>An icon and words, for a button.</summary>
    public static StackPanel Labeled(string glyph, string text, Brush? iconBrush = null)
    {
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = new TextBlock { FontFamily = (FontFamily)Application.Current.Resources["Icons"], Text = glyph, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        if (iconBrush != null) icon.Foreground = iconBrush;
        label.Children.Add(icon);
        label.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return label;
    }

    public void Update()
    {
        bool recording = store.IsAnyRecording;
        recordButton.Content = Labeled(recording ? Glyphs.Stop : Glyphs.Record, recording ? "Stop All Recordings" : "Record All", Brushes.Red);
        recordButton.ToolTip = recording ? "Stop every recording" : "Record every phone; empty slots start when a phone connects";
        screenshotButton.IsEnabled = store.Slots.Any(slot => slot.ShowsPicture);

        var slots = store.Slots;
        int Count(Func<Slot, bool> test) => slots.Count(test);
        int trouble = Count(s => s.IsPictureStuck || s.State == SlotState.Failed);
        var counts = new (int Count, SlotState? State, Brush Brush, string Label)[]
        {
            (Count(s => s.State == SlotState.Live && !s.IsPictureStuck), SlotState.Live, Themes.StatusBrush(SlotState.Live), "live"),
            (Count(s => s.State == SlotState.Connecting), SlotState.Connecting, Themes.StatusBrush(SlotState.Connecting), "connecting"),
            (Count(s => s.State == SlotState.Paused), SlotState.Paused, Themes.StatusBrush(SlotState.Paused), "screen off"),
            (Count(s => s.State == SlotState.Disconnected), SlotState.Disconnected, Themes.StatusBrush(SlotState.Disconnected), "disconnected"),
            (trouble, SlotState.Failed, Themes.StatusBrush(SlotState.Failed), trouble == 1 ? "has a problem" : "have a problem"),
            (Count(s => s.State == SlotState.Waiting), SlotState.Waiting, Themes.StatusBrush(SlotState.Waiting), "waiting"),
            (Count(s => s.RecordingSince != null), null, Themes.RedBrush(), "recording"),
        };
        chips.Children.Clear();
        foreach (var (count, state, brush, label) in counts)
        {
            if (count == 0) continue;
            var dot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            if (state is SlotState s) Themes.PaintStatusDot(dot, s); else dot.Fill = brush;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(dot);
            row.Children.Add(new TextBlock { Text = $"{count} {label}", FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
            chips.Children.Add(new Border
            {
                Child = row,
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(9, 3, 10, 3),
                Margin = new Thickness(0, 2, 6, 2),
                Background = state == null
                    ? new SolidColorBrush(Color.FromArgb(46, 255, 69, 58))
                    : new SolidColorBrush(Color.FromArgb(36, 255, 255, 255)),
            });
        }
        if (chips.Children.Count == 0) chips.Children.Add(new TextBlock { Text = "No slots", Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center });
    }
}

/// <summary>
/// One slot in the Free slots column beside the wall: its name and status, its QR code while it
/// can take a phone, and the same menu as a tile's. It moves onto the wall as a phone connects.
/// </summary>
internal sealed class FreeSlotCard : UserControl
{
    public const double ColumnWidth = 170;

    private readonly Slot slot;
    private readonly SlotStore store;
    private readonly Ellipse dot = new() { Width = 8, Height = 8, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock nameText = new() { FontWeight = FontWeights.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock statusText = new() { FontSize = 11.5, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Image qr = new() { Width = 96, Height = 96, Stretch = Stretch.Uniform, Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock address = new() { FontSize = 9.5, Opacity = 0.7, FontFamily = new FontFamily("Cascadia Mono, Consolas"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) };
    private readonly TextBlock androidProblem = new() { FontSize = 10, Opacity = 0.7, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly TextBlock howTo = new() { FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string qrLink = "";
    private DateTime qrChecked = DateTime.MinValue;

    public FreeSlotCard(Slot slot, SlotStore store)
    {
        this.slot = slot;
        this.store = store;
        RenderOptions.SetBitmapScalingMode(qr, BitmapScalingMode.NearestNeighbor);

        var more = new Button
        {
            Style = (Style)Application.Current.Resources["IconButton"],
            Content = Glyphs.More,
            Width = 28,
            Height = 26,
            ToolTip = "More for this slot",
        };
        more.Click += (_, _) =>
        {
            var menu = Menus.Context(MenuItems);
            menu.PlacementTarget = more;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        };
        var top = new DockPanel();
        DockPanel.SetDock(more, Dock.Right);
        top.Children.Add(more);
        DockPanel.SetDock(dot, Dock.Left);
        top.Children.Add(dot);
        top.Children.Add(nameText);

        var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("How to connect"));
        link.Click += (_, _) => ConnectHelp.Show(Window.GetWindow(this), slot.Name);
        howTo.Inlines.Add(link);

        var stack = new StackPanel();
        stack.Children.Add(top);
        stack.Children.Add(statusText);
        stack.Children.Add(qr);
        stack.Children.Add(address);
        stack.Children.Add(androidProblem);
        stack.Children.Add(howTo);
        Content = new Border
        {
            Child = stack,
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)),
            Background = Brushes.Transparent,
        };
        Margin = new Thickness(0, 0, 0, 10);
        ContextMenu = Menus.Context(MenuItems);

        slot.PropertyChanged += SlotChanged;
        store.PropertyChanged += SlotChanged;
        timer.Tick += (_, _) =>
        {
            statusText.Text = SlotTile.StatusText(slot, DateTime.Now);
            if (DateTime.UtcNow - qrChecked >= TimeSpan.FromSeconds(15)) UpdateAndroidQr();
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

    /// <summary>Stops listening, when the card is replaced.</summary>
    public void Detach()
    {
        timer.Stop();
        store.Network.AddressesChanged -= NetworkAddressesChanged;
        slot.PropertyChanged -= SlotChanged;
        store.PropertyChanged -= SlotChanged;
    }

    private IEnumerable<object> MenuItems() => Menus.SlotItems(slot, store, null, Window.GetWindow(this));

    private void SlotChanged(object? sender, PropertyChangedEventArgs e) => Update();

    private void NetworkAddressesChanged()
    {
        qrChecked = DateTime.MinValue;
        UpdateAndroidQr();
    }

    private void Update()
    {
        Themes.PaintStatusDot(dot, slot.State, slot.IsPictureStuck);
        nameText.Text = slot.Name;
        statusText.Text = SlotTile.StatusText(slot, DateTime.Now);
        howTo.Visibility = slot.State is SlotState.Waiting or SlotState.Disconnected ? Visibility.Visible : Visibility.Collapsed;
        UpdateAndroidQr();
    }

    private void UpdateAndroidQr()
    {
        bool wantsQr = store.ShowsAndroidQr && slot.State is SlotState.Waiting or SlotState.Disconnected;
        if (wantsQr && slot.AndroidProblem is { } problem)
        {
            qr.Visibility = address.Visibility = Visibility.Collapsed;
            androidProblem.Text = $"Android phones can't connect\n{problem}";
            androidProblem.Visibility = Visibility.Visible;
            return;
        }
        androidProblem.Visibility = Visibility.Collapsed;
        if (wantsQr && DateTime.UtcNow - qrChecked >= TimeSpan.FromSeconds(15))
        {
            qrChecked = DateTime.UtcNow;
            var hosts = store.Network.DisplayAddresses;
            int port = slot.Config.CastPort;
            string link = hosts.Count == 0 ? "" : ConnectLink.Url(hosts, port, slot.Name);
            if (link != qrLink)
            {
                qrLink = link;
                qr.Source = link.Length == 0 ? null : QrCodeImage.Make(link);
                address.Text = hosts.Count == 0 ? "" : $"{hosts[0]}:{port}";
            }
        }
        var shown = wantsQr && qr.Source != null ? Visibility.Visible : Visibility.Collapsed;
        qr.Visibility = address.Visibility = shown;
        qr.ToolTip = $"Android: scan with Mirror Wall Cast to share to {slot.Name}";
    }
}
