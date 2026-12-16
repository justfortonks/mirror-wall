using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using MirrorWall.Core;

namespace MirrorWall;

internal static partial class Native
{
    [DllImport("kernel32.dll")]
    private static extern bool IsProcessInJob(nint process, nint jobHandle, out bool member);

    [DllImport("kernel32.dll")]
    private static extern bool QueryInformationJobObject(nint jobHandle, int infoClass,
        out JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, uint size, nint returned);

    public static void AttachReceiver(Process child)
    {
        EndWithApp(child);
        if (job == IntPtr.Zero || !IsProcessInJob(child.Handle, job, out bool assigned) || !assigned ||
            !QueryInformationJobObject(job, JobObjectExtendedLimitInformation, out var limits,
                (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>(), 0) ||
            (limits.BasicLimitInformation.LimitFlags & JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE) == 0)
            throw new InvalidOperationException("Windows couldn’t manage the receiver process.");
    }

    [DllImport("kernel32.dll")]
    private static extern bool TerminateJobObject(IntPtr handle, uint exitCode);

    public static void KillReceiver(Process child)
    {
        // Lite owns just one receiver job, including the plugin scanner.
        if (job == IntPtr.Zero || !IsProcessInJob(child.Handle, job, out bool assigned) || !assigned ||
            !TerminateJobObject(job, 1)) child.Kill();
    }
}

/// <summary>Runs only the bundled receiver. Its arguments and output never go to disk.</summary>
internal sealed class ReceiverProcess
{
    public static readonly string Executable = Path.Combine(FFmpegLibraries.Folder, PackagedReceiver.ExecutableName);
    private readonly Process process = new();
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private bool started;

    public static bool Available(int port)
    {
        try
        {
            using var tcp = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { ExclusiveAddressUse = true };
            using var udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ExclusiveAddressUse = true };
            tcp.Bind(new IPEndPoint(IPAddress.Any, port));
            udp.Bind(new IPEndPoint(IPAddress.Any, port));
            return true;
        }
        catch (SocketException) { return false; }
    }

    public static UdpReceiver Listen(Action<byte[], int> receive)
    {
        // Let Windows choose. If another process wins the port, try a new one.
        for (int attempt = 0; ; attempt++)
        {
            int port;
            using (var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
                port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
            var udp = new UdpReceiver(port, receive);
            try { udp.Start(); return udp; }
            catch (SocketException) when (attempt < 4) { }
        }
    }

    public void Start(string[] arguments, string temp, Action<string> line, Action<int> exited)
    {
        var info = new ProcessStartInfo(Executable)
        {
            WorkingDirectory = FFmpegLibraries.Folder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        info.Arguments = LiteReceiver.CommandLine(arguments);
        // Keep a host GStreamer installation's registry, log files and debug options out.
        var inherited = info.Environment.Where(pair => !pair.Key.StartsWith("GST_", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(pair => pair.Key, pair => pair.Value ?? "", StringComparer.OrdinalIgnoreCase);
        var environment = PackagedReceiver.Environment(Executable, inherited, Path.Combine(temp, "registry.bin"), Directory.Exists)
            ?? throw new InvalidOperationException("Missing receiver plugins.");
        info.Environment.Clear();
        foreach (var pair in environment) info.Environment[pair.Key] = pair.Value;
        info.Environment["MIRROR_WALL_LITE_RTP"] = "1";
        info.Environment.Remove("MIRRORWALL_LITE_SELFTEST_LOG");
        foreach (string key in new[] { "HOME", "USERPROFILE", "XDG_CONFIG_HOME", "XDG_CACHE_HOME", "TMP", "TEMP" })
            info.Environment[key] = temp;

        process.StartInfo = info;
        void Read(object sender, DataReceivedEventArgs args)
        {
            if (!string.IsNullOrEmpty(args.Data)) dispatcher.InvokeAsync(() => line(args.Data));
        }
        process.OutputDataReceived += Read;
        process.ErrorDataReceived += Read;
        started = process.Start();
        if (!started) throw new InvalidOperationException("The receiver didn’t start.");
        Native.AttachReceiver(process);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        // WaitForExit drains the asynchronous reads. Dispose on the UI thread only
        // after the worker has finished taking the exit code.
        completion = Task.Run(() =>
        {
            process.WaitForExit();
            int code = process.ExitCode;
            dispatcher.InvokeAsync(() => exited(code));
        });
    }

    private Task? completion;
    public bool Running => started && !process.HasExited;

    public void Stop()
    {
        if (Running)
        {
            try { process.StandardInput.Close(); }
            catch (IOException) { }
            if (!process.WaitForExit(1500))
            {
                try { Native.KillReceiver(process); }
                catch (InvalidOperationException) { }
            }
        }
        completion?.GetAwaiter().GetResult();
        if (started) process.WaitForExit();
        started = false;
        process.Dispose();
    }
}
