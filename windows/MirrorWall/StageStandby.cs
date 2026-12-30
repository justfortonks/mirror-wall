using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MirrorWall;

/// <summary>The opaque screen that covers the Stage until standby ends.</summary>
internal sealed class StageStandby : Grid
{
    private readonly Image picture = new() { Stretch = Stretch.UniformToFill };
    private readonly TextBlock message = new()
    {
        Text = "We'll be right back", FontWeight = FontWeights.SemiBold, Foreground = Brushes.White,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    public StageStandby(Action end)
    {
        Background = Themes.StageBackground();
        ClipToBounds = true;
        Visibility = Visibility.Collapsed;
        RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
        Children.Add(picture);
        Children.Add(message);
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

    public void ShowPicture(ImageSource? source, bool builtIn)
    {
        picture.Source = source;
        picture.Visibility = source == null ? Visibility.Collapsed : Visibility.Visible;
        message.Visibility = source == null || builtIn ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Scale(Size size)
    {
        double scale = Math.Min(size.Width, size.Height);
        message.FontSize = Math.Clamp(scale * 0.065, 16, 46);
        EndButton.HorizontalAlignment = size.Width >= 324 ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        EndButton.Width = size.Width >= 324 ? 300 : double.NaN;
    }
}
