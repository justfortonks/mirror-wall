using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>
/// OBS needs the Spout2 plugin to pick up a Spout feed. When a feed is turned on, offer to install
/// the plugin if it is missing.
/// </summary>
internal static class ObsSpoutPlugin
{
    private const string DownloadPage = "https://github.com/Off-World-Live/obs-spout2-plugin/releases/latest";
    private const string InstallerFile = "OBS_Spout2_Plugin_Install_v1.15.0.exe";

    /// <summary>
    /// True when the plugin's DLL is where its installer puts it: ProgramData\obs-studio\plugins
    /// (or wherever the installer was pointed, which it records in the registry), the user's own
    /// OBS plugins folder, or the obs-plugins folder of the OBS install (older versions).
    /// </summary>
    public static bool IsInstalled()
    {
        try
        {
            var obsFolders = RegistryFolders(@"SOFTWARE\OBS Studio", null)
                .Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "obs-studio"));
            return ObsSpoutPluginFiles.Candidates(
                PluginFolders(), RegistryFolders(@"SOFTWARE\Spout 2 OBS Plugin", "InstallDir"), obsFolders)
                .Any(File.Exists);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return true; // Can't tell: don't nag.
        }
    }

    private static IEnumerable<string> PluginFolders()
    {
        foreach (var root in new[] { Environment.SpecialFolder.CommonApplicationData, Environment.SpecialFolder.ApplicationData })
        {
            string plugins = Path.Combine(Environment.GetFolderPath(root), "obs-studio", "plugins");
            if (!Directory.Exists(plugins)) continue;
            foreach (string plugin in Directory.EnumerateDirectories(plugins))
            {
                yield return plugin;
            }
        }
    }

    /// <summary>A folder saved in HKLM under <paramref name="key"/>, in the 64- and 32-bit views.</summary>
    private static IEnumerable<string> RegistryFolders(string key, string? value)
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var opened = hive.OpenSubKey(key);
            if (opened?.GetValue(value) is string folder && folder.Length > 0) yield return folder;
        }
    }

    /// <summary>When a feed is turned on: offers the plugin if it's missing.</summary>
    public static void CheckWhenFeedTurnedOn(Window owner)
    {
        if (!IsInstalled()) ShowNotice(owner);
    }

    private static void ShowNotice(Window owner)
    {
        string installer = Path.Combine(AppPaths.App, "obs-spout2-plugin", InstallerFile);
        bool bundled = File.Exists(installer);
        var window = new Window
        {
            Title = "Spout2 plugin for OBS",
            Owner = owner.IsLoaded ? owner : null,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner.IsLoaded ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            ShowInTaskbar = false,
        };
        const string text = "OBS needs the free Spout2 plugin to show this feed, and it isn't installed on this PC. Mirror Wall is sending the feed anyway.";
        var message = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Width = 380 };
        var hint = new TextBlock
        {
            Text = "The plugin needs OBS 33 or later. Close OBS before installing the plugin. Once it's installed, add a Spout2 Capture source in OBS.",
            TextWrapping = TextWrapping.Wrap,
            Width = 380,
            Margin = new Thickness(0, 10, 0, 0),
            Foreground = SystemColors.GrayTextBrush,
        };
        var install = new Button
        {
            Content = bundled ? "Install Plugin" : "Get the Plugin",
            IsDefault = true,
            Padding = new Thickness(14, 4, 14, 4),
        };
        install.Click += (_, _) =>
        {
            if (bundled) StartInstaller(window, installer);
            else OpenDownloadPage(window);
        };
        var later = new Button { Content = "Not Now", IsCancel = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(8, 0, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(install);
        buttons.Children.Add(later);
        var root = new StackPanel { Margin = new Thickness(16) };
        root.Children.Add(message);
        root.Children.Add(hint);
        root.Children.Add(buttons);
        window.Content = root;
        window.ShowDialog();
    }

    private static void StartInstaller(Window window, string installer)
    {
        try
        {
            var obs = Process.GetProcessesByName("obs64");
            foreach (var process in obs) process.Dispose();
            if (obs.Length > 0)
            {
                MessageBox.Show(window, "Close OBS before installing the plugin.", window.Title,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            using var setup = Process.Start(new ProcessStartInfo { FileName = installer, UseShellExecute = true });
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) // Windows' permission prompt was cancelled.
        {
            return;
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            var choice = MessageBox.Show(window, "Mirror Wall couldn't start the plugin installer. Open the download page?",
                window.Title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (choice == MessageBoxResult.Yes) OpenDownloadPage(window);
            return;
        }
        window.Close();
    }

    private static void OpenDownloadPage(Window window)
    {
        try
        {
            using var browser = Process.Start(new ProcessStartInfo { FileName = DownloadPage, UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            MessageBox.Show(window, "Mirror Wall couldn't open the plugin's download page.", window.Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        window.Close();
    }
}
