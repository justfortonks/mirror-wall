using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.Imaging;

namespace MirrorWall;

/// <summary>A window or screen that was chosen, with what Windows' screen capture needs to capture it.</summary>
internal sealed record PickedWindow(OpenWindow Window, GraphicsCaptureItem Item);

/// <summary>
/// Mirror Wall's own list of windows to put on the Stage or send to OBS, in place of Windows' capture
/// picker: it shows each window's picture, and knows which program and title each belongs to, so a
/// window can be found again at the next launch. The Mac app's window list is MacWindowPicker.swift.
/// </summary>
internal static class WindowPicker
{
    /// <summary>The chosen window or screen, or null if none was chosen or this Windows can't capture.</summary>
    public static Task<PickedWindow?> PickAsync(Window owner)
    {
        if (!StageWindowSource.IsSupported)
        {
            MessageBox.Show(owner.IsVisible ? owner : null!, "This version of Windows can't capture a window. Windows 10 version 1903 or newer can.", "Mirror Wall", MessageBoxButton.OK, MessageBoxImage.Information);
            return Task.FromResult<PickedWindow?>(null);
        }
        try
        {
            var window = new WindowPickerWindow(owner.IsVisible ? owner : null);
            window.ShowDialog();
            if (window.Chosen is not { } chosen) return Task.FromResult<PickedWindow?>(null);
            if (WindowCatalog.CreateItem(chosen) is not { } item)
            {
                MessageBox.Show(owner.IsVisible ? owner : null!, "That window isn't there any more, or Windows won't let Mirror Wall capture it.", "Mirror Wall", MessageBoxButton.OK, MessageBoxImage.Information);
                return Task.FromResult<PickedWindow?>(null);
            }
            return Task.FromResult<PickedWindow?>(new PickedWindow(chosen, item));
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Window picker: {error.Message}");
            return Task.FromResult<PickedWindow?>(null);
        }
    }
}

/// <summary>The window list: a card for each window, with its picture, title and program.</summary>
internal sealed class WindowPickerWindow : Window
{
    private readonly StackPanel body = new() { Margin = new Thickness(12, 4, 12, 12) };
    private readonly TextBox filter = new() { Padding = new Thickness(4), MinWidth = 220 };
    private readonly Button choose = new() { Content = "Choose", IsDefault = true, IsEnabled = false, Padding = new Thickness(18, 4, 18, 4), MinWidth = 90 };
    private readonly List<WindowCard> cards = new();
    private CancellationTokenSource? loading;
    private WindowCard? selected;

    /// <summary>What was chosen, once the window has closed with Choose (or a double click).</summary>
    public OpenWindow? Chosen { get; private set; }

