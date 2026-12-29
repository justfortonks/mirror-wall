using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using MirrorWall.Core;

namespace MirrorWall;

internal sealed class StreamDeckSupport
{
    private const string UpgradeCode = "{01432FFB-C9DB-40F6-8E32-575FB514874C}";
    private readonly SlotStore store;
    private readonly Action statusChanged;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer launchTimer = new(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(1) };
    private readonly StreamDeckSetup.InstallWait install = new();
    private bool prompting;
    private bool stopping;

    public StreamDeckSupport(SlotStore store, Action statusChanged)
    {
        this.store = store;
        this.statusChanged = statusChanged;
        timer.Tick += (_, _) => Poll();
        launchTimer.Tick += (_, _) => TryLaunchUpdate();
    }

    public bool Waiting => install.Status == StreamDeckSetup.WaitStatus.Waiting;
    public string? StatusText => install.StatusText;

    private static TimeSpan Now => TimeSpan.FromMilliseconds(Environment.TickCount64);

    public void OfferLaunchUpdate()
    {
        if (store.StreamDeckEnabled && !stopping) launchTimer.Start();
    }

    private void TryLaunchUpdate()
    {
        if (store.StageIsOpen || Waiting || prompting || ComponentDispatcher.IsThreadModal) return;
        var windows = Application.Current.Windows.OfType<Window>().Where(window => window.IsVisible).ToArray();
        // Some dialogs, such as the app updater's progress window, aren't modal.
        if (windows.Any(window => window is not (MainWindow or SettingsWindow or PopOutWindow or LogWindow or WindowFeedsWindow)))
            return;
        var foreground = Native.GetForegroundWindow();
        var owner = windows.FirstOrDefault(window =>
            window.IsActive && window.WindowState != WindowState.Minimized && new WindowInteropHelper(window).Handle == foreground);
        if (owner == null) return;

        var (decision, _, plugin, bundled, content) = FindSetup();
        var settings = Settings.Current;
        string? id = StreamDeckSetup.LaunchUpdateId(store.StreamDeckEnabled, decision, bundled, content,
            settings.StreamDeckDeclinedUpdate);
        if (id != null && Native.GetForegroundWindow() != foreground) return;
        launchTimer.Stop();
        if (id == null || bundled is not { } version) return;

        prompting = true;
        try
        {
            bool update = PluginNotice.Show(owner, "Update the Stream Deck plugin?",
                "This version of Mirror Wall comes with a newer Stream Deck plugin. Do you want to update it now?",
                "The Stream Deck app may ask you to confirm.", "Update", "Not Now", window => window.DialogResult = true);
            if (stopping) return;
            if (update) OpenPlugin(owner, plugin, version, updating: true);
            else
            {
                settings.StreamDeckDeclinedUpdate = id;
                settings.Save();
            }
        }
        finally { prompting = false; }
    }

    public void SetEnabled(Window owner, bool on)
    {
        if (stopping) return;
        if (!on)
        {
            launchTimer.Stop();
            CancelWait();
            store.SetStreamDeckEnabled(false);
            return;
        }
        if (store.StreamDeckEnabled || Waiting || prompting) return;
        CancelWait();
        prompting = true;
        try { OfferSetup(owner); }
        finally { prompting = false; }
    }

    public void Stop()
    {
        stopping = true;
        launchTimer.Stop();
        CancelWait();
    }

    private void CancelWait()
    {
        if (install.Status == StreamDeckSetup.WaitStatus.Idle) return;
        timer.Stop();
        install.Cancel();
        statusChanged();
    }

    private void OfferSetup(Window owner)
    {
        var (decision, appVersion, plugin, bundled, _) = FindSetup();
        switch (decision.Result)
        {
            case StreamDeckSetup.Result.AppMissing:
            case StreamDeckSetup.Result.AppTooOld:
                bool missing = decision.Result == StreamDeckSetup.Result.AppMissing;
                string title = missing ? "Stream Deck app needed" : "Stream Deck app needs an update";
                string text = missing
                    ? "Stream Deck support needs Elgato's Stream Deck app, version 7.1 or later, and it isn't installed on this PC."
                    : $"Stream Deck support needs Elgato's Stream Deck app, version 7.1 or later. This PC has version {appVersion}.";
                string hint = missing
                    ? "Install it from Elgato's site, then turn this on again. Mirror Wall will then offer to install its plugin."
                    : "Update it from Elgato's site, then turn this on again.";
                if (Confirm(owner, title, text, hint, "Open Elgato's Site") && !stopping)
                    Open(StreamDeckSetup.DownloadsUrl);
                break;
            case StreamDeckSetup.Result.InstallPlugin:
            case StreamDeckSetup.Result.UpdatePlugin:
                bool update = decision.Result == StreamDeckSetup.Result.UpdatePlugin;
                string pluginTitle = update ? "Update the Stream Deck plugin?" : "Install the Stream Deck plugin?";
                string pluginText = update
                    ? "Stream Deck support needs a newer version of the Mirror Wall plugin. Do you want to update it now?"
                    : "Stream Deck support needs the Mirror Wall plugin in Elgato's Stream Deck app. Do you want to install it now?";
                string button = bundled == null ? "Get the Plugin" : (update ? "Update" : "Install");
                if (!Confirm(owner, pluginTitle, pluginText, "The Stream Deck app may ask you to confirm.", button) || stopping)
                    return;
                if (bundled is not { } version)
                {
                    Open(LatestRelease.PageUrl.AbsoluteUri);
                }
                else
                {
                    OpenPlugin(owner, plugin, version);
                }
                break;
            case StreamDeckSetup.Result.Ready:
                store.SetStreamDeckEnabled(true);
                break;
        }
    }

