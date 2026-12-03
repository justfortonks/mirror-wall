using System.Globalization;
using System.Text;

namespace MirrorWall.Core;

/// <summary>
/// An Android phone's recent log, like the Mac app's PhoneLog. Mirror Wall Cast (protocol 3 and
/// later) sends it when it connects and when it stops sharing, and it's saved next to the slots'
/// logs as "phone-&lt;name&gt;-&lt;id&gt;.log", so nobody has to photograph the phone's screen or share
/// the log by hand.
/// </summary>
public static class PhoneLog
{
    /// <summary>The most of a phone's log kept: its end, where the latest news is.</summary>
    public const int MaxBytes = 256 * 1024;
    /// <summary>How many phones' logs are kept; the least recently updated are deleted past this.</summary>
    public const int MaxFiles = 50;
    /// <summary>What a saved log's file name starts with.</summary>
    public const string FilePrefix = "phone-";

    /// <summary>"phone-HC50 Front Desk-3f9a.log": the phone's name made safe for a file name, then the
    /// last four letters or digits of its ID, because Android phones are often all just called by
    /// their model and must not write over each other.</summary>
    public static string FileName(string phoneName, string deviceId)
    {
        static bool IsSafe(char c) => char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_';
        string safe = new(phoneName.Select(c => IsSafe(c) ? c : '_').ToArray());
        string name = safe.Trim();
        if (name.Length > 40) name = name[..40].Trim();
        if (name.Length == 0) name = "Android phone";
        string id = new(deviceId.Where(char.IsLetterOrDigit).ToArray());
        string suffix = (id.Length > 4 ? id[^4..] : id).ToLowerInvariant();
        return FilePrefix + name + (suffix.Length == 0 ? "" : "-" + suffix) + ".log";
    }

    /// <summary>The log as text: the end of <paramref name="payload"/> (UTF-8) if it's more than
    /// <see cref="MaxBytes"/>, starting at the beginning of a line, with Windows line ends and stray
    /// NULs gone.</summary>
    public static string Text(ReadOnlySpan<byte> payload)
    {
        if (payload.Length > MaxBytes)
        {
            payload = payload[^MaxBytes..];
            int newline = payload.IndexOf((byte)'\n');
            if (newline >= 0) payload = payload[(newline + 1)..];
        }
        string text = Encoding.UTF8.GetString(payload).Replace("\r\n", "\n").Replace("\0", "");
        return text.TrimEnd('\n');
    }

    public static int LineCount(string text) => text.Length == 0 ? 0 : text.Split('\n').Length;

    /// <summary>The saved file: two lines saying whose log it is and when it came, then the phone's
    /// lines. The phone chooses its own name and model, so line ends in them are turned into spaces.</summary>
    public static string FileContents(string phoneName, string model, string slot, DateTime received, string log) =>
        string.Join("\n",
            $"Mirror Wall Cast log from {OneLine(phoneName)} ({OneLine(model)})",
            $"Received {received.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} by {OneLine(slot)}: the last {LineCount(log)} lines the phone kept",
            new string('-', 40),
            log,
            "");

    public sealed record Saved(string Path, int Lines);

    /// <summary>Saves a phone's log in <paramref name="folder"/>, replacing that phone's last one, and
    /// deletes the oldest phone logs beyond <see cref="MaxFiles"/>. Returns null, writing nothing, if
    /// the log is empty.</summary>
    public static Saved? Save(ReadOnlySpan<byte> payload, string phoneName, string model, string deviceId, string slot,
        string folder, DateTime? received = null)
    {
        string log = Text(payload);
        if (log.Length == 0) return null;
        Directory.CreateDirectory(folder);
        string path = System.IO.Path.Combine(folder, FileName(phoneName, deviceId));
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, FileContents(phoneName, model, slot, received ?? DateTime.Now, log), new UTF8Encoding(false));
        File.Move(temporary, path, overwrite: true);
        Prune(folder);
        return new Saved(path, LineCount(log));
    }

    /// <summary>Deletes the least recently updated phone logs once there are more than
    /// <paramref name="keep"/>, so a stranger on the network making up phone names can't fill the disk.</summary>
    public static void Prune(string folder, int keep = MaxFiles)
    {
        try
        {
            var logs = new DirectoryInfo(folder).GetFiles(FilePrefix + "*.log");
            if (logs.Length <= keep) return;
            foreach (var old in logs.OrderByDescending(f => f.LastWriteTimeUtc).Skip(keep))
            {
                try { old.Delete(); } catch (IOException) { }
            }
        }
        catch (IOException)
        {
        }
    }

    private static string OneLine(string text) =>
        new(text.Select(c => char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator ? ' ' : c).ToArray());
}
