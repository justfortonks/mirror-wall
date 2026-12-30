using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>The scene file dialogs, source choices and Stage background pictures.</summary>
internal sealed class ScenePresetWindow : Window
{
    private const string FileFilter = "Mirror Wall Scenes|*." + ScenePreset.FileExtension;
    private const int MaximumPictureSide = 10000;
    private const int ExportPictureSide = 3840;
    private static readonly Choice Later = new("Choose Later");
    private static readonly Choice Skip = new("Skip");
    private static readonly Choice NewSlot = new("New Slot", CreatesSlot: true);

    private sealed record Choice(string Title, Slot? Slot = null, OpenWindow? Window = null, CameraDevice? Camera = null,
        bool CreatesSlot = false, string? ToolTip = null)
    {
        public bool Swaps => Slot != null || Window != null;
    }

    private sealed class Row(string id, ComboBox combo, Choice choice)
    {
        public string Id { get; } = id;
        public ComboBox Combo { get; } = combo;
        public Choice Selected { get; set; } = choice;
    }

    private readonly List<Row> rows = [];
    private readonly StackPanel entries = new();
    private readonly int capacity;
    private bool refreshing;

    private ScenePresetWindow(Window owner, ScenePreset preset, IReadOnlyList<Slot> slots, int capacity,
        IReadOnlyList<OpenWindow> windows, IReadOnlyList<CameraDevice> cameras, IReadOnlyDictionary<string, string> cameraNames)
    {
        this.capacity = capacity;
        Title = "Import scenes";
        Owner = owner;
        if (owner is StagePresenterWindow) StagePresenterWindow.SetDialogCaptureExclusion(this);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SizeToContent = SizeToContent.Height;
        Width = 490;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;

        var devices = cameras.Select(camera => new ScenePreset.CameraOption(camera.Id, camera.Name, cameraNames.GetValueOrDefault(camera.Id))).ToArray();
        var suggestions = preset.Suggest(slots.Select(slot => slot.Config).ToArray(), capacity,
            windows.Select(window => (window.ToCandidate(), window.ProgramName)).ToArray(), devices);

        if (preset.Phones.Count > 0)
        {
            var options = slots.Select(slot => new Choice(slot.PhoneName is { } phone ? $"{slot.Name} ({phone})" : slot.Name, Slot: slot)).ToList();
            if (capacity > 0) options.Add(NewSlot);
            options.Add(Skip);
            AddHeading("Phones");
            foreach (var phone in preset.Phones)
            {
                var suggested = suggestions.Phones[phone.Id];
                var choice = suggested.NewSlot ? NewSlot : options.FirstOrDefault(option => option.Slot?.Id == suggested.SlotId && option.Slot != null) ?? Skip;
                AddRow(phone.Id, phone.Name, phone.Name, options, choice);
            }
        }

        var rowNames = preset.RemapRowNames();
        if (rowNames.Windows.Count > 0)
        {
            var options = new List<Choice> { Later };
            options.AddRange(windows.Select(window => new Choice(Shorten(window.DisplayName), Window: window, ToolTip: window.DisplayName)));
            AddHeading("Windows");
            foreach (var row in rowNames.Windows)
            {
                string? suggested = suggestions.Windows.GetValueOrDefault(row.Id);
                var choice = options.FirstOrDefault(option => option.Window?.ToCandidate().Id == suggested) ?? Later;
                AddRow(row.Id, row.Title, row.ToolTip, options, choice);
            }
        }

        if (rowNames.Cameras.Count > 0)
        {
            var options = new List<Choice> { Later };
            options.AddRange(cameras.Zip(ScenePreset.CameraChoiceNames(devices), (camera, name) => new Choice(name, Camera: camera)));
            AddHeading("Cameras");
            foreach (var row in rowNames.Cameras)
            {
                string? suggested = suggestions.Cameras.GetValueOrDefault(row.Id);
                var choice = options.FirstOrDefault(option => option.Camera?.Id == suggested) ?? Later;
                AddRow(row.Id, row.Title, row.ToolTip, options, choice);
            }
        }

        var ok = new Button { Content = "Import", IsDefault = true, Padding = new Thickness(14, 4, 14, 4), MinWidth = 80 };
        ok.Click += (_, _) => DialogResult = true;
        var cancel = new Button
        {
            Content = "Cancel", IsCancel = true, Padding = new Thickness(14, 4, 14, 4), MinWidth = 80, Margin = new Thickness(8, 0, 0, 0),
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var stack = new StackPanel { Margin = new Thickness(16) };
        stack.Children.Add(new TextBlock { Text = Title, FontSize = 15, FontWeight = FontWeights.SemiBold });
        stack.Children.Add(new ScrollViewer
        {
            Content = entries, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 6, 0, 0),
        });
        stack.Children.Add(buttons);
        Content = stack;
        Refresh();
    }

