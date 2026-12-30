using System.ComponentModel;
using System.Windows;
using MirrorWall.Core;
using Forms = System.Windows.Forms;

namespace MirrorWall;

/// <summary>
/// Mirror Wall's icon in the notification area (the Mac app's menu bar icon): its menu lists every
/// slot and how it's doing, with ways back to the wall. While it's shown, closing the wall only
/// hides it, so phones keep mirroring to their own windows and OBS.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly SlotStore store;
    private readonly Forms.NotifyIcon icon = new() { Text = "Mirror Wall" };
    private bool toldAboutHiding;

    public TrayIcon(SlotStore store)
    {
        this.store = store;
        try
        {
            if (Environment.ProcessPath is string path) icon.Icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
        }
        catch (Exception error) when (error is ArgumentException or IOException)
        {
        }
        icon.Icon ??= System.Drawing.SystemIcons.Application;
        icon.ContextMenuStrip = new Forms.ContextMenuStrip();
        icon.ContextMenuStrip.Opening += (_, _) => BuildMenu();
        icon.MouseClick += (_, e) =>
        {
            // With "Open to the Stage" on, the Stage is the window being shared, so it comes back instead.
            if (e.Button == Forms.MouseButtons.Left) { if (store.OpensToStage) store.ShowStage(); else MainWindow.ShowMain(); }
        };
        icon.Visible = store.ShowsTrayIcon;
        store.PropertyChanged += StoreChanged;
    }

    private void StoreChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SlotStore.ShowsTrayIcon)) icon.Visible = store.ShowsTrayIcon;
    }

    /// <summary>Says once that Mirror Wall is still running after its window was closed.</summary>
    public void TellAboutHiding()
    {
        if (toldAboutHiding) return;
        toldAboutHiding = true;
        icon.ShowBalloonTip(5000, "Mirror Wall is still running",
            "Phones keep mirroring. Click this icon to bring the wall back, or right-click it to exit.", Forms.ToolTipIcon.None);
    }

    private void BuildMenu()
    {
        var menu = icon.ContextMenuStrip!;
        menu.Items.Clear();
        foreach (var slot in store.Slots.ToList())
        {
            int id = slot.Id;
            menu.Items.Add($"{Dot(slot)} {slot.Name}: {Status(slot)}", null, (_, _) => Later(() => store.OpenOwnWindow(id)));
        }
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Show Stage", null, (_, _) => Later(store.ShowStage));
        menu.Items.Add(new Forms.ToolStripMenuItem("Standby", null, (_, _) => Later(store.ToggleStageStandby))
            { Checked = store.Stage.Model.IsOnStandby });
        menu.Items.Add("Show Wall", null, (_, _) => Later(MainWindow.ShowMain));
        if (SpoutFeed.IsAvailable)
        {
            menu.Items.Add("Send a Window to OBS (Spout)…", null, (_, _) => Later(() =>
            {
                MainWindow.ShowMain();
                if (Application.Current.MainWindow is Window wall) store.WindowFeeds.Pick(wall);
            }));
            int sent = store.WindowFeeds.Feeds.Count;
            menu.Items.Add(sent == 0 ? "Windows Sent to OBS" : $"Windows Sent to OBS ({sent})", null, (_, _) => Later(() => store.WindowFeeds.ShowList(null)));
        }
        if (store.IsAnyRecording)
            menu.Items.Add("Stop All Recordings", null, (_, _) => Later(store.StopAllRecordings));
        else
            menu.Items.Add("Record All", null, (_, _) => Later(store.StartAllRecordings));
        menu.Items.Add("Open Screenshots Folder", null, (_, _) => Later(() => Native.ShowFolder(SaveFolders.Screenshots)));
        menu.Items.Add("Open Recordings Folder", null, (_, _) => Later(() => Native.ShowFolder(SaveFolders.Recordings)));
        menu.Items.Add("Open Logs Folder", null, (_, _) => Later(Menus.ShowLogsFolder));
        menu.Items.Add("Collect Logs…", null, (_, _) => Later(Menus.CollectLogs));
        menu.Items.Add("Settings…", null, (_, _) => Later(() =>
        {
            MainWindow.ShowMain();
            if (Application.Current.MainWindow is Window wall) SettingsWindow.Show(wall, store);
        }));
        menu.Items.Add("Check for Update…", null, (_, _) => Later(() => Updater.Check(Application.Current.MainWindow)));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit Mirror Wall", null, (_, _) => Later(App.Current.Quit));
    }

    /// <summary>After the menu has closed, as the app's other menus do.</summary>
    private static void Later(Action action) => Application.Current.Dispatcher.BeginInvoke(action);

    private static string Dot(Slot slot) => slot.IsPictureStuck ? "🔴" : slot.State switch
    {
        // The same colors as the wall's status dots (Themes.StatusBrush).
        SlotState.Live => "🟢",
        SlotState.Connecting or SlotState.Paused => "🟡",
        SlotState.Disconnected => "🟠",
        SlotState.Waiting or SlotState.Stopped => "⚪",
        _ => "🔴",
    };

    /// <summary>"Live, Alex's iPhone, recording", "Waiting"…</summary>
    private static string Status(Slot slot)
    {
        string phone = slot.PhoneName is string name ? $", {name}" : "";
        string recording = slot.RecordingSince != null ? ", recording" : "";
        return slot.State switch
        {
            SlotState.Stopped => "Stopped",
            SlotState.Failed => "Error",
            SlotState.Waiting => "Waiting",
            SlotState.Connecting => "Connecting" + phone,
            SlotState.Disconnected => "Disconnected",
            SlotState.Paused => "Screen off" + phone + recording,
            _ => (slot.IsPictureStuck ? "Picture stuck" : "Live") + phone + recording,
        };
    }

    public void Dispose()
    {
        store.PropertyChanged -= StoreChanged;
        icon.Visible = false;
        icon.Dispose();
    }
}
