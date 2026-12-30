using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MirrorWall;

/// <summary>The opaque screen that covers the Stage until standby ends.</summary>
internal sealed class StageStandby : Grid
{
    private readonly Image picture = new() { Stretch = Stretch.UniformToFill };
    private readonly Image icon = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock message = new()
    {
        Text = "We'll be right back", FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center,
    };
    private readonly StackPanel fallback = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    public StageStandby(Action end)
    {
        Background = Themes.Frozen(Color.FromRgb(12, 12, 12));
        ClipToBounds = true;
        Visibility = Visibility.Collapsed;
        icon.Source = new BitmapImage(new Uri("pack://application:,,,/AppIcon.png"));
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        fallback.Children.Add(icon);
        fallback.Children.Add(message);
        Children.Add(fallback);
        Children.Add(picture);
        EndButton = StageControls.StandbyButton(true, end);
        EndButton.MaxWidth = 300;
        EndButton.HorizontalAlignment = HorizontalAlignment.Stretch;
        EndButton.VerticalAlignment = VerticalAlignment.Top;
        EndButton.Margin = new Thickness(12, 36, 12, 0);
        EndButton.Opacity = 0;
        EndButton.IsHitTestVisible = false;
        EndButton.Focusable = false;
        Children.Add(EndButton);
        SizeChanged += (_, e) => Scale(e.NewSize);
        Scale(new Size(320, 180));
    }

    public Button EndButton { get; }

    public void ShowPicture(ImageSource? source)
    {
        picture.Source = source;
        picture.Visibility = source == null ? Visibility.Collapsed : Visibility.Visible;
        fallback.Visibility = source == null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Scale(Size size)
    {
        double scale = Math.Min(size.Width, size.Height);
        icon.Width = icon.Height = Math.Min(220, scale * 0.36);
        message.Margin = new Thickness(0, icon.Height * 0.15, 0, 0);
        message.FontSize = Math.Clamp(scale * 0.065, 16, 46);
        EndButton.HorizontalAlignment = size.Width >= 324 ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        EndButton.Width = size.Width >= 324 ? 300 : double.NaN;
    }
}
