using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using MirrorWall.Core;

namespace MirrorWall;

public partial class LiteWindow
{
    private readonly LiteFolders folders = new();
    private readonly object recorderGate = new();
    private SlotRecorder? recorder;
    private bool armed, choosing;
    private double since, clearAt;

    private void UpdateBar()
    {
        ScreenshotButton.IsEnabled = ScreenshotMenu.IsEnabled = connection.HasPicture && !selfTest;
        string title = armed ? "Stop Recording" : connection.HasPicture ? "Start Recording" : "Record When a Phone Connects";
        RecordButton.Content = RecordMenu.Header = title;
        RecordButton.IsEnabled = RecordMenu.IsEnabled = !selfTest;
        Recording.Visibility = VisibleWhen(armed);
        int seconds = (int)(Clock.Now - since);
        if (armed) Elapsed.Text = $"{seconds / 60}:{seconds % 60:00}";
        if (Clock.Now >= clearAt) Status.Visibility = Visibility.Collapsed;
    }

    private void Notify(string text, int seconds)
    {
        Status.Text = text;
        Status.Visibility = Visibility.Visible;
        clearAt = Clock.Now + seconds;
    }

    private void SaveError(string reason) => Notify($"Couldn’t save: {reason}", 8);

    private string? Folder(LiteSaveKind kind) => folders.Get(kind, Writable, () =>
    {
        var dialog = new OpenFolderDialog
        {
            Title = kind == LiteSaveKind.Screenshot ? "Save screenshots to" : "Save recordings to",
            AddToRecent = false,
        };
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    });

    private bool Writable(string folder)
    {
        if (!Directory.Exists(folder)) return false;
        // Never save user files into either of the trees removed on exit.
        string unpack = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MirrorWallLite");
        if (Inside(folder, unpack) || (temp != null && Inside(folder, temp))) return false;
        try
        {
            using var probe = new FileStream(Path.Combine(folder, Path.GetRandomFileName()), FileMode.CreateNew,
                FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static bool Inside(string folder, string root) =>
        (Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar)
            .StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private void TakeScreenshot(object sender, RoutedEventArgs e)
    {
        if (!connection.HasPicture || renderer.CurrentPicture() is not { } picture) return;
        // A modal chooser continues pumping receiver events, even a disconnect.
        string? phone = connection.Phone;
        DateTime taken = DateTime.Now;
        try
        {
            if (Folder(LiteSaveKind.Screenshot) is not { } folder || stopped) return;
            var bitmap = BitmapSource.Create(picture.Width, picture.Height, 96, 96, PixelFormats.Bgr32, null, picture.Pixels, picture.Stride);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var file = LiteFiles.Create(folder, phone, taken, LiteSaveKind.Screenshot))
                encoder.Save(file);
            Notify("Screenshot saved", 2);
        }
        catch (Exception error) { SaveError(error.Message); }
        finally { picture.Release(); }
    }

    private void ToggleRecording(object sender, RoutedEventArgs e)
    {
        if (armed)
        {
            armed = false;
            EndFile();
        }
        else
        {
            try
            {
                if (Folder(LiteSaveKind.Recording) is not { } folder || stopped) return;
                armed = true;
                since = Clock.Now;
                if (connection.HasPicture) BeginFile(folder);
            }
            catch (Exception error) { SaveError(error.Message); }
        }
        UpdateBar();
    }

    private void BeginFile(string? folder = null)
    {
        if (choosing || recorder != null) return;
        choosing = true;
        try
        {
            // On reconnect, check for a missing drive before accepting frames again.
            folder ??= Folder(LiteSaveKind.Recording);
            if (folder == null) { armed = false; return; }
            if (stopped || !armed || !connection.HasPicture) return;
            var current = new SlotRecorder(folder, connection.Phone ?? "iPhone");
            current.OnError = reason => Dispatcher.InvokeAsync(() =>
            {
                if (stopped) return;
                if (current == recorder)
                {
                    armed = false;
                    EndFile();
                    UpdateBar();
                }
                SaveError(reason);
            });
            lock (recorderGate)
            {
                recorder = current;
                // A still screen may never send another frame.
                if (renderer.CurrentPicture() is { } picture)
                {
                    try { current.Append(picture, null, Clock.Now); }
                    finally { picture.Release(); }
                }
            }
        }
        catch (Exception error)
        {
            armed = false;
            EndFile();
            SaveError(error.Message);
        }
        finally
        {
            choosing = false;
            UpdateBar();
        }
    }

    private void Append(Picture picture)
    {
        lock (recorderGate) recorder?.Append(picture, picture.RtpTimestamp, Clock.Now);
    }

    private void EndFile()
    {
        SlotRecorder? previous;
        lock (recorderGate)
        {
            previous = recorder;
            recorder = null;
        }
        previous?.Close();
    }
}
