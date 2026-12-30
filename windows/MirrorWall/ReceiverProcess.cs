using System.Diagnostics;
using System.Text;
using System.Windows.Threading;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>
/// Runs one uxplay process and streams its output lines. The packaged uxplay is patched to write
/// its log unbuffered (windows/receiver/uxplay-windows.patch), so lines arrive as they happen
/// rather than in blocks, which on the Mac left the app many seconds behind.
/// </summary>
internal sealed class ReceiverProcess
{
    public static ReceiverStops Stops { get; } = new();
    private readonly Process process;
    private readonly TaskCompletionSource processExited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? exitAndDrain;
    private volatile bool stopping;
    private readonly Dispatcher dispatcher;
    private readonly Action<string> onLine;
    private readonly Action<int> onExit;

    /// <summary>Both callbacks arrive on the UI thread.</summary>
    public ReceiverProcess(string executable, IEnumerable<string> arguments, Action<string> onLine, Action<int> onExit)
    {
        this.onLine = onLine;
        this.onExit = onExit;
        dispatcher = Dispatcher.CurrentDispatcher;
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(executable) ?? "",
        };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);

        var inherited = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>()
            .ToDictionary(entry => (string)entry.Key, entry => (string?)entry.Value ?? "", StringComparer.OrdinalIgnoreCase);
        Directory.CreateDirectory(AppPaths.Cache);
        var environment = PackagedReceiver.Environment(executable, inherited, Path.Combine(AppPaths.Cache, "gstreamer-registry.bin"), Directory.Exists);
        if (environment != null)
        {
            info.Environment.Clear();
            foreach (var (key, value) in environment) info.Environment[key] = value;
        }

        process = new Process { StartInfo = info, EnableRaisingEvents = true };
        process.Exited += (_, _) => processExited.TrySetResult();
        process.OutputDataReceived += (_, e) => Received(e.Data);
        process.ErrorDataReceived += (_, e) => Received(e.Data);
    }

    public void Start()
    {
        process.Start();
        try
        {
            Native.EndWithApp(process);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        finally
        {
            // Even a failure setting up the readers leaves a child that Stop must reap.
            exitAndDrain = ObserveExitAsync();
        }
    }

    private async Task ObserveExitAsync()
    {
        // A descendant can keep the pipes open after uxplay releases its ports. Only put
        // a deadline on the remaining output once the process itself has exited.
        await processExited.Task.ConfigureAwait(false);
        using var drain = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try { await process.WaitForExitAsync(drain.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (drain.IsCancellationRequested)
        {
            Trace.TraceWarning("Timed out draining uxplay output");
        }
        int status = process.ExitCode;
        _ = dispatcher.BeginInvoke(() => onExit(status));
    }

    /// <summary>Close stdin now and give uxplay time to quit without holding up other slots.</summary>
    public void Stop(int slot)
    {
        if (exitAndDrain == null || stopping) return;
        stopping = true;
        try { process.StandardInput.Close(); }
        catch (IOException) { }
        Stops.Track(slot, FinishStopAsync(exitAndDrain));
    }

    private async Task FinishStopAsync(Task finished)
    {
        if (await Task.WhenAny(processExited.Task, Task.Delay(1500)).ConfigureAwait(false) != processExited.Task)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { } // already gone
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or AggregateException)
            {
                // A descendant may have disappeared or refused access. Still end uxplay itself.
                try { process.Kill(); }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception failure) { Trace.TraceError(failure.Message); }
            }
        }
        await finished.ConfigureAwait(false);
    }

    private void Received(string? line)
    {
        if (stopping || string.IsNullOrEmpty(line)) return;
        line = line.TrimEnd('\r');
        dispatcher.BeginInvoke(() => onLine(line));
    }
}

/// <summary>Where the app keeps its files.</summary>
internal static class AppPaths
{
    internal static string? DataDirectoryOverride { get; set; }

    /// <summary>%APPDATA%\Mirror Wall: settings and standby pictures.</summary>
    public static string Data => DataDirectoryOverride ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Mirror Wall");

    /// <summary>%LOCALAPPDATA%\Mirror Wall: GStreamer's plugin registry and the slots' logs.</summary>
    public static string Cache => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mirror Wall");

    public static string Logs => Path.Combine(Cache, "Logs");

    /// <summary>The folder MirrorWall.exe is in.</summary>
    public static string App => AppContext.BaseDirectory;
}
