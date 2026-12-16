using System.Globalization;
using System.Text;

namespace MirrorWall.Core;

public enum LiteSaveKind { Screenshot, Recording }

/// <summary>Only the current process remembers a choice. A cancelled replacement leaves it unset.</summary>
public sealed class LiteFolders
{
    private readonly Dictionary<LiteSaveKind, string> folders = new();

    public string? Get(LiteSaveKind kind, Func<string, bool> writable, Func<string?> choose)
    {
        if (folders.TryGetValue(kind, out string? folder) && writable(folder)) return folder;
        folders.Remove(kind);
        folder = choose();
        if (folder == null) return null;
        if (!writable(folder)) throw new IOException("The folder isn’t writable.");
        return folders[kind] = folder;
    }
}

public static class LiteFiles
{
    // Apply Windows rules on every platform, including when running the tests on a Mac.
    public static string Safe(string? phone)
    {
        var result = new StringBuilder();
        foreach (var rune in (phone ?? "").EnumerateRunes())
        {
            if (result.Length + rune.Utf16SequenceLength > 100) break;
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format ||
                (rune.IsAscii && "\\/:*?\"<>|".Contains((char)rune.Value)))
                result.Append('-');
            else result.Append(rune.ToString());
        }
        string name = result.ToString().Trim().TrimEnd(' ', '.');
        if (name.Length == 0) return "iPhone";
        string device = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (device.Length == 4 && (device[..3] is "COM" or "LPT") && "0123456789¹²³".Contains(device[3])))
            return "_" + name;
        return name;
    }

    /// <summary>Claim the file atomically, even if another program is saving at the same time.</summary>
    public static FileStream Create(string folder, string? phone, DateTime time, LiteSaveKind kind)
    {
        string stem = Safe(phone) + " " + time.ToString("yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture);
        string ext = kind == LiteSaveKind.Screenshot ? ".png" : ".mp4";
        for (int number = 1; ; number++)
        {
            string path = Path.Combine(folder, stem + (number == 1 ? "" : $" {number}") + ext);
            try { return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
            catch (IOException) when (File.Exists(path) || Directory.Exists(path)) { }
        }
    }
}
