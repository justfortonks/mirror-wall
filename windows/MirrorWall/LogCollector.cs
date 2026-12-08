using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>
/// Collect Logs…: puts the slots' logs, the logs Android phones sent, and the last week of older
/// logs into one zip on the Desktop, and shows it in File Explorer, ready to attach to a message.
/// </summary>
internal static class LogCollector
{
    private static bool busy;

    /// <summary><paramref name="summary"/> is one line per slot, for the note in the zip saying what
    /// Mirror Wall was doing.</summary>
    public static async void Collect(Window? owner, IEnumerable<string> summary)
    {
        if (busy) return;
        busy = true;
        string logs = AppPaths.Logs;
        try
        {
            string note = MakeNote(summary);
            string zip = await Task.Run(() => MakeZip(logs, note));
            Native.ShowFile(zip);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            string text = $"Mirror Wall couldn't collect the logs.\n\n{error.Message}\n\nThey are still in {logs}, which Open Logs Folder opens.";
            if (owner?.IsVisible == true) MessageBox.Show(owner, text, "Collect Logs", MessageBoxButton.OK, MessageBoxImage.Warning);
            else MessageBox.Show(text, "Collect Logs", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            busy = false;
        }
    }

    /// <summary>A text file for the top of the zip: which Mirror Wall made it, on what, and what each kind of file is.</summary>
    private static string MakeNote(IEnumerable<string> summary)
    {
        string version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "a development build";
        var lines = new List<string>
        {
            $"Mirror Wall logs, collected {DateTime.Now:yyyy-MM-dd HH:mm:ss}",
            $"Mirror Wall {version} on {RuntimeInformation.OSDescription}",
            $"Computer: {(SlotStore.ComputerName is { Length: > 0 } computer ? computer : Environment.MachineName)}",
            "",
            "Slots when these were collected:",
        };
        lines.AddRange(summary.Select(line => "  " + line));
        lines.Add("");
        lines.Add("slot-N.log is slot N's log since it last started.");
        lines.Add("phone-<name>-<id>.log is the log an Android phone sent when it connected or stopped sharing.");
        lines.Add("camera.log is the Stage as a camera, as the app saw it; camera-service-camera.log is the same, from Windows' camera service.");
        lines.Add($"History holds slot logs from the last {LogBundle.HistoryDays} days that were replaced since.");
        lines.Add("");
        return string.Join("\r\n", lines);
    }

    /// <summary>Zips the logs into the Desktop, or the Documents folder or the logs folder itself if
    /// the Desktop can't be written to.</summary>
    private static string MakeZip(string logs, string note)
    {
        var now = DateTime.Now;
        string name = LogBundle.Name(now);
        var found = new List<LogBundle.Entry>();
        if (Directory.Exists(logs))
        {
            foreach (string path in Directory.EnumerateFiles(logs, "*", SearchOption.AllDirectories))
            {
                var info = new FileInfo(path);
                found.Add(new LogBundle.Entry(Path.GetRelativePath(logs, path).Replace('\\', '/'), info.LastWriteTime, info.Length));
            }
        }
        var files = LogBundle.Choose(found, now);

        var places = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            logs,
        }.Where(place => place.Length > 0);
        Exception? failure = null;
        foreach (string place in places)
        {
            string zip = Path.Combine(place, name + ".zip");
            try
            {
                Write(zip, logs, files, name, note);
                return zip;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                failure = error;
                try { File.Delete(zip); } catch (Exception) { }
            }
        }
        throw failure ?? new IOException("There was nowhere to save the zip.");
    }

    private static void Write(string zip, string logs, List<LogBundle.Entry> files, string name, string note)
    {
        using var stream = new FileStream(zip, FileMode.Create, FileAccess.ReadWrite);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var file in files)
        {
            FileStream source;
            try
            {
                // The slots are still writing to these, so ask only to read and let them carry on.
                source = new FileStream(Path.Combine(logs, file.Path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                continue; // a log that went away meanwhile
            }
            using (source)
            {
                var entry = archive.CreateEntry($"{name}/{file.Path}", CompressionLevel.Optimal);
                entry.LastWriteTime = file.Modified;
                using var target = entry.Open();
                source.CopyTo(target);
            }
        }
        // The camera's own log, written by the Windows service that runs it, so it isn't in the logs folder.
        string common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Mirror Wall");
        foreach (string log in new[] { "camera.log", "camera.log.old" })
        {
            try
            {
                using var source = new FileStream(Path.Combine(common, log), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var entry = archive.CreateEntry($"{name}/camera-service-{log}", CompressionLevel.Optimal);
                using var target = entry.Open();
                source.CopyTo(target);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // no camera log (the camera was never used), or one that can't be read
            }
        }
        var about = archive.CreateEntry($"{name}/About these logs.txt", CompressionLevel.Optimal);
        using var writer = new StreamWriter(about.Open());
        writer.Write(note);
    }
}