    private void OpenPlugin(Window owner, string plugin, StreamDeckSetup.Version version, bool updating = false)
    {
        if (!Open(plugin))
        {
            MessageBox.Show(owner, "Mirror Wall couldn't open the Stream Deck plugin.", "Mirror Wall",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        install.Begin(version, Now, updating);
        timer.Start();
        statusChanged();
    }

    private void Poll()
    {
        if (!Waiting) return;
        bool enable = install.EnablesSupportOnSuccess;
        bool ready = install.Poll(PluginVersion(InstalledFolder()), Now);
        if (Waiting) return;
        timer.Stop();
        if (ready && enable) store.SetStreamDeckEnabled(true);
        else statusChanged();
    }

    private static bool Confirm(Window owner, string title, string text, string hint, string button) =>
        PluginNotice.Show(owner, title, text, hint, button, "Cancel", window => window.DialogResult = true);

    private static bool Open(string path)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            return true;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    private static (StreamDeckSetup.App App, string? Version) FindApp()
    {
        try
        {
            bool found = false;
            string? latestText = null;
            StreamDeckSetup.Version? latest = null;
            var product = new StringBuilder(39);
            var text = new StringBuilder(64);
            for (uint index = 0; MsiEnumRelatedProducts(UpgradeCode, 0, index, product) == 0; index++)
            {
                found = true;
                uint size = (uint)text.Capacity;
                if (MsiGetProductInfo(product.ToString(), "VersionString", text, ref size) == 0
                    && StreamDeckSetup.Version.Parse(text.ToString()) is { } version
                    && (latest == null || version.CompareTo(latest.Value) > 0))
                {
                    latest = version;
                    latestText = text.ToString();
                }
            }
            if (found) return (StreamDeckSetup.App.Installed(latest), latestText);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            // Still check the usual install location.
        }
        try
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrEmpty(root))
            {
                string exe = Path.Combine(root, "Elgato", "StreamDeck", "StreamDeck.exe");
                if (File.Exists(exe))
                {
                    string? version = null;
                    try { version = FileVersionInfo.GetVersionInfo(exe).FileVersion; }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or Win32Exception) { }
                    return (StreamDeckSetup.App.Installed(StreamDeckSetup.Version.Parse(version)), version);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }
        return (StreamDeckSetup.App.NotInstalled, null);
    }

    private static (StreamDeckSetup.Decision Decision, string? AppVersion, string Plugin,
        StreamDeckSetup.Version? Bundled, string? Content) FindSetup()
    {
        var (app, appVersion) = FindApp();
        string folder = Path.Combine(AppPaths.App, "stream-deck");
        string plugin = Path.Combine(folder, StreamDeckSetup.PluginFile);
        var bundled = File.Exists(plugin) ? PluginVersion(folder) : null;
        string? content = ContentId(folder);
        string? installed = InstalledFolder();
        var decision = StreamDeckSetup.Decide(app, PluginVersion(installed), bundled, ContentId(installed), content);
        return (decision, appVersion, plugin, bundled, content);
    }

    private static string? InstalledFolder()
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return string.IsNullOrEmpty(root) ? null
            : Path.Combine(root, "Elgato", "StreamDeck", "Plugins", StreamDeckSetup.PluginFolder);
    }

    private static StreamDeckSetup.Version? PluginVersion(string? folder)
    {
        if (folder == null) return null;
        try { return StreamDeckSetup.ManifestVersion(File.ReadAllBytes(Path.Combine(folder, "manifest.json"))); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { return null; }
    }

    private static string? ContentId(string? folder)
    {
        if (folder == null) return null;
        try
        {
            string id = File.ReadAllText(Path.Combine(folder, "content.txt")).Trim();
            return id.Length == 0 ? null : id;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { return null; }
    }

    [DllImport("msi.dll", EntryPoint = "MsiEnumRelatedProductsW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiEnumRelatedProducts(string upgradeCode, uint reserved, uint index, [Out] StringBuilder productCode);

    [DllImport("msi.dll", EntryPoint = "MsiGetProductInfoW", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint MsiGetProductInfo(string productCode, string property, [Out] StringBuilder value, ref uint size);
}
