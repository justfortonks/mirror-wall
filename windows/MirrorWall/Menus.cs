using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>Menu items shared by the menu bar, the tiles' ⋯ and right-click menus, and the slots'
/// own windows. Built when a menu opens, so ticks always match the current settings.</summary>
internal static class Menus
{
    public static MenuItem Item(string header, Action action, bool enabled = true, bool? isChecked = null, string? shortcut = null)
    {
        var item = new MenuItem { Header = header, IsEnabled = enabled, InputGestureText = shortcut ?? "" };
        if (isChecked is bool ticked)
        {
            item.IsCheckable = true;
            item.IsChecked = ticked;
        }
        // After the menu has closed: a dialog opened from inside a menu is unreliable.
        item.Click += (_, _) => Application.Current.Dispatcher.BeginInvoke(action);
        return item;
    }

    public static MenuItem Submenu(string header, IEnumerable<object> items)
    {
        var menu = new MenuItem { Header = header };
        foreach (var item in items) menu.Items.Add(item);
        return menu;
    }

    /// <summary>A menu whose items are rebuilt each time it opens.</summary>
    public static MenuItem Dynamic(string header, Func<IEnumerable<object>> items)
    {
        var menu = new MenuItem { Header = header };
        menu.Items.Add(new MenuItem()); // so it shows as a submenu before its first opening
        menu.SubmenuOpened += (_, e) =>
        {
            if (e.OriginalSource != menu) return;
            menu.Items.Clear();
            foreach (var item in items()) menu.Items.Add(item);
        };
        return menu;
    }

    /// <summary>Opens the screenshots, recordings or logs folder: for the wall's Saved Files button
    /// and right-click menu.</summary>
    public static IEnumerable<object> SavedFilesItems()
    {
        yield return Item("Open Screenshots Folder", () => Native.ShowFolder(SaveFolders.Screenshots));
        yield return Item("Open Recordings Folder", () => Native.ShowFolder(SaveFolders.Recordings));
        yield return Item("Open Logs Folder", ShowLogsFolder);
        yield return Item("Collect Logs…", CollectLogs);
    }

    /// <summary>The two menu items for sending any window to OBS, for File, the notification area icon's menu and
    /// the wall's right-click menu. Nothing without Spout.</summary>
    public static IEnumerable<object> WindowFeedItems(SlotStore store, Window owner)
    {
        if (!SpoutFeed.IsAvailable) yield break;
        yield return Item("Send a Window to OBS (Spout)…", () => store.WindowFeeds.Pick(owner));
        int count = store.WindowFeeds.Feeds.Count;
        yield return Item(count == 0 ? "Windows Sent to OBS" : $"Windows Sent to OBS ({count})", () => store.WindowFeeds.ShowList(owner));
    }

    /// <summary>Stage as Camera: the Stage as a camera for Teams, Zoom and other apps. Nothing before Windows 11.</summary>
    public static IEnumerable<object> StageCameraItems(SlotStore store, Window owner)
    {
        if (!StageCamera.IsAvailable) yield break;
        yield return Item("Stage as Camera", () => store.Camera.Toggle(owner), isChecked: store.Camera.IsOn);
    }

    /// <summary>Zips every log to the Desktop and shows it in File Explorer, for sending along.</summary>
    public static void CollectLogs() => LogCollector.Collect(
        Application.Current.MainWindow,
        App.Current.Store?.Slots.Select(slot => $"{slot.Name}: {slot.State}" + (slot.PhoneName is { } phone ? $", {phone}" : "")) ?? []);

    /// <summary>Opens %LOCALAPPDATA%\Mirror Wall\Logs, with a month of older logs in History.</summary>
    public static void ShowLogsFolder()
    {
        Directory.CreateDirectory(AppPaths.Logs);
        Native.ShowFolder(AppPaths.Logs);
    }

    public static ContextMenu Context(Func<IEnumerable<object>> items)
    {
        // A menu takes its font from what it opens from, which for the ⋯ button is the icon font.
        var menu = new ContextMenu { FontFamily = SystemFonts.MessageFontFamily, FontSize = SystemFonts.MessageFontSize, FontWeight = FontWeights.Normal };
        menu.Opened += (_, _) =>
        {
            menu.Items.Clear();
            foreach (var item in items()) menu.Items.Add(item);
        };
        menu.Items.Add(new MenuItem()); // replaced as it opens
        return menu;
    }

    /// <summary>Ticked size choices plus the Custom lock, for the View menu and pop-out windows' own menu.</summary>
    public static IEnumerable<object> PopOutSizeItems(SlotStore store)
    {
        foreach (var size in Enum.GetValues<PopOutSize>())
        {
            yield return Item(size.ToString(), () => store.SetPopOutSize(size), isChecked: store.PopOutSize == size);
        }
        yield return new Separator();
        yield return Item("Lock Custom Size", () => store.SetPopOutSizeLocked(!store.PopOutSizeLocked),
            enabled: store.PopOutSize == PopOutSize.Custom, isChecked: store.PopOutSizeLocked);
    }

