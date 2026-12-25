using MirrorWall.Core;

namespace MirrorWall;

internal sealed partial class SlotRecorder
{
    /// <summary>The recording's name without its part number, e.g. "iPhone 2026-10-11 21.05.33",
    /// picked when its first file starts so no other recording has it.</summary>
    private string stem = "";

    /// <summary>Stops for good and waits up to 15 seconds to finish the file. If an encoder or disk
    /// call stalls past the deadline, the fragmented MP4 still plays up to its last complete fragment.</summary>
    public void Close() => Close(waitForFinish: false);

    private void Start(int side, RecordingSource source)
    {
        int part = parts.BeginFile(source);
        if (part == 1)
        {
            stem = FileNames.Claim(Stem(source.Name, DateTime.Now), folder, ".mp4");
        }
        string path = Path.Combine(folder, FileName(stem, part));
        try
        {
            Directory.CreateDirectory(folder);
            writer = new Mp4Writer(path, side, failedEncoders);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or DllNotFoundException or NotSupportedException)
        {
            Report($"couldn't record to {Path.GetFileName(path)}: {error.Message}");
            writer = null;
        }
    }

    /// <summary>"iPhone 2026-10-11 21.05.33": the phone's name and when the recording started.</summary>
    public static string Stem(string baseName, DateTime startedAt) =>
        $"{FileNames.Safe(baseName)} {startedAt.ToString("yyyy-MM-dd HH.mm.ss", System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>"iPhone 2026-10-11 21.05.33.mp4", then "… part 2.mp4" and so on.</summary>
    public static string FileName(string stem, int part) => $"{stem}{(part > 1 ? $" part {part}" : "")}.mp4";
}
