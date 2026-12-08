using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using MirrorWall.Core;

namespace MirrorWall;

// MARK: One picture on the Stage

/// <summary>
/// What one item shows: a phone, a window or a camera, or a placeholder saying what's missing. Kept
/// from one drawing to the next, so a picture isn't rebuilt each time something changes. The Stage's
/// window draws one of these per item; so does the Stage as a camera (<see cref="StageCameraScene"/>),
/// which only differs by having no window to choose a window for.
/// </summary>
internal sealed class StageItemView
{
    private readonly StageController controller;
    private readonly Func<Window?> owner;
    private readonly bool showsNotices;
    private StageItem item = null!;
    private string mode = "";
    private Image? picture;
    private Border? notice;
    private Grid? screen;
    private PhoneBezelFrame? bezelFrame;
    private Slot? slot;

    /// <param name="showsNotices">Whether to say on a picture why it has stopped (a minimized window). That's for the
    /// person at the PC, not for what an app gets from the Stage as a camera.</param>
    public StageItemView(StageController controller, Func<Window?> owner, bool showsNotices = true)
    {
        this.controller = controller;
        this.owner = owner;
        this.showsNotices = showsNotices;
    }

    /// <summary>The picture, where the Stage puts it.</summary>
    public Grid Element { get; } = new();

    private StageController Controller => controller;

    private void ChooseWindow(StageItem item)
    {
        if (owner() is { } window) Controller.ChooseWindow(item, window);
    }

    /// <summary>Whether this shows the item's own picture, as opposed to a placeholder saying what's missing
    /// ("Choose Window…", "Waiting for a phone…"). What goes out as a camera leaves placeholders out.</summary>
    public bool ShowsPicture => mode.EndsWith("-picture", StringComparison.Ordinal) || mode.StartsWith("phone:", StringComparison.Ordinal);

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
                    () => ChooseWindow(item)));
            }
            else
            {
                Show($"window-missing:{item.DisplayName}", () => Placeholder(Glyphs.Window, item.DisplayName,
                    "Choose the window to show here.", "Choose Window…",
                    () => ChooseWindow(item)));
            }
        }
        else if (source.State == StageSourceState.Stopped)
        {
            string reason = source.StoppedReason ?? "This window isn't being captured any more.";
            Show($"window-stopped:{item.DisplayName}:{reason}", () => Placeholder(Glyphs.Window, item.DisplayName, reason, "Choose Another Window…",
                () => ChooseWindow(item)));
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
            notice.Visibility = showsNotices && source is StageWindowSource { IsMinimized: true } ? Visibility.Visible : Visibility.Collapsed;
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
