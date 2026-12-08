using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>
/// The Stage drawn again, off screen, at the size a camera sends: the same pictures in the same
/// places, over the same background, with the same caption bar, using the same drawing as the
/// Stage's window (<see cref="StageItemView"/>). It leaves out what's only for the person at the
/// PC: the control bar, edit handles and "Choose Window…" boxes. Whatever the Stage window's size
/// and shape, a camera's picture is always 16:9.
/// UI thread only.
/// </summary>
internal sealed class StageCameraScene
{
    public const int Width = 1280;
    public const int Height = 720;

    private readonly SlotStore store;
    private readonly StageController controller;
    private readonly Grid host = new() { Width = Width, Height = Height, Background = Brushes.Black, ClipToBounds = true };
    private readonly Border backdrop = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly Image backdropImage = new() { Stretch = Stretch.UniformToFill };
    private readonly Canvas canvas = new() { ClipToBounds = true };
    private readonly Border caption = new() { Background = new SolidColorBrush(Color.FromArgb(46, 0, 0, 0)), VerticalAlignment = VerticalAlignment.Bottom };
    private readonly Grid area = new() { ClipToBounds = true, VerticalAlignment = VerticalAlignment.Top };
    private readonly Dictionary<Guid, StageItemView> views = new();
    private readonly RenderTargetBitmap target = new(Width, Height, 96, 96, PixelFormats.Pbgra32);
    private string captionBuiltFrom = "";
    private double areaHeight = Height;

    public StageCameraScene(SlotStore store)
    {
        this.store = store;
        controller = store.Stage;
        RenderOptions.SetBitmapScalingMode(backdropImage, BitmapScalingMode.HighQuality);
        backdrop.Child = backdropImage;
        area.Children.Add(canvas);
        host.Children.Add(backdrop);
        host.Children.Add(area);
        host.Children.Add(caption);
        host.Measure(new Size(Width, Height));
        host.Arrange(new Rect(0, 0, Width, Height));
    }

    private StageModel Model => controller.Model;

    /// <summary>Draws the Stage as it is now into <paramref name="pixels"/> (BGRA, 1280 x 720, no padding).</summary>
    public void Render(byte[] pixels)
    {
        Update();
        // Not in a window, so nothing else lays it out: the pictures have moved or changed size.
        host.Measure(new Size(Width, Height));
        host.Arrange(new Rect(0, 0, Width, Height));
        target.Clear();
        target.Render(host);
        target.CopyPixels(pixels, Width * 4, 0);
    }

    /// <summary>Makes what's drawn match what the Stage says, as <c>StageWindow.Redraw</c> does for its window.</summary>
    private void Update()
    {
        double captionHeight = store.ShowsStageCaption ? Math.Min(64, Math.Max(34, Height * 0.085)) : 0;
        areaHeight = Height - captionHeight;
        area.Height = areaHeight;
        backdrop.Height = Height;
        caption.Height = captionHeight;
        caption.Visibility = captionHeight > 0 ? Visibility.Visible : Visibility.Collapsed;

        var placed = Model.PlacedItems(Width, areaHeight);
        var live = new HashSet<Guid>();
        for (int index = 0; index < placed.Count; index++)
        {
            var entry = placed[index];
            // Nothing to show yet: a placeholder on the Stage's own window, nothing in a camera's picture.
            if (!entry.HasPicture) continue;
            live.Add(entry.Id);
            if (!views.TryGetValue(entry.Id, out var view))
            {
                view = new StageItemView(controller, () => null, showsNotices: false);
                views[entry.Id] = view;
                canvas.Children.Add(view.Element);
            }
            view.Update(entry);
            view.Place(entry.Rect);
            view.Element.Visibility = view.ShowsPicture ? Visibility.Visible : Visibility.Collapsed;
            Panel.SetZIndex(view.Element, index);
        }
        foreach (var id in views.Keys.Where(id => !live.Contains(id)).ToList())
        {
            canvas.Children.Remove(views[id].Element);
            views.Remove(id);
        }

        DrawBackdrop();
        DrawCaption(placed);
    }

    private void DrawBackdrop()
    {
        var background = Model.Background;
        Brush fill = Themes.StageBackground();
        if (background?.Color is { } hex && StageColor.Components(hex) is { } parts)
        {
            fill = Themes.Frozen(Color.FromRgb((byte)Math.Round(parts.Red * 255), (byte)Math.Round(parts.Green * 255), (byte)Math.Round(parts.Blue * 255)));
        }
        if (!ReferenceEquals(backdrop.Background, fill) && !Equals(backdrop.Background, fill)) backdrop.Background = fill;
        var image = background?.Image is { } name ? controller.BackgroundImage(name) : null;
        if (backdropImage.Source != image) backdropImage.Source = image;
    }

    private void DrawCaption(IReadOnlyList<StagePlacedItem> placed)
    {
        double height = caption.Height;
        if (height <= 0)
        {
            captionBuiltFrom = "";
            caption.Child = null;
            return;
        }
        var names = placed.Select(entry => controller.SlotFor(entry.Item)).OfType<Slot>().Select(slot => slot.PhoneName ?? slot.Name).ToList();
        string state = $"{Math.Round(height)}|{string.Join("|", names)}";
        if (state == captionBuiltFrom) return;
        captionBuiltFrom = state;
        caption.Child = StageWindow.Caption(height, names);
    }
}
