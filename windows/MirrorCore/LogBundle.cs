using System.Globalization;

namespace MirrorWall.Core;

/// <summary>
/// Collect Logs…: which files go into the zip, and what it's called, like the Mac app. The zip
/// holds everything at the top of the logs folder (the slots' current logs, the phones' logs, the
/// crash log) and the last week of History, up to a size, so it stays small enough to send.
/// </summary>
public static class LogBundle
{
    /// <summary>How far back History goes into the bundle.</summary>
    public const int HistoryDays = 7;
    /// <summary>How much of History goes in, newest first.</summary>
    public const long MaxHistoryBytes = 50_000_000;

    /// <summary>A file in the logs folder. <paramref name="Path"/> is relative to it, with "/" between
    /// folders: "slot-1.log", "History/slot-1 2026-12-01 09.00.00.log".</summary>
    public sealed record Entry(string Path, DateTime Modified, long Bytes)
    {
        internal bool IsHistory => Path.StartsWith(LogHistory.FolderName + "/", StringComparison.Ordinal);
    }

    /// <summary>The files that go in the bundle, sorted by path.</summary>
    public static List<Entry> Choose(IEnumerable<Entry> files, DateTime now, int historyDays = HistoryDays, long maxHistoryBytes = MaxHistoryBytes)
    {
        var all = files.ToList();
        // An earlier bundle left in the logs folder (when the Desktop couldn't be written to) stays out.
        var chosen = all.Where(f => !f.IsHistory && !f.Path.Contains('/') && !f.Path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToList();
        long historyBytes = 0;
        var cutoff = now.AddDays(-historyDays);
        foreach (var file in all.Where(f => f.IsHistory).OrderByDescending(f => f.Modified))
        {
            if (file.Modified < cutoff || historyBytes + file.Bytes > maxHistoryBytes) continue;
            historyBytes += file.Bytes;
            chosen.Add(file);
        }
        return chosen.OrderBy(f => f.Path, StringComparer.Ordinal).ToList();
    }

    /// <summary>"Mirror Wall Logs 2026-12-03 10.15.20": the folder inside the zip, and the zip's name before ".zip".</summary>
    public static string Name(DateTime now) =>
        "Mirror Wall Logs " + now.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture);
}