    private void AddHeading(string name) =>
        entries.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 4) });

    private void AddRow(string id, string name, string toolTip, IReadOnlyList<Choice> choices, Choice selected)
    {
        var row = new DockPanel { Margin = new Thickness(0, 0, 4, 6) };
        row.Children.Add(new TextBlock
        {
            Text = name, ToolTip = toolTip, Width = 150, Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var combo = new ComboBox { MinHeight = 28, MaxDropDownHeight = 320 };
        AutomationProperties.SetName(combo, name);
        foreach (var choice in choices)
        {
            combo.Items.Add(new ComboBoxItem { Content = choice.Title, Tag = choice, ToolTip = choice.ToolTip ?? choice.Title });
        }
        row.Children.Add(combo);
        entries.Children.Add(row);
        var entry = new Row(id, combo, selected);
        rows.Add(entry);
        combo.SelectionChanged += (_, _) => Select(entry);
    }

    private void Select(Row row)
    {
        if (refreshing || row.Combo.SelectedItem is not ComboBoxItem { Tag: Choice choice }) return;
        if (!choice.CreatesSlot || row.Selected.CreatesSlot || rows.Count(other => other.Selected.CreatesSlot) < capacity)
        {
            if (choice.Swaps && rows.FirstOrDefault(other => other != row && other.Selected == choice) is { } swap)
                swap.Selected = row.Selected;
            row.Selected = choice;
        }
        Refresh();
    }

    private void Refresh()
    {
        refreshing = true;
        int newSlots = rows.Count(row => row.Selected.CreatesSlot);
        foreach (var row in rows)
        {
            foreach (ComboBoxItem item in row.Combo.Items)
            {
                var choice = (Choice)item.Tag;
                bool selected = row.Selected == choice;
                item.IsEnabled = !choice.CreatesSlot || selected || newSlots < capacity;
                if (selected) row.Combo.SelectedItem = item;
            }
            row.Combo.ToolTip = row.Selected.ToolTip ?? row.Selected.Title;
        }
        refreshing = false;
    }

    private static string Shorten(string title) => title.Length > WindowFeedName.LongestTitle
        ? title[..WindowFeedName.LongestTitle].TrimEnd() + "…" : title;

    public static void Export(Window owner, string backgroundsFolder, Func<Func<string, byte[]?>, ScenePreset> makePreset)
    {
        string? temporary = null;
        try
        {
            var dialog = new SaveFileDialog
            {
                Filter = FileFilter, DefaultExt = ScenePreset.FileExtension, AddExtension = true,
                FileName = "Mirror Wall Scenes." + ScenePreset.FileExtension,
            };
            if (dialog.ShowDialog(owner) != true) return;

            long pictureBytes = 0;
            var preset = makePreset(name =>
            {
                var bytes = ReadExportPicture(backgroundsFolder, name);
                if (bytes == null) return null;
                pictureBytes += (bytes.LongLength + 2) / 3 * 4;
                if (pictureBytes > ScenePreset.MaximumFileSize) throw new PresetTooLargeException();
                return bytes;
            });
            string path = Path.Combine(Path.GetDirectoryName(dialog.FileName)!, Guid.NewGuid().ToString("N") + ".tmp");
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                temporary = path;
                preset.Encode(output);
                if (output.Length > ScenePreset.MaximumFileSize) throw new PresetTooLargeException();
            }
            File.Move(path, dialog.FileName, overwrite: true);
            temporary = null;
        }
        catch (PresetTooLargeException)
        {
            ShowError(owner, "Couldn't export scenes", "The scenes file is larger than 200 MB.");
        }
        catch (ScenePreset.ReadException)
        {
            ShowError(owner, "Couldn't export scenes", "The scenes exceed the preset file limits or contain invalid data.");
        }
        catch (Exception error)
        {
            ShowError(owner, "Couldn't save the scenes file", error.Message);
        }
        finally
        {
            if (temporary != null) DeleteFile(temporary);
        }
    }

    private sealed class PresetTooLargeException : Exception;

    public static async Task ImportAsync(Window owner, StageController stage, SlotStore store, string backgroundsFolder)
    {
        var dialog = new OpenFileDialog { Filter = FileFilter, DefaultExt = ScenePreset.FileExtension, Multiselect = false };
        if (dialog.ShowDialog(owner) != true) return;

        ScenePreset preset;
        try
        {
            string path = dialog.FileName;
            preset = await Task.Run(() => ReadPreset(path));
        }
        catch (ScenePreset.ReadException error) when (error.NewerVersion)
        {
            ShowError(owner, "This file was made by a newer Mirror Wall. Update Mirror Wall to import it.");
            return;
        }
        catch (Exception error) when (error is ScenePreset.ReadException || IsFileError(error))
        {
            ShowError(owner, "This isn't a Mirror Wall scenes file, or it's damaged.");
            return;
        }

        var open = ListWindows(preset.Windows.Count > 0);
        var cameras = preset.Cameras.Count > 0 ? await DevicesAsync(stage) : [];
        if (!owner.IsVisible) return;
        var choices = new Dictionary<string, Choice>();
        if (preset.Phones.Count + preset.Windows.Count + preset.Cameras.Count > 0)
        {
            var slots = store.Slots.ToArray();
            int capacity = store.CanAddSlot ? SlotStore.MaxSlots - slots.Length : 0;
            var remap = new ScenePresetWindow(owner, preset, slots, capacity, open, cameras, stage.Model.CameraNames);
            if (remap.ShowDialog() != true) return;
            choices = remap.rows.ToDictionary(row => row.Id, row => row.Selected);
        }

        var currentWindows = choices.Values.Any(choice => choice.Window != null) ? ListWindows(true) : [];
        var pickedWindows = new Dictionary<string, OpenWindow>();
        foreach (var (id, choice) in choices)
        {
            if (choice.Window is not { } original) continue;
            var window = currentWindows.FirstOrDefault(window => window.Handle == original.Handle &&
                window.IsScreen == original.IsScreen && window.Program == original.Program && window.ProgramPath == original.ProgramPath);
            if (window != null) pickedWindows.Add(id, window);
        }

        var pickedCameras = new Dictionary<string, ScenePreset.ResolvedSource>();
        if (choices.Values.Any(choice => choice.Camera != null))
        {
            var currentCameras = await DevicesAsync(stage);
            if (!owner.IsVisible) return;
            foreach (var (id, choice) in choices)
            {
                if (choice.Camera is not { } original) continue;
                var camera = currentCameras.FirstOrDefault(camera => camera.Id == original.Id);
                if (camera != null)
                    pickedCameras.Add(id, new ScenePreset.ResolvedSource(camera.Id, camera.Name, stage.Model.CameraNames.GetValueOrDefault(camera.Id)));
            }
        }

        var images = new Dictionary<string, string>();
        bool completed = false;
        try
        {
            try
            {
                if (preset.Images.Count > 0) Directory.CreateDirectory(backgroundsFolder);
                foreach (var picture in preset.Images)
                {
                    string name = Guid.NewGuid().ToString("N") + "." + picture.Extension;
                    using var output = new FileStream(Path.Combine(backgroundsFolder, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    images.Add(picture.Id, name);
                    output.Write(picture.Data);
                }
            }
            catch (Exception error) when (IsFileError(error))
            {
                ShowError(owner, "Couldn't save the Stage background pictures", error.Message);
                return;
            }

            var phones = new Dictionary<string, int>();
            foreach (var phone in preset.Phones)
            {
                if (!choices.TryGetValue(phone.Id, out var choice)) continue;
                var slot = choice.CreatesSlot ? store.AddSlot(phone.Name) : choice.Slot;
                if (slot != null && store.Slots.Contains(slot)) phones.Add(phone.Id, slot.Id);
            }
            stage.AppendImportedScenes(preset, phones, pickedWindows, currentWindows, pickedCameras, images);
            completed = true;
        }
        finally
        {
            if (!completed)
            {
                var used = stage.Model.UsedBackgroundImages.ToHashSet();
                foreach (string name in images.Values.Where(name => !used.Contains(name)))
                    DeleteFile(Path.Combine(backgroundsFolder, name));
            }
        }
    }

    private static IReadOnlyList<OpenWindow> ListWindows(bool needed) =>
        needed ? WindowCatalog.Windows().Concat(WindowCatalog.Screens()).ToArray() : [];

    private static Task<IReadOnlyList<CameraDevice>> DevicesAsync(StageController stage) =>
        stage.Cameras.Count > 0 ? Task.FromResult(stage.Cameras) : StageCameraSource.DevicesAsync();

    private static ScenePreset ReadPreset(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        long size = input.Length;
        if (size > ScenePreset.MaximumFileSize) throw new ScenePreset.ReadException();
        byte[] data = new byte[(int)size];
        input.ReadExactly(data);
        if (input.ReadByte() != -1) throw new ScenePreset.ReadException();
        // A BOM is optional for UTF-8 files.
        var utf8 = data.AsSpan();
        if (utf8.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) utf8 = utf8[3..];
        return ScenePreset.Decode(utf8, ValidatePicture);
    }

    private static BitmapDecoder DecodePicture(Stream stream) => BitmapDecoder.Create(stream,
        BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);

    private static void ValidatePicture(ScenePreset.Image picture)
    {
        using var stream = new MemoryStream(picture.Data, writable: false);
        var decoder = DecodePicture(stream);
        if ((picture.Extension == "png" ? decoder is not PngBitmapDecoder : decoder is not JpegBitmapDecoder) ||
            decoder.Frames.Count == 0) throw new ScenePreset.ReadException();
        var frame = decoder.Frames[0];
        int width = frame.PixelWidth, height = frame.PixelHeight;
        if (width is < 1 or > MaximumPictureSide || height is < 1 or > MaximumPictureSide)
            throw new ScenePreset.ReadException();

        // WPF can read dimensions before decoding pixels. Read all rows to check that the image decodes.
        var pixels = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        int stride = width * 4;
        const int rowsAtATime = 64;
        var buffer = new byte[stride * Math.Min(height, rowsAtATime)];
        for (int y = 0; y < height; y += rowsAtATime)
            pixels.CopyPixels(new Int32Rect(0, y, width, Math.Min(height - y, rowsAtATime)), buffer, stride, 0);
    }

    private static byte[]? ReadExportPicture(string folder, string name)
    {
        if (name != Path.GetFileName(name)) return null;
        try
        {
            using var stream = File.OpenRead(Path.Combine(folder, name));
            var decoder = DecodePicture(stream);
            if (decoder.Frames.Count == 0) return null;
            var frame = decoder.Frames[0];
            int width = frame.PixelWidth, height = frame.PixelHeight;
            if (width <= 0 || height <= 0) return null;

            bool alpha = frame.Format == PixelFormats.Bgra32 || frame.Format == PixelFormats.Pbgra32 ||
                frame.Format == PixelFormats.Rgba64 || frame.Format == PixelFormats.Prgba64 ||
                frame.Format == PixelFormats.Rgba128Float || frame.Format == PixelFormats.Prgba128Float ||
                frame.Palette?.Colors.Any(color => color.A < 255) == true;
            var format = alpha ? PixelFormats.Bgra32 : PixelFormats.Bgr24;
            BitmapSource pixels = new FormatConvertedBitmap(frame, format, null, 0);
            int longest = Math.Max(width, height);
            if (longest > ExportPictureSide)
            {
                double scale = (double)ExportPictureSide / longest;
                double xScale = Math.Max(1, Math.Round(width * scale)) / width;
                double yScale = Math.Max(1, Math.Round(height * scale)) / height;
                pixels = new TransformedBitmap(pixels, new ScaleTransform(xScale, yScale));
                // The scaler can return its preferred pixel format.
                if (pixels.Format != format) pixels = new FormatConvertedBitmap(pixels, format, null, 0);
            }

            int stride = pixels.PixelWidth * (format.BitsPerPixel / 8);
            var buffer = new byte[stride * pixels.PixelHeight];
            pixels.CopyPixels(buffer, stride, 0);
            var clean = BitmapSource.Create(pixels.PixelWidth, pixels.PixelHeight, 96, 96, format, null, buffer, stride);
            BitmapEncoder encoder = alpha ? new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = 90 };
            encoder.Frames.Add(BitmapFrame.Create(clean));
            using var output = new MemoryStream();
            encoder.Save(output);
            return output.ToArray();
        }
        catch (Exception error) when (IsFileError(error))
        {
            Debug.WriteLine($"Stage background export: {error.Message}");
            return null;
        }
    }

    private static bool IsFileError(Exception error) => error is IOException or UnauthorizedAccessException or NotSupportedException
        or ArgumentException or InvalidOperationException or FileFormatException or System.Runtime.InteropServices.COMException;

    private static void DeleteFile(string path)
    {
        try { File.Delete(path); }
        catch (Exception error) when (IsFileError(error)) { Debug.WriteLine(error.Message); }
    }

    internal static void ShowError(Window owner, string title, string? detail = null)
    {
        try
        {
            string message = detail == null ? title : title + "\n\n" + detail;
            if (owner.IsVisible) MessageBox.Show(owner, message, "Mirror Wall", MessageBoxButton.OK, MessageBoxImage.Warning);
            else MessageBox.Show(message, "Mirror Wall", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (InvalidOperationException error) { Debug.WriteLine(error.Message); }
    }
}