    public WindowPickerWindow(Window? owner)
    {
        Title = "Choose a Window";
        Owner = owner;
        if (owner is StagePresenterWindow) StagePresenterWindow.SetDialogCaptureExclusion(this);
        Icon = Application.Current.MainWindow?.Icon;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        Width = 900;
        Height = 640;
        MinWidth = 520;
        MinHeight = 360;
        ShowInTaskbar = owner == null;

        var heading = new TextBlock { Text = "Choose a window to show", FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var refresh = new Button { Content = "Refresh", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(8, 0, 0, 0) };
        refresh.Click += (_, _) => Reload();
        filter.ToolTip = "Type part of a window's title or its program's name to narrow the list.";
        filter.TextChanged += (_, _) => ApplyFilter();
        var top = new DockPanel { Margin = new Thickness(12, 12, 12, 8) };
        DockPanel.SetDock(refresh, Dock.Right);
        top.Children.Add(refresh);
        DockPanel.SetDock(filter, Dock.Right);
        top.Children.Add(filter);
        top.Children.Add(heading);

        var cancel = new Button { Content = "Cancel", IsCancel = true, Padding = new Thickness(18, 4, 18, 4), MinWidth = 90, Margin = new Thickness(8, 0, 0, 0) };
        choose.Click += (_, _) => Accept();
        var hint = new TextBlock
        {
            Text = "Mirror Wall remembers the window by its program and title, and finds it again the next time it opens. A minimized window can be chosen too, but its picture only moves while it's restored.",
            FontSize = 11,
            Opacity = 0.7,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        buttons.Children.Add(choose);
        buttons.Children.Add(cancel);
        var footer = new DockPanel { Margin = new Thickness(12) };
        DockPanel.SetDock(buttons, Dock.Right);
        footer.Children.Add(buttons);
        footer.Children.Add(hint);

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        var line = new Separator { Margin = new Thickness(0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        DockPanel.SetDock(line, Dock.Bottom);
        root.Children.Add(line);
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body });
        Content = root;

        Loaded += (_, _) =>
        {
            filter.Focus();
            Reload();
        };
        Closed += (_, _) => loading?.Cancel();
    }

    private void Accept()
    {
        if (selected == null) return;
        Chosen = selected.Window;
        DialogResult = true;
    }

    private void Select(WindowCard? card)
    {
        if (selected != null) selected.IsSelected = false;
        selected = card;
        if (card != null) card.IsSelected = true;
        choose.IsEnabled = card != null;
    }

    /// <summary>Lists the windows again and starts getting their pictures.</summary>
    private void Reload()
    {
        loading?.Cancel();
        var cancel = new CancellationTokenSource();
        loading = cancel;
        string? keep = selected?.Window.Handle.ToString();
        Select(null);
        cards.Clear();
        body.Children.Clear();

        var windows = WindowCatalog.Windows();
        var screens = WindowCatalog.Screens();
        var windowPanel = new WrapPanel();
        var screenPanel = new WrapPanel();
        foreach (var window in windows) AddCard(windowPanel, window);
        foreach (var screen in screens) AddCard(screenPanel, screen);
        body.Children.Add(Heading("Windows"));
        body.Children.Add(windowPanel);
        if (windows.Count == 0) body.Children.Add(new TextBlock { Text = "No windows are open.", Opacity = 0.7, Margin = new Thickness(4, 4, 0, 0) });
        if (screens.Count > 0)
        {
            body.Children.Add(Heading("Screens"));
            body.Children.Add(screenPanel);
        }
        if (keep != null && cards.FirstOrDefault(card => card.Window.Handle.ToString() == keep) is { } same) Select(same);
        ApplyFilter();
        _ = LoadPicturesAsync(cards.ToList(), cancel.Token);
    }

    private static TextBlock Heading(string text) =>
        new() { Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Opacity = 0.8, Margin = new Thickness(4, 10, 0, 6) };

    private void AddCard(WrapPanel panel, OpenWindow window)
    {
        var card = new WindowCard(window);
        card.MouseLeftButtonDown += (_, e) =>
        {
            Select(card);
            if (e.ClickCount >= 2) Accept();
        };
        cards.Add(card);
        panel.Children.Add(card);
    }

    private void ApplyFilter()
    {
        string text = filter.Text.Trim();
        foreach (var card in cards)
        {
            bool shown = text.Length == 0
                || card.Window.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                || card.Window.ProgramName.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                || card.Window.Program.Contains(text, StringComparison.OrdinalIgnoreCase);
            card.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        }
        if (selected is { Visibility: not Visibility.Visible }) Select(null);
    }

    /// <summary>Icons at once, then each window's picture as Windows gives it, a few at a time.</summary>
    private async Task LoadPicturesAsync(List<WindowCard> toLoad, CancellationToken cancel)
    {
        foreach (var card in toLoad)
        {
            if (WindowCatalog.IconOf(card.Window) is { } icon) card.SetIcon(icon);
        }
        using var gate = new SemaphoreSlim(3);
        var work = toLoad.Where(card => !card.Window.IsMinimized).Select(async card =>
        {
            try
            {
                await gate.WaitAsync(cancel);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            try
            {
                var picture = await Task.Run(() => WindowThumbnails.CaptureAsync(card.Window, 360, cancel), cancel);
                if (picture != null && !cancel.IsCancellationRequested) await Dispatcher.InvokeAsync(() => card.SetPicture(picture));
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                gate.Release();
            }
        });
        try { await Task.WhenAll(work); }
        catch (Exception error) when (error is OperationCanceledException or ObjectDisposedException) { }
    }
}

/// <summary>One window in the list.</summary>
internal sealed class WindowCard : Border
{
    private readonly Image picture = new() { Stretch = Stretch.Uniform };
    private readonly Image icon = new() { Width = 40, Height = 40, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly Image smallIcon = new() { Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
    private bool isSelected;

    public OpenWindow Window { get; }

    public WindowCard(OpenWindow window)
    {
        Window = window;
        Width = 204;
        Margin = new Thickness(4);
        Padding = new Thickness(4);
        CornerRadius = new CornerRadius(8);
        BorderThickness = new Thickness(2);
        BorderBrush = Brushes.Transparent;
        Background = new SolidColorBrush(Color.FromArgb(18, 128, 128, 128));
        Cursor = Cursors.Hand;
        ToolTip = window.IsScreen ? window.Title : $"{window.Title}\n{window.ProgramName}";
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);

        var glyph = new TextBlock
        {
            FontFamily = (FontFamily)Application.Current.Resources["Icons"],
            Text = Glyphs.Window,
            FontSize = 30,
            Opacity = 0.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var screenArea = new Grid { Height = 118, Background = new SolidColorBrush(Color.FromArgb(60, 0, 0, 0)) };
        screenArea.Children.Add(glyph);
        screenArea.Children.Add(icon);
        screenArea.Children.Add(picture);
        icon.Visibility = Visibility.Collapsed;
        picture.Visibility = Visibility.Collapsed;
        this.glyph = glyph;
        if (window.IsMinimized)
        {
            screenArea.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(200, 0, 0, 0)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(6),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
                Child = new TextBlock { Text = "Minimized", Foreground = Brushes.White, FontSize = 11 },
            });
        }
        var clip = new Border { CornerRadius = new CornerRadius(5), ClipToBounds = true, Child = screenArea };

        var titleRow = new DockPanel { Margin = new Thickness(2, 6, 2, 0) };
        DockPanel.SetDock(smallIcon, Dock.Left);
        titleRow.Children.Add(smallIcon);
        titleRow.Children.Add(new TextBlock { Text = window.Title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        var info = new StackPanel();
        info.Children.Add(clip);
        info.Children.Add(titleRow);
        info.Children.Add(new TextBlock
        {
            Text = window.IsScreen ? $"{window.Width}×{window.Height}" : window.ProgramName,
            FontSize = 11,
            Opacity = 0.65,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(2, 1, 2, 2),
        });
        Child = info;
    }

    private readonly TextBlock glyph;

    public bool IsSelected
    {
        get => isSelected;
        set
        {
            isSelected = value;
            BorderBrush = value ? SystemColors.HighlightBrush : Brushes.Transparent;
            Background = value ? new SolidColorBrush(Color.FromArgb(40, 0, 120, 215)) : new SolidColorBrush(Color.FromArgb(18, 128, 128, 128));
        }
    }

    /// <summary>The program's icon: next to the title, and in the picture's place until the picture comes.</summary>
    public void SetIcon(BitmapSource source)
    {
        smallIcon.Source = source;
        icon.Source = source;
        if (picture.Visibility != Visibility.Visible)
        {
            glyph.Visibility = Visibility.Collapsed;
            icon.Visibility = Visibility.Visible;
        }
    }

    public void SetPicture(BitmapSource source)
    {
        picture.Source = source;
        picture.Visibility = Visibility.Visible;
        icon.Visibility = Visibility.Collapsed;
        glyph.Visibility = Visibility.Collapsed;
    }
}

/// <summary>
/// One picture of a window, small, for the window list: a capture that lasts for one picture. A window
/// Windows has nothing to say about in a moment (a minimized one, or one that isn't redrawing) has none.
/// </summary>
internal static class WindowThumbnails
{
    public static async Task<BitmapSource?> CaptureAsync(OpenWindow window, int maxWidth, CancellationToken cancel)
    {
        var item = WindowCatalog.CreateItem(window);
        if (item == null) return null;
        Direct3D11CaptureFramePool? pool = null;
        GraphicsCaptureSession? session = null;
        try
        {
            var size = item.Size;
            if (size.Width < 1 || size.Height < 1) return null;
            var arrived = new TaskCompletionSource<Direct3D11CaptureFrame?>(TaskCreationOptions.RunContinuationsAsynchronously);
            pool = Direct3D11CaptureFramePool.CreateFreeThreaded(CaptureDevice.Get(), DirectXPixelFormat.B8G8R8A8UIntNormalized, 1, size);
            session = pool.CreateCaptureSession(item);
            try { session.IsCursorCaptureEnabled = false; } catch (Exception) { }
            try
            {
                if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) session.IsBorderRequired = false;
            }
            catch (Exception)
            {
            }
            pool.FrameArrived += (sender, _) =>
            {
                var frame = sender.TryGetNextFrame();
                if (frame != null && !arrived.TrySetResult(frame)) frame.Dispose();
            };
            session.StartCapture();
            var first = await Task.WhenAny(arrived.Task, Task.Delay(2000, cancel));
            if (first != arrived.Task) return null;
            using var picture = await arrived.Task;
            if (picture == null) return null;
            using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(picture.Surface, BitmapAlphaMode.Ignore);
            var content = picture.ContentSize;
            return Shrink(bitmap, Math.Min(bitmap.PixelWidth, content.Width), Math.Min(bitmap.PixelHeight, content.Height), maxWidth);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Window thumbnail: {error.Message}");
            return null;
        }
        finally
        {
            try { session?.Dispose(); } catch (Exception) { }
            try { pool?.Dispose(); } catch (Exception) { }
        }
    }

    /// <summary>The picture made smaller by whole steps, each new pixel the average of a few of the old.</summary>
    private static BitmapSource? Shrink(SoftwareBitmap bitmap, int width, int height, int maxWidth)
    {
        if (width < 1 || height < 1) return null;
        int stride;
        using (var locked = bitmap.LockBuffer(BitmapBufferAccessMode.Read))
        {
            stride = locked.GetPlaneDescription(0).Stride;
        }
        var buffer = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyToBuffer(System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.AsBuffer(buffer));
        int step = Math.Max(1, (int)Math.Ceiling(width / (double)maxWidth));
        int smallWidth = Math.Max(1, width / step), smallHeight = Math.Max(1, height / step);
        // Looks at a few pixels of each block rather than all of them: enough for a small picture.
        int sample = Math.Max(1, step / 3);
        var pixels = new byte[smallWidth * smallHeight * 4];
        for (int y = 0; y < smallHeight; y++)
        {
            for (int x = 0; x < smallWidth; x++)
            {
                int blue = 0, green = 0, red = 0, count = 0;
                for (int dy = 0; dy < step; dy += sample)
                {
                    int row = (y * step + dy) * stride;
                    for (int dx = 0; dx < step; dx += sample)
                    {
                        int at = row + (x * step + dx) * 4;
                        blue += buffer[at];
                        green += buffer[at + 1];
                        red += buffer[at + 2];
                        count++;
                    }
                }
                int to = (y * smallWidth + x) * 4;
                pixels[to] = (byte)(blue / count);
                pixels[to + 1] = (byte)(green / count);
                pixels[to + 2] = (byte)(red / count);
                pixels[to + 3] = 255;
            }
        }
        var result = BitmapSource.Create(smallWidth, smallHeight, 96, 96, PixelFormats.Bgr32, null, pixels, smallWidth * 4);
        result.Freeze();
        return result;
    }
}
