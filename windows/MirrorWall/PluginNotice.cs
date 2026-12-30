using System.Windows;
using System.Windows.Controls;

namespace MirrorWall;

internal static class PluginNotice
{
    public static bool Show(Window owner, string title, string text, string hint, string primary, string cancel,
        Action<Window> accept)
    {
        var window = new Window
        {
            Title = title,
            Owner = owner.IsLoaded ? owner : null,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner.IsLoaded ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false,
        };
        var message = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Width = 380 };
        var detail = new TextBlock
        {
            Text = hint, TextWrapping = TextWrapping.Wrap, Width = 380,
            Margin = new Thickness(0, 10, 0, 0), Foreground = SystemColors.GrayTextBrush,
        };
        var install = new Button { Content = primary, IsDefault = true, Padding = new Thickness(14, 4, 14, 4) };
        install.Click += (_, _) => accept(window);
        var later = new Button { Content = cancel, IsCancel = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(install);
        buttons.Children.Add(later);
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(message);
        root.Children.Add(detail);
        root.Children.Add(buttons);
        window.Content = root;
        return window.ShowDialog() == true;
    }
}
