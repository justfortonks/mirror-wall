using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QRCoder;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>A slot's recent receiver output.</summary>
internal sealed class LogWindow : Window
{
    private static readonly Dictionary<int, LogWindow> Open = new();
    private readonly Slot slot;
    private readonly TextBox text = new()
    {
        IsReadOnly = true,
        FontFamily = new FontFamily("Cascadia Mono, Consolas"),
        FontSize = 11,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        TextWrapping = TextWrapping.NoWrap,
    };

    public static void Show(Window owner, Slot slot)
    {
        if (Open.TryGetValue(slot.Id, out var existing))
        {
            existing.Activate();
            return;
        }
        var window = new LogWindow(slot) { Owner = owner };
        Open[slot.Id] = window;
        window.Show();
    }

    public static void CloseFor(Slot slot)
    {
        if (Open.TryGetValue(slot.Id, out var window) && window.slot == slot) window.Close();
    }

    private LogWindow(Slot slot)
    {
        this.slot = slot;
        Title = $"{slot.Name} log";
        Width = 760;
        Height = 460;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var copy = new Button { Content = "Copy", Padding = new Thickness(14, 4, 14, 4) };
        copy.Click += (_, _) => Clipboard.SetText(string.Join(Environment.NewLine, slot.Log));
        var folder = new Button { Content = "Show Log Files", Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(8, 0, 0, 0) };
        folder.Click += (_, _) => Native.ShowFolder(AppPaths.Logs);
        var done = new Button { Content = "Done", IsDefault = true, IsCancel = true, Padding = new Thickness(14, 4, 14, 4), HorizontalAlignment = HorizontalAlignment.Right };
        done.Click += (_, _) => Close();
        var buttons = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(copy, Dock.Left);
        DockPanel.SetDock(folder, Dock.Left);
        buttons.Children.Add(copy);
        buttons.Children.Add(folder);
        buttons.Children.Add(done);

        var root = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        root.Children.Add(text);
        Content = root;

        Refresh();
        slot.Log.CollectionChanged += LogChanged;
        Closed += (_, _) =>
        {
            slot.Log.CollectionChanged -= LogChanged;
            Open.Remove(slot.Id);
        };
    }

    private void LogChanged(object? sender, NotifyCollectionChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        bool atEnd = text.VerticalOffset + text.ViewportHeight >= text.ExtentHeight - 4;
        text.Text = string.Join(Environment.NewLine, slot.Log);
        if (atEnd) text.ScrollToEnd();
    }
}

/// <summary>Renames a slot: the name iPhones show in Screen Mirroring and Android phones in Mirror Wall Cast.</summary>
internal static class RenameDialog
{
    public static void Show(Window owner, Slot slot, SlotStore store)
    {
        var window = new Window
        {
            Title = "Rename slot",
            Owner = owner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        var box = new TextBox { Text = slot.Name, MaxLength = 60, Width = 340, Margin = new Thickness(0, 10, 0, 0) };
        var message = new TextBlock
        {
            Text = $"This is the name iPhones show in Screen Mirroring and Android phones in Mirror Wall Cast, up to {SlotConfig.MaxNameLength} characters. The slot restarts, so a phone mirroring to it will need to reconnect.",
            TextWrapping = TextWrapping.Wrap,
            Width = 340,
        };
        var rename = new Button { Content = "Rename", IsDefault = true, Padding = new Thickness(14, 4, 14, 4) };
        rename.Click += (_, _) => { store.Rename(slot, box.Text); window.Close(); };
        var reset = new Button { Content = "Use the PC's Name", Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(8, 0, 0, 0) };
        reset.Click += (_, _) => { store.ResetName(slot); window.Close(); };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(rename);
        buttons.Children.Add(reset);
        buttons.Children.Add(cancel);
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(message);
        root.Children.Add(box);
        root.Children.Add(buttons);
        window.Content = root;
        window.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        window.ShowDialog();
    }
}

/// <summary>How to reach a slot from Mirror Wall Cast on an Android phone: a QR code to scan, and under it
/// the address to type into "Or connect by address" if scanning isn't possible. The QR code and the
/// address only say where the slot is; they add no security.</summary>
internal static class AndroidAddressDialog
{
    public static void Show(Window owner, Slot slot)
    {
        if (slot.AndroidProblem is { } problem)
        {
            MessageBox.Show(owner, $"{problem}, most likely because another program is using it. Close that program, then choose Restart Receiver for this slot.",
                $"Android phones can't connect to {slot.Name}", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        int port = slot.Config.CastPort;
        var panel = new StackPanel { Margin = new Thickness(20), Width = 320 };
        var scan = new TextBlock
        {
            Text = $"Scan with Mirror Wall Cast to share to {slot.Name}",
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
        };
        var picture = new Image { Width = 240, Height = 240, Margin = new Thickness(0, 12, 0, 12) };
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.NearestNeighbor);
        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
        var addressList = new TextBox
        {
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"),
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
        };
        panel.Children.Add(scan);
        panel.Children.Add(picture);
        panel.Children.Add(hint);
        panel.Children.Add(addressList);

        var window = new Window
        {
            Title = "Android address",
            Owner = owner,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        var copy = new Button { Content = "Copy Address", Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 0) };
        string? firstAddress = null;
        copy.Click += (_, _) =>
        {
            if (firstAddress == null) return;
            try { Clipboard.SetText(firstAddress); }
            catch (System.Runtime.InteropServices.ExternalException) { } // another program has the clipboard
        };
        var done = new Button { Content = "Done", IsDefault = true, IsCancel = true, Padding = new Thickness(14, 4, 14, 4) };
        done.Click += (_, _) => window.Close();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(copy);
        buttons.Children.Add(done);
        panel.Children.Add(buttons);
        window.Content = panel;

        string? lastLink = null;
        void UpdateAddresses()
        {
            var hosts = slot.Network.DisplayAddresses;
            bool online = hosts.Count > 0;
            string link = online ? ConnectLink.Url(hosts, port, slot.Name) : "";
            if (link == lastLink) return;
            lastLink = link;
            picture.Source = online ? QrCodeImage.Make(link) : null;
            picture.Visibility = scan.Visibility = picture.Source == null ? Visibility.Collapsed : Visibility.Visible;
            hint.Text = online ? "Or, if you can't scan it, type this under \u201cOr connect by address\u201d:"
                : "This PC has no network address right now. Connect it to Wi-Fi or Ethernet first.";
            if (hosts.Count > 1) hint.Text += " (this PC has more than one address; use the one on the phone's network)";
            addressList.Text = string.Join(Environment.NewLine, hosts.Select(host => $"{host}:{port}"));
            addressList.Visibility = online ? Visibility.Visible : Visibility.Collapsed;
            firstAddress = online ? $"{hosts[0]}:{port}" : null;
            copy.IsEnabled = online;
        }

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        timer.Tick += (_, _) => UpdateAddresses();
        UpdateAddresses();
        slot.Network.AddressesChanged += UpdateAddresses;
        timer.Start();
        try { window.ShowDialog(); }
        finally
        {
            timer.Stop();
            slot.Network.AddressesChanged -= UpdateAddresses;
        }
    }
}

/// <summary>Draws QR codes for windows that show one (a slot's Android Address).</summary>
internal static class QrCodeImage
{
    /// <summary>A QR code for <paramref name="text"/>, or null if it couldn't be drawn.</summary>
    public static BitmapImage? Make(string text)
    {
        try
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
            byte[] png = new PngByteQRCode(data).GetGraphic(8);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(png);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null; // the typed address is still there
        }
    }
}
