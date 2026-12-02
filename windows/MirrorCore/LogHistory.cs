using System.Globalization;

namespace MirrorWall.Core;

/// <summary>
/// Keeps old slot logs for a month, like the Mac app. The current log stays at Logs\slot-N.log;
/// when a slot starts again, or a new day begins, it moves to Logs\History as
/// "slot-N 2026-11-30 14.57.54.log" (when it started), and history older than 30 days, or beyond
/// 1 GB, is deleted.
/// </summary>
public static class LogHistory
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);
    public const long MaxBytes = 1_000_000_000;
    public const string FolderName = "History";

    /// <summary>A finished log's name in the history folder.</summary>
    public static string ArchivedName(int slot, DateTime started) =>
        $"slot-{slot} {started.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture)}.log";

    /// <summary>When a log began, from the time stamp its first line starts with
    /// ("2026-11-30 14:57:54.025 Started: …"), if it has one.</summary>
    public static DateTime? StartDate(string firstLine) =>
        firstLine.Length >= 23 && DateTime.TryParseExact(firstLine[..23], "yyyy-MM-dd HH:mm:ss.fff",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var started) ? started : null;

    public sealed record Entry(string Name, DateTime Modified, long Bytes);

    /// <summary>The history files to delete: those last written more than <paramref name="maxAge"/>
    /// ago, then the oldest until the rest fit in <paramref name="maxBytes"/>.</summary>
    public static List<string> Expired(IEnumerable<Entry> entries, DateTime now, TimeSpan? maxAge = null, long maxBytes = MaxBytes)
    {
        var age = maxAge ?? MaxAge;
        long kept = 0;
        var expired = new List<string>();
        foreach (var entry in entries.OrderByDescending(e => e.Modified))
        {
            if (now - entry.Modified > age || kept + entry.Bytes > maxBytes) expired.Add(entry.Name);
            else kept += entry.Bytes;
        }
        return expired;
    }

    /// <summary>Moves the log at <paramref name="log"/> into <paramref name="history"/>, named for
    /// when it started, then deletes expired history. Does nothing if there's no log there yet.</summary>
    public static void Archive(string log, int slot, string history)
    {
        try
        {
            if (!File.Exists(log)) return;
            Directory.CreateDirectory(history);
            var info = new FileInfo(log);
            if (info.Length == 0)
            {
                File.Delete(log);
            }
            else
            {
                var started = StartDate(FirstLine(log)) ?? info.LastWriteTime;
                string name = ArchivedName(slot, started);
                string destination = Path.Combine(history, name);
                for (int copy = 2; File.Exists(destination); copy++)
                    destination = Path.Combine(history, name.Replace(".log", $" ({copy}).log"));
                File.Move(log, destination);
            }
            Prune(history);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Deletes history files that are too old, or too many.</summary>
    public static void Prune(string history)
    {
        if (!Directory.Exists(history)) return;
        var entries = new DirectoryInfo(history).GetFiles("*.log").Select(f => new Entry(f.Name, f.LastWriteTime, f.Length));
        foreach (var name in Expired(entries, DateTime.Now))
        {
            try { File.Delete(Path.Combine(history, name)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static string FirstLine(string path)
    {
        using var reader = new StreamReader(path);
        var buffer = new char[64];
        int read = reader.Read(buffer, 0, buffer.Length);
        return new string(buffer, 0, read);
    }
}
