namespace MirrorWall;

internal sealed partial class SlotRecorder
{
    private int part;
    private DateTime startedAt = DateTime.Now;
    /// <summary>The recording's name without its part number, e.g. "iPhone 2026-10-11 21.05.33",
    /// picked when its first file starts so no other recording has it.</summary>
    private string stem = "";

    /// <summary>Finishes the current file and stops for good, waiting until the file is complete.</summary>
    public void Close()
    {
        EndFile();
        work.CompleteAdding();
        thread.Join(5000);
    }

    private void Start(int side)
    {
        part++;
        if (part == 1)
        {
            startedAt = DateTime.Now;
            stem = FileNames.Claim(Stem(BaseName, startedAt), folder, ".mp4");
        }
        string path = Path.Combine(folder, FileName(stem, part));
        try
        {
            Directory.CreateDirectory(folder);
            writer = new Mp4Writer(path, side);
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
