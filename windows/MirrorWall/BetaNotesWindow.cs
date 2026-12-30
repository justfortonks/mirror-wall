using System.Text;
using System.Windows;
using System.Windows.Controls;
using MirrorWall.Core;

namespace MirrorWall;

internal sealed class BetaNotesWindow : Window
{
    public static void ShowIfNeeded(Window wall)
    {
        if (Updater.Current is not { Beta: not null } build || ReadNotes() is not { } markdown) return;
        var notes = BetaNotes.Parse(markdown);
        var settings = Settings.Current;
        if (!notes.ShouldShow(build.Beta != null, settings.LastShownBetaNotes)) return;

        var window = new BetaNotesWindow(build, notes.Items);
        if (wall.IsVisible && wall.WindowState != WindowState.Minimized)
        {
            window.Owner = wall;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        window.Show();
        // Use the wall for placement, then let the two windows stack independently.
        if (window.Owner != null) window.Owner = null;
        settings.LastShownBetaNotes = notes.Text;
        settings.Save();
    }

    private static string? ReadNotes()
    {
        try
        {
            using var stream = typeof(BetaNotesWindow).Assembly.GetManifestResourceStream("BETA_NOTES.md");
            if (stream == null) return null;
            using var reader = new StreamReader(stream, new UTF8Encoding(true, true), detectEncodingFromByteOrderMarks: false);
            return reader.ReadToEnd();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return null;
        }
    }

    internal BetaNotesWindow(BuildNumber build, IReadOnlyList<string> items)
    {
        Title = $"What to Test in {build.Version}";
        Width = 420;
        MaxHeight = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        // Not owned by the wall, so the taskbar is how to find it again behind other windows.
        ShowInTaskbar = true;

        var list = new StackPanel();
        foreach (string item in items)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 6, 6) };
            row.Children.Add(new TextBlock { Text = "•", Margin = new Thickness(0, 0, 8, 0) });
            row.Children.Add(new TextBlock { Text = item, TextWrapping = TextWrapping.Wrap });
            list.Children.Add(row);
        }
        var scroll = new ScrollViewer
        {
            Content = list,
            MaxHeight = 328,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var done = new Button
        {
            Content = "Done", IsDefault = true, IsCancel = true, Padding = new Thickness(14, 4, 14, 4),
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0),
        };
        done.Click += (_, _) => Close();

        var root = new DockPanel { Margin = new Thickness(16) };
        DockPanel.SetDock(done, Dock.Bottom);
        root.Children.Add(done);
        root.Children.Add(scroll);
        Content = root;
    }
}
