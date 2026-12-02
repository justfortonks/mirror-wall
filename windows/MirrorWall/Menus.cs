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

    /// <summary>Opens the screenshots, recordings or logs folder: for the wall's folder button, the wall's
    /// and the tiles' right-click menus.</summary>
    public static IEnumerable<object> SavedFilesItems()
    {
        yield return Item("Open Screenshots Folder", () => Native.ShowFolder(SaveFolders.Screenshots));
        yield return Item("Open Recordings Folder", () => Native.ShowFolder(SaveFolders.Recordings));
        yield return Item("Open Logs Folder", ShowLogsFolder);
    }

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

    /// <summary>Ticked layout choices, for the View menu and the stage's own menu.</summary>
    public static IEnumerable<object> StageLayoutItems(SlotStore store) =>
        Enum.GetValues<StageLayout>().Select(layout =>
            (object)Item(Stage.Title(layout), () => store.SetStageLayout(layout), isChecked: store.StageLayout == layout));

    /// <summary>A tick for each slot, to choose which phones appear on the stage.</summary>
    public static IEnumerable<object> StageSlotItems(SlotStore store) =>
        store.Slots.Select(slot => (object)Item(slot.PhoneName is { } phone ? $"{slot.Name} ({phone})" : slot.Name,
            () => store.SetShowsOnStage(slot, !slot.ShowsOnStage), isChecked: slot.ShowsOnStage)).ToList();

    /// <summary>A slot's ⋯ menu (also its right-click menu), in groups: viewing, capturing, what
    /// the picture looks like and where it goes, the slot itself. App-wide items (the recordings
    /// and screenshots folders, Stats for Nerds) live in the File and View menus.</summary>
    public static IEnumerable<object> SlotItems(Slot slot, SlotStore store, bool isFocused, Action toggleFocus, Window owner)
    {
        yield return Item(isFocused ? "Back to All Slots" : "Show Only This Slot", toggleFocus);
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
        foreach (var item in SavedFilesItems()) yield return item;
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
        yield return Submenu("Phone Bezel", bezel);
        var own = slot.Config.Standby;
        yield return Submenu("Standby Picture", new object[]
        {
            Item("Same as All Slots (Settings)", () => store.SetStandby(slot, null), isChecked: own == null),
            Item("Waiting Message", () => store.SetStandby(slot, StandbyPicture.Message), isChecked: own?.Kind == StandbyKind.Message),
            Item("Blank", () => store.SetStandby(slot, StandbyPicture.Blank), isChecked: own?.Kind == StandbyKind.Blank),
            // Always offered, so a slot with an image can switch to another one.
            Item("Image…", () => store.ChooseStandbyImage(slot), isChecked: own?.Kind == StandbyKind.Image),
        });
        yield return Item("Android Address…", () => ShowAndroidAddress(owner, slot));
        yield return new Separator();
        yield return Item("Rename…", () => RenameDialog.Show(owner, slot, store));
        yield return Submenu("Troubleshooting", new object[]
        {
            Item("Show Log", () => LogWindow.Show(owner, slot)),
            Item("Open Logs Folder", ShowLogsFolder),
            Item("Restart Receiver", () => store.Restart(slot)),
        });
        yield return new Separator();
        yield return Item("Remove Slot", () => store.Remove(slot));
    }

    /// <summary>Tells the person what to type into Mirror Wall Cast's "connect by address" box to
    /// reach this slot: this PC's address and the slot's Android port, with an offer to copy it.</summary>
    private static void ShowAndroidAddress(Window owner, Slot slot)
    {
        int port = slot.Config.CastPort;
        var addresses = ComputerAddress.IPv4().Select(a => $"{a}:{port}").ToList();
        const string title = "Android address";
        if (addresses.Count == 0)
        {
            MessageBox.Show(owner, "This PC has no network address right now. Connect it to Wi-Fi or Ethernet first.", title,
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string text = $"If {slot.Name} isn't listed in Mirror Wall Cast on the phone, type this under \u201cOr connect by address\u201d:\n\n"
            + string.Join("\n", addresses);
        if (addresses.Count > 1) text += "\n\nThis PC has more than one address. Use the one on the same network as the phone.";
        text += $"\n\nCopy {addresses[0]}?";
        if (MessageBox.Show(owner, text, title, MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
        {
            try { Clipboard.SetText(addresses[0]); }
            catch (System.Runtime.InteropServices.ExternalException) { } // another program has the clipboard
        }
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
