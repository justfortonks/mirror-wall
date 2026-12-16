using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace MirrorWall;

internal static class Program
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(nint owner, string text, string caption, uint flags);

    private static int Main(string[] args)
    {
        bool test = args.Contains("--self-test");
        try
        {
            using var launcher = new Mutex(false, Instance.LauncherMutex);
            using var show = new EventWaitHandle(false, EventResetMode.AutoReset, Instance.ShowEvent);
            // The child has a separate mutex. It may outlive a killed launcher, or
            // already be running directly from the portable zip.
            if (!Instance.Take(launcher) || AppRunning())
            {
                if (test) TestLog.Write("Another launcher or viewer is running.");
                Instance.Activate();
                return test ? 1 : 0;
            }
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(local)) throw new IOException("Local application data is unavailable.");
            string root = Path.Combine(local, "MirrorWallLite");
            string app = Path.Combine(root, "app");
            // A launcher killed between CreateProcess and the child's mutex leaves
            // a mapped executable. Don't start deleting its dependencies in that gap.
            string executable = Path.Combine(app, "MirrorWallLite.exe");
            if (File.Exists(executable))
            {
                using var check = File.Open(executable, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            }
            Remove(root);
            try
            {
                Extract(app);
                var start = new ProcessStartInfo(executable)
                {
                    UseShellExecute = false,
                    WorkingDirectory = app,
                };
                foreach (string arg in args) start.ArgumentList.Add(arg);
                using var child = Process.Start(start) ?? throw new IOException("Couldn’t start Mirror Wall Lite.");
                child.WaitForExit();
                return child.ExitCode;
            }
            finally { Remove(root); }
        }
        catch (Exception error)
        {
            if (test) TestLog.Write($"Launcher failed: {error.Message}");
            else MessageBoxW(0, error.Message, "Mirror Wall Lite couldn’t start", 0x10);
            return 1;
        }
    }

    private static bool AppRunning()
    {
        if (!Mutex.TryOpenExisting(Instance.AppMutex, out var existing)) return false;
        existing.Dispose();
        return true;
    }

    private static void Extract(string app)
    {
        const string prefix = "MirrorWall Lite/";
        string destination = Directory.CreateDirectory(app).FullName + Path.DirectorySeparatorChar;
        using var payload = typeof(Program).Assembly.GetManifestResourceStream("app.zip")
            ?? throw new InvalidDataException("Missing application archive.");
        using var archive = new ZipArchive(payload, ZipArchiveMode.Read);
        foreach (var entry in archive.Entries)
        {
            string name = entry.FullName.Replace('\\', '/');
            if (name == prefix) continue;
            if (!name.StartsWith(prefix, StringComparison.Ordinal)) throw new InvalidDataException("Invalid archive folder.");
            string relative = name[prefix.Length..];
            if (Path.IsPathRooted(relative) || relative.Contains(':') ||
                relative.TrimEnd('/').Split('/').Any(part => part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ')))
                throw new InvalidDataException("Invalid archive path.");
            string target = Path.GetFullPath(Path.Combine(destination, relative));
            if (!target.StartsWith(destination, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Invalid archive path.");
            if (name.EndsWith('/')) Directory.CreateDirectory(target);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                entry.ExtractToFile(target, overwrite: false);
            }
        }
    }

    private static void Remove(string root)
    {
        // Antivirus and just-exited receiver processes can briefly hold a DLL open.
        for (int attempt = 0; Directory.Exists(root); attempt++)
        {
            try { Directory.Delete(root, recursive: true); return; }
            catch (Exception error) when (attempt < 30 && (error is IOException or UnauthorizedAccessException))
            {
                Thread.Sleep(100);
            }
        }
    }
}
