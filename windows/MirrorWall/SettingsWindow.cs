using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>File › Settings, in tabs by what the settings do, as on the Mac: General (how Mirror
/// Wall starts and runs, alerts, updates), Wall &amp; Stage (what the screens show), Phones (who
/// can connect and how) and Saving &amp; OBS (where pictures go). Each section is a card, as in
/// Windows 11's Settings, with a one-line note and the rest behind "More about this…".</summary>
internal sealed class SettingsWindow : Window
{
    private static SettingsWindow? open;
    private readonly SlotStore store;
    private readonly TabControl tabs = new() { Margin = new Thickness(8) };
    /// <summary>The tab being built.</summary>
    private StackPanel page = new();
    /// <summary>The section card being built, inside <see cref="page"/>.</summary>
    private StackPanel content = new();

    public static void Show(Window owner, SlotStore store)
    {
        if (open != null)
        {
            if (open.Owner != owner && (owner is StagePresenterWindow || open.Owner is StagePresenterWindow))
            {
                open.Owner = owner;
                StagePresenterWindow.SetDialogCaptureExclusion(open);
            }
            open.Activate();
            return;
        }
        open = new SettingsWindow(store) { Owner = owner };
        if (owner is StagePresenterWindow) StagePresenterWindow.SetDialogCaptureExclusion(open);
        open.Closed += (_, _) => open = null;
        open.Show();
    }

    private SettingsWindow(SlotStore store)
    {
        this.store = store;
        Title = "Mirror Wall Settings";
        Width = 560;
        Height = 620;
        MinWidth = 420;
        MinHeight = 400;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = tabs;
        store.PropertyChanged += StoreChanged;
        Closed += (_, _) => store.PropertyChanged -= StoreChanged;
        Build();
    }

    private void StoreChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SlotStore.KnownPhones) or nameof(SlotStore.AllowListEnabled)
            or nameof(SlotStore.AllowedDeviceIds) or nameof(SlotStore.DefaultStandby) or nameof(SlotStore.FlashOnDisconnect)
            or nameof(SlotStore.ObsFeedForAllSlots) or nameof(SlotStore.ReopensOwnWindows)
            or nameof(SlotStore.BezelsForAllSlots) or nameof(SlotStore.KeepsAwake) or nameof(SlotStore.ShowsTrayIcon)
            or nameof(SlotStore.OpensToStage) or nameof(SlotStore.ShowsAndroidQr) or nameof(SlotStore.StagePhones) or nameof(SlotStore.LooksUpPhoneModels)
            or nameof(SlotStore.RequireCastPairing) or nameof(SlotStore.PairedPhones)
            or nameof(SlotStore.StreamDeckEnabled) or nameof(SlotStore.StreamDeckFailed) or nameof(SlotStore.StreamDeckSetup))
        {
            Build();
        }
    }

    /// <summary>Rebuilt whenever a setting changes, so every row matches.</summary>
    private void Build()
    {
        int selected = tabs.SelectedIndex;
        tabs.Items.Clear();

        Tab("General");
        Header("When Mirror Wall starts");
        var openToStage = new CheckBox { Content = "Open to the Stage instead of the wall", IsChecked = store.OpensToStage };
        openToStage.Click += (_, _) => store.SetOpensToStage(openToStage.IsChecked == true);
        content.Children.Add(openToStage);
        var reopen = new CheckBox { Content = "Reopen slots' own windows", IsChecked = store.ReopensOwnWindows, Margin = new Thickness(0, 8, 0, 0) };
        reopen.Click += (_, _) => store.SetReopensOwnWindows(reopen.IsChecked == true);
        content.Children.Add(reopen);
        Note("The Stage's menus bring the wall back after opening to the Stage.", "Opening to the Stage keeps the wall closed at launch, and clicking the notification area icon then brings back the Stage. Own windows that were open when Mirror Wall closed stay closed unless the second box is ticked.");

        Header("While it's running");
        var awake = new CheckBox { Content = "Keep the PC and its screen awake while a phone is mirroring", IsChecked = store.KeepsAwake };
        awake.Click += (_, _) => store.SetKeepsAwake(awake.IsChecked == true);
        content.Children.Add(awake);
        var tray = new CheckBox { Content = "Show Mirror Wall in the notification area", IsChecked = store.ShowsTrayIcon, Margin = new Thickness(0, 8, 0, 0) };
        tray.Click += (_, _) => store.SetShowsTrayIcon(tray.IsChecked == true);
        content.Children.Add(tray);
        Note("Awake ends once no phone is mirroring or recording.", "Choosing Sleep or closing a laptop's lid still works. With the icon, closing the wall's window leaves Mirror Wall running, so phones keep mirroring to their own windows and OBS; exit from the icon's menu or File › Exit.");

        Header("Video");
        var hardwareDecoding = new CheckBox { Content = "Decode video on the GPU", IsChecked = Settings.Current.HardwareDecoding };
        hardwareDecoding.Click += (_, _) =>
        {
            Settings.Current.HardwareDecoding = hardwareDecoding.IsChecked == true;
            Settings.Current.Save();
        };
        content.Children.Add(hardwareDecoding);
        Note("Applies to phones that connect from now on.", "Turn it off if a picture looks wrong. The processor then decodes every phone's video, which is more work for it. Stats for Nerds shows which one is decoding.");

        Header("Alerts");
        var flash = new CheckBox { Content = "Flash the taskbar button when a phone disconnects", IsChecked = store.FlashOnDisconnect };
        flash.Click += (_, _) => store.FlashOnDisconnect = flash.IsChecked == true;
        content.Children.Add(flash);
        Note("It keeps flashing until you click Mirror Wall.", "Windows doesn't flash it while Mirror Wall is the app in front.");

        Header("Updates");
        content.Children.Add(new TextBlock { Text = "Check for Update offers", Margin = new Thickness(0, 0, 0, 4) });
        var channel = new ComboBox { Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
        channel.Items.Add("Releases (Stable)");
        channel.Items.Add("Releases and test builds (Beta)");
        channel.SelectedIndex = Settings.Current.BetaUpdates ? 1 : 0;
        channel.SelectionChanged += (_, _) =>
        {
            Settings.Current.BetaUpdates = channel.SelectedIndex == 1;
            Settings.Current.Save();
        };
        content.Children.Add(channel);
        Note("Mirror Wall only checks when you choose Help › Check for Update.", "With Beta, Check for Update lists every test build on offer and the newest release, to install whichever you choose. To go back, choose Stable, then Check for Update and go back to the release, or pick the release from the Beta list.");

        Tab("Wall & Stage");
        Header("Wall");
        var emptyInWall = new CheckBox { Content = "Keep empty slots in the wall", IsChecked = store.EmptySlotsInWall };
        emptyInWall.Click += (_, _) => store.SetEmptySlotsInWall(emptyInWall.IsChecked == true);
        content.Children.Add(emptyInWall);
        Note("Off: slots with no phone move to a narrow Free slots column beside the wall, so phones that are mirroring get the room.", "A slot moves onto the wall as soon as a phone connects to it. With no phone mirroring, every slot is on the wall. On: every slot keeps its place in the wall.");

        Header("Stage");
        content.Children.Add(new TextBlock { Text = "Phones on the Stage", Margin = new Thickness(0, 0, 0, 4) });
        var stagePhones = new ComboBox { Width = 260, HorizontalAlignment = HorizontalAlignment.Left };
        stagePhones.Items.Add("None until I add them");
        stagePhones.Items.Add("Every phone that connects");
        stagePhones.Items.Add("The phones I chose last time");
        stagePhones.SelectedIndex = (int)store.StagePhones;
        stagePhones.SelectionChanged += (_, _) =>
        {
            var chosen = (StagePhones)stagePhones.SelectedIndex;
            Dispatcher.BeginInvoke(() => store.SetStagePhones(chosen));
        };
        content.Children.Add(stagePhones);
        Note("Which phones the Stage shows without a scene.", "Put a phone on the Stage with its chip in the Stage's controls, its ⋯ menu › Show on Stage, or View › Phones on Stage. With every phone, one taken off the Stage stays off until it reconnects. To open to the Stage at launch, see General › When Mirror Wall starts.");

        Header("Stream Deck");
        var setup = store.StreamDeckSetup;
        var streamDeck = new CheckBox { Content = "Enable Stream Deck Support", IsChecked = store.StreamDeckEnabled || setup.Waiting };
        streamDeck.Click += (_, _) =>
        {
            bool on = streamDeck.IsChecked == true;
            streamDeck.IsChecked = store.StreamDeckEnabled || setup.Waiting; // Not on until the pop-up is answered.
            setup.SetEnabled(this, on);
            streamDeck.IsChecked = store.StreamDeckEnabled || setup.Waiting;
        };
        content.Children.Add(streamDeck);
        if (setup.StatusText is { } status)
        {
            if (setup.Waiting) Hint(status);
            else content.Children.Add(new TextBlock
            {
                Text = status, FontSize = 11, Foreground = Brushes.DarkOrange,
                TextWrapping = TextWrapping.Wrap,
            });
        }
        if (store.StreamDeckFailed)
        {
            content.Children.Add(new TextBlock
            {
                Text = "Couldn't start. Turn this off and on again.", FontSize = 11, Foreground = Brushes.DarkOrange,
            });
        }

        Header("Standby picture");
        content.Children.Add(new TextBlock { Text = "Show", Margin = new Thickness(0, 0, 0, 4) });
        var choices = new ComboBox { Width = 200, HorizontalAlignment = HorizontalAlignment.Left };
        choices.Items.Add("Waiting message");
        choices.Items.Add("Blank");
        choices.Items.Add("Image…");
        choices.SelectedIndex = store.DefaultStandby.Kind switch { StandbyKind.Blank => 1, StandbyKind.Image => 2, _ => 0 };
        choices.SelectionChanged += (_, _) =>
        {
            int choice = choices.SelectedIndex;
            // After the list has closed, and rebuilt by the store's change (or put back if no image was picked).
            Dispatcher.BeginInvoke(() =>
            {
                switch (choice)
                {
                    case 0: store.SetDefaultStandby(StandbyPicture.Message); break;
                    case 1: store.SetDefaultStandby(StandbyPicture.Blank); break;
                    default: store.ChooseDefaultStandbyImage(); break;
                }
                Build();
            });
        };
        content.Children.Add(choices);
        if (store.DefaultStandby.Kind == StandbyKind.Image)
        {
            var different = new Button { Content = "Choose a Different Image…", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(10, 4, 10, 4) };
            different.Click += (_, _) => store.ChooseDefaultStandbyImage();
            content.Children.Add(different);
        }
        Note("What empty slots and their own windows show. A slot's ⋯ menu can choose its own.", "Images are scaled to fit, with black bars if the shape differs.");

        Header("Bezels");
        var bezels = new CheckBox { Content = "Show a bezel around every phone", IsChecked = store.BezelsForAllSlots };
        bezels.Click += (_, _) => store.SetBezelsForAllSlots(bezels.IsChecked == true);
        content.Children.Add(bezels);
        Note("On the wall and in own windows. Recordings and screenshots never have one.", "The bezel is styled after the phone's model (home button, notch or Dynamic Island). A slot's ⋯ menu › Bezel can still turn its own off or on. The OBS (Spout) feed stays bare unless a slot's ⋯ menu › Bezel › In the OBS Feed is on.");

        Tab("Phones");
        Header("Who can mirror");
        var onlyTicked = new CheckBox { Content = "Only allow the phones ticked below", IsChecked = store.AllowListEnabled };
        onlyTicked.Click += (_, _) => store.SetAllowListEnabled(onlyTicked.IsChecked == true);
        content.Children.Add(onlyTicked);
        if (store.KnownPhones.Count == 0) Hint("Phones appear here once they've mirrored to this PC.");
        foreach (var phone in store.KnownPhones) content.Children.Add(PhoneRow(phone));
        Note("Off: any phone on your network can mirror. Changing this restarts the slots. A device can fake a ticked phone's ID; for Android phones, Require pairing stops that.", "Phones mirroring now will need to reconnect after a change. When Android pairing is required, being paired is what lets Android phones in, not a tick here. If a ticked phone can't connect, turn this off, mirror once, and turn it back on.");

        Header("Android phones");
        var androidQr = new CheckBox { Content = "Show a QR code on empty slots", IsChecked = store.ShowsAndroidQr };
        androidQr.Click += (_, _) => store.SetShowsAndroidQr(androidQr.IsChecked == true);
        content.Children.Add(androidQr);
        var requirePairing = new CheckBox { Content = "Require pairing", IsChecked = store.RequireCastPairing, Margin = new Thickness(0, 8, 0, 0) };
        requirePairing.Click += (_, _) => store.SetRequireCastPairing(requirePairing.IsChecked == true);
        content.Children.Add(requirePairing);
        if (store.RequireCastPairing || store.PairedPhones.Count > 0)
        {
            if (store.PairedPhones.Count == 0) Hint("No Android phones are paired with this PC yet.");
            foreach (var phone in store.PairedPhones) content.Children.Add(PairedPhoneRow(phone));
        }
        Note("Scan a slot's QR code in Mirror Wall Cast to share to it. With pairing on, each phone also pairs once, then connects on its own.", "The QR code is only on the wall, never in own windows, on the Stage or in OBS; it says where the slot is and adds no security. A slot's ⋯ menu › Connection › Android Address… shows it in a window. Pairing is off by default: any Android phone on your network can share to a slot. On: when a phone first connects, Mirror Wall shows a QR code to scan in Mirror Wall Cast, with a code to type if scanning isn't possible; after that Mirror Wall checks it's the phone that was paired. A paired phone's picture is encrypted on the way, whether pairing is required or not. When on, the allow-list above doesn't apply to Android phones. iPhones aren't affected. Applies to phones that connect from now on.");

        Header("Phone names");
        var lookUp = new CheckBox { Content = "Look up the names of newer iPhone models online", IsChecked = store.LooksUpPhoneModels };
        lookUp.Click += (_, _) => store.SetLooksUpPhoneModels(lookUp.IsChecked == true);
        content.Children.Add(lookUp);
        Note("Off: a newer iPhone shows its model code, such as iPhone18,5, until Mirror Wall is updated.", "Mirror Wall knows the names of the iPhones out when it was built. On: for a newer one it asks AppleDB (api.appledb.dev) for the name, sending only the phone's model code, and remembers the answer. Mirror Wall asks once, when it's first installed or updated, whether to turn this on.");

        Tab("Saving & OBS");
        Header("Save to");
        content.Children.Add(FolderRow("Recordings", Settings.Current.RecordingsFolder, SaveFolders.DefaultRecordings, path => Settings.Current.RecordingsFolder = path));
        content.Children.Add(FolderRow("Screenshots", Settings.Current.ScreenshotsFolder, SaveFolders.DefaultScreenshots, path => Settings.Current.ScreenshotsFolder = path));

        Header("OBS feeds");
        var everySlot = new CheckBox
        {
            Content = "Send every slot to OBS (Spout)",
            IsChecked = store.ObsFeedForAllSlots,
            // Without MirrorSpout.dll (a build without Spout) there's nothing to send with.
            IsEnabled = SpoutFeed.IsAvailable,
        };
        everySlot.Click += (_, _) => store.SetObsFeedForAllSlots(everySlot.IsChecked == true, this);
        content.Children.Add(everySlot);
        Note("A slot's ⋯ menu can still turn its own feed off or on.", "This applies to every slot, including ones you add later.");

        if (SpoutFeed.IsAvailable)
        {
            Header("Any window");
            var windowButtons = new StackPanel { Orientation = Orientation.Horizontal };
            var sendWindow = new Button { Content = "Send a Window to OBS (Spout)…", Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
            sendWindow.Click += (_, _) => store.WindowFeeds.Pick(this);
            var sentWindows = new Button { Content = "Windows Sent to OBS", Padding = new Thickness(12, 4, 12, 4) };
            sentWindows.Click += (_, _) => store.WindowFeeds.ShowList(this);
            windowButtons.Children.Add(sendWindow);
            windowButtons.Children.Add(sentWindows);
            content.Children.Add(windowButtons);
            Note("Keep the window open, not minimized, to keep its picture moving.", "Any window, such as Remote Desktop, a browser or a game, can go to OBS as a Spout feed named “[Mirror Wall]” and the window's name, picked in Windows' own window picker. These feeds end when Mirror Wall quits.");
        }

        tabs.SelectedIndex = Math.Max(0, selected);
    }

    /// <summary>Starts a tab; the headers, rows and notes that follow go in it.</summary>
    private void Tab(string title)
    {
        page = new StackPanel { Margin = new Thickness(16) };
        content = page;
        tabs.Items.Add(new TabItem
        {
            Header = title,
            Padding = new Thickness(12, 4, 12, 4),
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = page },
        });
    }

    private UIElement PhoneRow(KnownPhone phone)
    {
        var row = new DockPanel { Margin = new Thickness(24, 8, 0, 0) };
        var forget = new Button { Content = "Forget", Padding = new Thickness(10, 2, 10, 2), VerticalAlignment = VerticalAlignment.Center };
        forget.Click += (_, _) => store.Forget(phone);
        DockPanel.SetDock(forget, Dock.Right);
        row.Children.Add(forget);
        var label = new StackPanel();
        label.Children.Add(new TextBlock { Text = phone.Name });
        string model = string.IsNullOrEmpty(phone.Model) ? "iPhone" : PhoneModels.Name(phone.Model);
        label.Children.Add(new TextBlock { Text = $"{model}, last mirrored {Ago(phone.LastSeen)}", FontSize = 11, Opacity = 0.7 });
        var tick = new CheckBox
        {
            Content = label,
            IsChecked = store.AllowedDeviceIds.Contains(phone.DeviceId),
            IsEnabled = store.AllowListEnabled,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        tick.Click += (_, _) => store.SetAllowed(phone, tick.IsChecked == true);
        row.Children.Add(tick);
        return row;
    }

    private UIElement PairedPhoneRow(PairedPhone phone)
    {
        var row = new DockPanel { Margin = new Thickness(24, 8, 0, 0) };
        var forget = new Button { Content = "Forget", Padding = new Thickness(10, 2, 10, 2), VerticalAlignment = VerticalAlignment.Center };
        forget.Click += (_, _) => store.ForgetPairedPhone(phone);
        DockPanel.SetDock(forget, Dock.Right);
        row.Children.Add(forget);
        var label = new StackPanel();
        label.Children.Add(new TextBlock { Text = phone.Name });
        string model = string.IsNullOrEmpty(phone.Model) ? "Android phone" : phone.Model;
        label.Children.Add(new TextBlock { Text = $"{model}, paired {Ago(phone.PairedAt)}", FontSize = 11, Opacity = 0.7 });
        row.Children.Add(label);
        return row;
    }

    private UIElement FolderRow(string title, string? chosen, string fallback, Action<string?> save)
    {
        string shown = string.IsNullOrEmpty(chosen) ? fallback : chosen;
        bool missing = !string.IsNullOrEmpty(chosen) && SaveFolders.Usable(chosen, fallback) != chosen;
        var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (!string.IsNullOrEmpty(chosen))
        {
            var reset = new Button { Content = "Default", Padding = new Thickness(10, 2, 10, 2), Margin = new Thickness(0, 0, 6, 0) };
            reset.Click += (_, _) => { save(null); Settings.Current.Save(); Build(); };
            buttons.Children.Add(reset);
        }
        var choose = new Button { Content = "Choose…", Padding = new Thickness(10, 2, 10, 2) };
        choose.Click += (_, _) =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = $"Save {title.ToLowerInvariant()} to", InitialDirectory = shown };
            if (dialog.ShowDialog(this) != true) return;
            save(dialog.FolderName);
            Settings.Current.Save();
            Build();
        };
        buttons.Children.Add(choose);
        DockPanel.SetDock(buttons, Dock.Right);
        row.Children.Add(buttons);
        var label = new StackPanel();
        label.Children.Add(new TextBlock { Text = title });
        label.Children.Add(new TextBlock { Text = shown, FontSize = 11, Opacity = 0.7, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = shown });
        if (missing)
        {
            label.Children.Add(new TextBlock { Text = "Not available right now, so saving to the default folder", FontSize = 11, Foreground = Brushes.DarkOrange });
        }
        row.Children.Add(label);
        return row;
    }

    /// <summary>Starts a section: its heading, then a card the rows that follow go in.</summary>
    private void Header(string text)
    {
        page.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(2, page.Children.Count == 0 ? 0 : 20, 0, 6),
        });
        content = new StackPanel();
        var card = new Border
        {
            Child = content,
            Padding = new Thickness(14, 12, 14, 12),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
        };
        // Windows 11's own card colors, light or dark, where the theme has them.
        card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        page.Children.Add(card);
    }

    /// <summary>A section's note under its card: one line, with the rest behind "More about this…".</summary>
    private void Note(string summary, string? more = null)
    {
        var note = new StackPanel { Margin = new Thickness(2, 6, 0, 0) };
        note.Children.Add(new TextBlock { Text = summary, FontSize = 11.5, Opacity = 0.65, TextWrapping = TextWrapping.Wrap });
        if (more != null)
        {
            var detail = new TextBlock { Text = more, FontSize = 11.5, Opacity = 0.65, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };
            var toggle = new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 4, 0, 0) };
            var link = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("More about this…"));
            link.Click += (_, _) =>
            {
                bool show = detail.Visibility != Visibility.Visible;
                detail.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                ((System.Windows.Documents.Run)link.Inlines.FirstInline).Text = show ? "Less" : "More about this…";
            };
            toggle.Inlines.Add(link);
            note.Children.Add(detail);
            note.Children.Add(toggle);
        }
        page.Children.Add(note);
    }

    /// <summary>A quiet line inside the card, such as an empty list's hint.</summary>
    private void Hint(string text) =>
        content.Children.Add(new TextBlock { Text = text, FontSize = 11.5, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });

    /// <summary>"just now", "5 minutes ago", "yesterday", "3 days ago"…</summary>
    private static string Ago(DateTime when)
    {
        var age = DateTime.Now - when.ToLocalTime();
        if (age.TotalMinutes < 1) return "just now";
        if (age.TotalHours < 1) return Plural((int)age.TotalMinutes, "minute");
        if (age.TotalDays < 1) return Plural((int)age.TotalHours, "hour");
        if (age.TotalDays < 2) return "yesterday";
        return age.TotalDays < 60 ? Plural((int)age.TotalDays, "day") : $"on {when.ToLocalTime():d MMM yyyy}";
    }

    private static string Plural(int count, string unit) => $"{count} {unit}{(count == 1 ? "" : "s")} ago";
}