    /// <summary>A slot's ⋯ menu (also its right-click menu), in groups: viewing, capturing, the
    /// picture and how phones reach it, the slot itself. App-wide items (the saved files folders,
    /// Stats for Nerds) live in the toolbar and the File and View menus. <paramref name="focus"/>
    /// is whether the wall shows only this slot and how to switch; null in the Free slots column.</summary>
    public static IEnumerable<object> SlotItems(Slot slot, SlotStore store, (bool IsFocused, Action Toggle)? focus, Window owner)
    {
        if (focus is { } f) yield return Item(f.IsFocused ? "Back to All Slots" : "Show Only This Slot", f.Toggle);
        yield return store.IsPoppedOut(slot)
            ? Item("Close Own Window", () => store.CloseOwnWindow(slot))
            : Item("Open in Own Window", () => store.OpenOwnWindow(slot));
        yield return Item("Show on Stage", () => store.SetShowsOnStage(slot, !slot.ShowsOnStage), isChecked: slot.ShowsOnStage);
        yield return new Separator();
        yield return Item("Take Screenshot", slot.TakeScreenshot, enabled: slot.ShowsPicture);
        yield return slot.RecordingSince == null
            // With no phone yet, recording starts when one connects.
            ? Item(slot.ShowsPicture ? "Start Recording" : "Record When a Phone Connects", slot.StartRecording)
            : Item("Stop Recording", () => slot.StopRecording());
        yield return new Separator();
        var bezel = new List<object>
        {
            Item("On the Wall and Own Window", () => store.SetBezel(slot, !slot.ShowsBezel), isChecked: slot.ShowsBezel),
        };
        if (SpoutFeed.IsAvailable)
        {
            yield return Item("Send to OBS (Spout)", () =>
            {
                bool on = !slot.SendsToObs;
                store.SetObsFeed(slot, on);
                if (on) ObsSpoutPlugin.CheckWhenFeedTurnedOn(owner);
            }, isChecked: slot.SendsToObs);
            bezel.Add(Item("In the OBS Feed", () => store.SetFramesObsFeed(slot, !slot.FramesObsFeed),
                enabled: slot.SendsToObs, isChecked: slot.FramesObsFeed));
        }
        yield return Submenu("Bezel", bezel);
        var own = slot.Config.Standby;
        yield return Submenu("Standby Picture", new object[]
        {
            Item("Same as All Slots (Settings)", () => store.SetStandby(slot, null), isChecked: own == null),
            Item("Waiting Message", () => store.SetStandby(slot, StandbyPicture.Message), isChecked: own?.Kind == StandbyKind.Message),
            Item("Blank", () => store.SetStandby(slot, StandbyPicture.Blank), isChecked: own?.Kind == StandbyKind.Blank),
            // Always offered, so a slot with an image can switch to another one.
            Item("Image…", () => store.ChooseStandbyImage(slot), isChecked: own?.Kind == StandbyKind.Image),
        });
        yield return Submenu("Connection", new object[]
        {
            Item("Android Address…", () => AndroidAddressDialog.Show(owner, slot)),
        });
        yield return new Separator();
        yield return Item("Rename…", () => RenameDialog.Show(owner, slot, store));
        yield return Submenu("Troubleshooting", new object[]
        {
            Item("Show Log", () => LogWindow.Show(owner, slot)),
            Item("Restart Receiver", () => store.Restart(slot)),
            new Separator(),
            Item("Open Logs Folder", ShowLogsFolder),
            Item("Collect Logs…", CollectLogs),
        });
        yield return new Separator();
        yield return Item("Remove Slot", () => store.Remove(slot));
    }
}

/// <summary>The steps for connecting a phone to a slot, from "How to connect" on an empty slot.</summary>
internal static class ConnectHelp
{
    public static void Show(Window? owner, string slotName)
    {
        string text =
            $"iPhone: open Control Center, tap Screen Mirroring, then pick “{slotName}”.\n\n" +
            $"Android: open Mirror Wall Cast and tap “{slotName}”, or scan the slot's QR code.";
        if (owner != null) MessageBox.Show(owner, text, $"Connect a phone to “{slotName}”", MessageBoxButton.OK, MessageBoxImage.Information);
        else MessageBox.Show(text, $"Connect a phone to “{slotName}”", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}

/// <summary>The IPv4 addresses this PC has on its networks.</summary>
internal static class ComputerAddress
{
    /// <summary>Addresses of networks that lead somewhere (those with a gateway) first, then others such
    /// as a Mobile Hotspot's. Skips loopback, link-local (169.254.x.x) and tunnels.</summary>
    public static List<string> IPv4()
    {
        var found = new List<(int Rank, string Address)>();
        foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (network.OperationalStatus != OperationalStatus.Up) continue;
            if (network.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var properties = network.GetIPProperties();
            bool leadsOut = properties.GatewayAddresses.Any(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
            foreach (var unicast in properties.UnicastAddresses)
            {
                if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                string text = unicast.Address.ToString();
                if (text.StartsWith("169.254.")) continue;
                found.Add((leadsOut ? 0 : 1, text));
            }
        }
        return found.OrderBy(f => f.Rank).Select(f => f.Address).Distinct().ToList();
    }
}
