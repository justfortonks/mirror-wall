using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>
/// The Stage's control bar: a chip per connected phone, window and camera (click it to show or hide that
/// picture; its arrow has the picture's options), then add slot, add to the Stage, layout, scenes, edit,
/// bezels, record and more. They're stacked in sections (Scenes, On the Stage, Arrange, Phones): down the
/// Stage's left side on a card that fades with the mouse (<see cref="Docked"/>), or in a window of their
/// own (<see cref="Panel"/>). Built afresh whenever what they show changes; see <see cref="StageWindow"/>.
/// </summary>
internal sealed partial class StageControls
{
    private readonly SlotStore store;
    private readonly StageMenus menus;
    private readonly Func<Window> owner;
    private readonly bool presenter;

    public StageControls(SlotStore store, StageMenus menus, Func<Window> owner, bool presenter = false)
    {
        this.store = store;
        this.menus = menus;
        this.owner = owner;
        this.presenter = presenter;
    }

    private StageController Stage => store.Stage;
    private StageModel Model => store.Stage.Model;

    private List<Slot> Connected => store.Slots.Where(slot => slot.ShowsPicture).ToList();
    private List<StageItem> Sources => Model.Arrangement.Items.Where(item => item.Kind != StageSourceKind.Phone).ToList();

    private static Brush White(byte alpha) => Themes.Frozen(Color.FromArgb(alpha, 255, 255, 255));

    /// <summary>What the controls draw, so a picture frame alone never rebuilds them.</summary>
    public string ControlsState(IReadOnlyList<StageReadiness>? readiness = null) => JsonSerializer.Serialize(new
    {
        Slots = Connected.Select(slot => new
        {
            slot.Id, slot.Name, slot.State, slot.IsPictureStuck, Recording = slot.RecordingSince != null,
            Shown = Model.PhoneIsShown(slot.Id.ToString()),
        }),
        Scenes = Model.Scenes.Select(scene => new { scene.Id, scene.Name, scene.IsLocked }),
        Model.CurrentSceneId,
        Model.DiffersFromLockedScene,
        Readiness = readiness,
        Sources = Sources.Select(item => new
        {
            item.Id, item.Kind, item.Label, item.ChipName, item.IsHidden,
            Minimized = item.Kind == StageSourceKind.Window && Stage.WindowSource(item)?.IsMinimized == true,
        }),
        Model.IsEditing, Model.IsLocked, Model.IsOnStandby, store.CanAddSlot, store.BezelsForAllSlots, store.IsAnyRecording,
    });

    // MARK: The card and the panel

    /// <summary>On the Stage: the same stack as the controls' own window, on a card down the left side. It
    /// scrolls when the Stage window is too short for all of it.</summary>
    public UIElement Docked()
    {
        var scroll = new ScrollViewer
        {
            Content = Panel(),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var panel = Themes.Panel();
        return new Border
        {
            Child = scroll,
            Width = 300,
            Background = new SolidColorBrush(Color.FromArgb(217, panel.R, panel.G, panel.B)),
            CornerRadius = new CornerRadius(13),
            BorderBrush = White(15),
            BorderThickness = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Direction = 270, Opacity = 0.35 },
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
    }

    /// <summary>Scenes, then what's on the Stage, then the tools, each in its own section, wrapping onto more
    /// rows instead of growing wider.</summary>
    public UIElement Panel(IReadOnlyList<StageReadiness>? readiness = null, double sceneOffset = 0)
    {
        var stack = new StackPanel { Margin = new Thickness(14) };
        stack.Children.Add(StandbyButton(Model.IsOnStandby, store.ToggleStageStandby));
        stack.Children.Add(readiness == null ? DockedScenes() : PresenterScenes(readiness, sceneOffset));

        var chips = Chips();
        var onStage = new WrapPanel();
        if (chips.Count == 0) onStage.Children.Add(Hint("No phones connected, and no windows or cameras added."));
        foreach (var chip in chips) onStage.Children.Add(chip);
        stack.Children.Add(Section("On the Stage", onStage));

        var arrange = new WrapPanel();
        arrange.Children.Add(AddMenu());
        arrange.Children.Add(LayoutMenu());
        arrange.Children.Add(EditButton());
        arrange.Children.Add(AddSlotButton());
        stack.Children.Add(Section("Arrange", arrange));

        var phones = new WrapPanel();
        phones.Children.Add(BezelsButton());
        phones.Children.Add(RecordButton());
        phones.Children.Add(MoreMenu());
        stack.Children.Add(Section("Phones", phones));
        return stack;
    }

    private UIElement DockedScenes()
    {
        var scenes = new WrapPanel();
        if (Model.Scenes.Count == 0) scenes.Children.Add(Hint("None yet. Make one to switch setups with one click."));
        else foreach (var scene in Model.Scenes) scenes.Children.Add(SceneButton(scene));
        scenes.Children.Add(ScenesMenu(Model.Scenes.Count == 0 ? "New Scene" : null));
        return Section("Scenes", scenes);
    }

    private static TextBlock SectionTitle(string title) => new()
    {
        Text = title.ToUpperInvariant(),
        FontSize = 10,
        FontWeight = FontWeights.Bold,
        Foreground = White(128),
        Margin = new Thickness(0, 0, 0, 6),
    };

    private static UIElement Section(string title, UIElement content)
    {
        var stack = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        stack.Children.Add(SectionTitle(title));
        stack.Children.Add(content);
        return stack;
    }

    private static UIElement Hint(string text) => new TextBlock
    {
        Text = text,
        FontSize = 12,
        TextWrapping = TextWrapping.Wrap,
        Foreground = White(153),
        Margin = new Thickness(2, 4, 2, 4),
        MaxWidth = 300,
    };

    // MARK: Buttons

    /// <summary>One item in the control bar.</summary>
    private Button HudButton(string? title, string? glyph, Action action, bool isOn = false, Brush? fill = null, bool enabled = true, string? tip = null)
    {
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        if (glyph != null)
        {
            label.Children.Add(new TextBlock { FontFamily = (FontFamily)Application.Current.Resources["Icons"], Text = glyph, FontSize = 13, VerticalAlignment = VerticalAlignment.Center });
        }
        if (title != null)
        {
            label.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(glyph == null ? 0 : 5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        }
        var button = new Button
        {
            Template = HudTemplate,
            Content = label,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Foreground = fill != null || isOn ? Brushes.White : Themes.ControlText(),
            Background = fill ?? (isOn ? White(36) : Brushes.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(9, 0, 9, 0),
            Height = 28,
            MinWidth = 0,
            Margin = new Thickness(2, 0, 2, 0),
            IsEnabled = enabled,
            ToolTip = tip == null ? null : Tip(tip),
        };
        // So "Press Edit to add to this scene" shows on a button that's off.
        ToolTipService.SetShowOnDisabled(button, true);
        TipTiming(button);
        button.Click += (_, _) => action();
        return button;
    }

    /// <summary>A flat button for the bar, like the Mac's: no box of Windows' own, which drew a button that's
    /// off as a grey box that looks clickable. One that's off is dimmed; one under the pointer lightens.</summary>
    private static readonly ControlTemplate HudTemplate = BuildHudTemplate();
    private static readonly ControlTemplate SolidHudTemplate = BuildHudTemplate(lighten: false);

    private static ControlTemplate BuildHudTemplate(bool lighten = true)
    {
        var template = new ControlTemplate(typeof(Button));
        var chrome = new FrameworkElementFactory(typeof(Border), "Chrome");
        chrome.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        chrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        chrome.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        content.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, new TemplateBindingExtension(Control.ForegroundProperty));
        chrome.AppendChild(content);
        template.VisualTree = chrome;

        var hover = new MultiTrigger();
        hover.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
        hover.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
        hover.Setters.Add(new Setter(Border.BackgroundProperty, White(46), "Chrome"));
        if (lighten) template.Triggers.Add(hover);

        var off = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
        off.Setters.Add(new Setter(UIElement.OpacityProperty, 0.4));
        template.Triggers.Add(off);
        return template;
    }

    private Button HudMenuButton(string? title, string? glyph, Func<IEnumerable<object>> items, bool enabled = true, string? tip = null)
    {
        Button? button = null;
        button = HudButton(title, glyph, () => OpenMenu(button!, items()), enabled: enabled, tip: tip);
        return button;
    }

    private void OpenMenu(UIElement under, IEnumerable<object> items)
    {
        ClosePopups();
        var entries = items.ToList();
        if (presenter)
        {
            foreach (var item in entries.OfType<MenuItem>()) ProtectSubmenus(item);
        }
        var menu = Menus.Context(() => entries);
        menu.PlacementTarget = under;
        menu.Placement = PlacementMode.Bottom;
        menu.Opened += (_, _) =>
        {
            if (presenter) ExcludePopup(menu);
            openMenu = menu;
        };
        menu.Closed += (_, _) =>
        {
            if (openMenu == menu) openMenu = null;
        };
        menu.IsOpen = true;
    }

    private ContextMenu? openMenu;
    private ToolTip? openTip;

    /// <summary>Whether one of the bar's menus is open, so the bar stays while it is.</summary>
    public bool IsMenuOpen => openMenu?.IsOpen == true;

    public void ClosePopups()
    {
        if (openMenu != null) openMenu.IsOpen = false;
        if (openTip != null) openTip.IsOpen = false;
    }

    private static void ProtectSubmenus(MenuItem item)
    {
        if (!item.HasItems) return;
        item.SubmenuOpened += (_, e) =>
        {
            if (e.OriginalSource == item && item.Template.FindName("PART_Popup", item) is Popup { Child: Visual child })
                ExcludePopup(child);
        };
        foreach (var child in item.Items.OfType<MenuItem>()) ProtectSubmenus(child);
    }

    private static void ExcludePopup(Visual popup)
    {
        if (PresentationSource.FromVisual(popup) is HwndSource source) Native.ExcludeFromCapture(source.Handle);
    }

    public static Button StandbyButton(bool on, Action toggle)
    {
        var button = new Button
        {
            Template = on ? SolidHudTemplate : HudTemplate,
            Content = on ? "End Standby" : "Standby",
            Height = 32,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            FontWeight = FontWeights.SemiBold,
            FontSize = 12,
            Foreground = on ? Brushes.Black : Brushes.White,
            Background = on ? Brushes.Orange : White(26),
            BorderThickness = new Thickness(0),
        };
        button.Click += (_, _) => toggle();
        return button;
    }

    private UIElement AddSlotButton() =>
        HudButton("Slot", Glyphs.Add, store.AddSlot, enabled: store.CanAddSlot, tip: "Add a slot another phone can mirror to");

    private UIElement AddMenu() =>
        HudMenuButton("Add", Glyphs.Add, menus.Add, enabled: !Model.IsLocked && !Model.IsOnStandby,
            tip: Model.IsOnStandby ? "End standby first" : Model.IsLocked ? "Press Edit to add to this scene" : "Put a window, a camera or a phone on the Stage");

    private UIElement LayoutMenu() =>
        HudMenuButton("Layout", Glyphs.Layout, menus.Layout, enabled: !Model.IsLocked && !Model.IsOnStandby,
            tip: Model.IsOnStandby ? "End standby first" : Model.IsLocked ? "Press Edit to change how this scene is arranged" : "How the pictures are arranged");

    private UIElement ScenesMenu(string? title) =>
        HudMenuButton(title, title == "New Scene" ? Glyphs.Add : Glyphs.Scenes,
            () => presenter ? menus.SceneManagement() : menus.Scenes(), tip: "Scenes: setups you can switch between");

    private UIElement EditButton()
    {
        bool editing = Model.IsEditing;
        return HudButton(editing ? "Done" : "Edit", editing ? Glyphs.Done : Glyphs.Edit, Model.ToggleEditing, isOn: editing, enabled: !Model.IsOnStandby,
            tip: Model.IsOnStandby ? "End standby first"
                : editing ? (Model.CurrentScene != null ? "Finish arranging. The scene keeps this arrangement until you press Edit again" : "Finish arranging")
                : Model.IsLocked ? "Change this scene: Done keeps it as you leave it" : "Drag pictures to move them and their corners to resize them");
    }

    private UIElement BezelsButton() =>
        HudButton("Bezels", Glyphs.Phone, () => store.SetBezelsForAllSlots(!store.BezelsForAllSlots), isOn: store.BezelsForAllSlots, tip: "Phone frames around every phone");

    private UIElement RecordButton()
    {
        bool recording = store.IsAnyRecording;
        return HudButton(recording ? "Stop" : "Record", recording ? Glyphs.Stop : Glyphs.Record,
            () => { if (store.IsAnyRecording) store.StopAllRecordings(); else store.StartAllRecordings(); },
            fill: Themes.RedBrush(), tip: recording ? "Stop all recordings" : "Record every phone");
    }

    private UIElement MoreMenu() =>
        HudMenuButton("More", Glyphs.Settings, () => new object[]
        {
            Menus.Item("Caption Bar", () => store.SetShowsStageCaption(!store.ShowsStageCaption), isChecked: store.ShowsStageCaption),
            Menus.Submenu("Background", menus.Background()),
            menus.StandbyScreen(),
            menus.PresenterView(),
            Menus.Item("Screenshot All Phones", store.ScreenshotAll, enabled: store.Slots.Any(slot => slot.ShowsPicture)),
            new Separator(),
            Menus.Item("Show Wall", MainWindow.ShowMain),
            Menus.Item("Settings…", () => SettingsWindow.Show(owner(), store)),
        });

    // MARK: Scenes

    /// <summary>The scene selector: a button per scene, lit for the one showing.</summary>
    private Button SceneButton(SavedStageLayout scene, StageReadiness? readiness = null)
    {
        bool current = Model.CurrentSceneId == scene.Id;
        bool changed = current && Model.DiffersFromLockedScene;
        var text = new TextBlock
        {
            Text = scene.Name, FontWeight = FontWeights.SemiBold, FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        var label = new DockPanel { HorizontalAlignment = HorizontalAlignment.Left };
        if (changed || scene.IsLocked)
        {
            var icon = Icon(changed ? "" : Glyphs.Lock, 9); // Undo or lock
            DockPanel.SetDock(icon, Dock.Right);
            label.Children.Add(icon);
        }
        label.Children.Add(text);
        string tooltip = changed ? "Changed for now. Click to put the scene back as you kept it."
            : current ? (scene.IsLocked ? "Showing this scene. Its arrangement is kept until you press Edit." : "Showing this scene. Changes you make are kept in it.")
            : "Switch to this scene";
        var button = new Button
        {
            Foreground = current ? Brushes.Black : White(217),
            Background = current ? Brushes.White : White(20),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 0, 10, 0),
            Height = 28,
            MinWidth = 0,
            Margin = new Thickness(2, 0, 2, 0),
        };
        if (readiness == null)
        {
            button.Content = label;
            text.MaxWidth = 180;
            button.ToolTip = Tip(tooltip);
            TipTiming(button);
        }
        else
        {
            label.ToolTip = Tip(tooltip);
            TipTiming(label);
            var row = new DockPanel();
            var status = SceneStatus(readiness, current);
            DockPanel.SetDock(status, Dock.Right);
            row.Children.Add(status);
            row.Children.Add(label);
            button.Content = row;
            button.Template = SolidHudTemplate;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Margin = new Thickness(0, 0, 0, 4);
        }
        button.Click += (_, _) => menus.ApplyScene(scene.Id);
        return button;
    }

    private static UIElement Icon(string glyph, double size) => new TextBlock
    {
        FontFamily = (FontFamily)Application.Current.Resources["Icons"],
        Text = glyph,
        FontSize = size,
        Margin = new Thickness(5, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center,
    };

    // MARK: Chips

    private List<UIElement> Chips()
    {
        var chips = new List<UIElement>();
        foreach (var slot in Connected) chips.Add(SlotChip(slot));
        foreach (var item in Sources) chips.Add(SourceChip(item));
        return chips;
    }

    /// <summary>A connected phone in the control bar; its menu has what the wall tile's ⋯ menu had.</summary>
    private UIElement SlotChip(Slot slot)
    {
        bool shown = Model.PhoneIsShown(slot.Id.ToString());
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = Themes.StatusBrush(slot.State, slot.IsPictureStuck), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        label.Children.Add(new TextBlock { Text = slot.Name, FontWeight = FontWeights.SemiBold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 180 });
        if (slot.RecordingSince != null)
        {
            label.Children.Add(new TextBlock { Text = "REC", Foreground = Themes.RedBrush(), FontWeight = FontWeights.SemiBold, FontSize = 12, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        }
        string key = slot.Id.ToString();
        return Chip(shown, shown ? "On the Stage. Click to take it off; the arrow has this phone's options." : "Off the Stage. Click to put it on.", label,
            () => Model.TogglePhone(key),
            () =>
            {
                var items = new List<object>
                {
                    Menus.Item("Phone Bezel", () => store.SetBezel(slot, !slot.ShowsBezel), isChecked: slot.ShowsBezel),
                    new Separator(),
                    Menus.Item("Take Screenshot", slot.TakeScreenshot),
                    slot.RecordingSince == null ? Menus.Item("Start Recording", slot.StartRecording) : Menus.Item("Stop Recording", () => slot.StopRecording()),
                    new Separator(),
                    store.IsPoppedOut(slot) ? Menus.Item("Close Own Window", () => store.CloseOwnWindow(slot)) : Menus.Item("Open in Own Window", () => store.OpenOwnWindow(slot)),
                    Menus.Item("More in the Wall…", MainWindow.ShowMain),
                };
                if (Model.PhoneItem(key) is { } item)
                {
                    items.Add(new Separator());
                    items.AddRange(menus.Item(item));
                }
                return items;
            });
    }

    /// <summary>A window or camera on the Stage, in the control bar; its menu moves, changes or removes it.</summary>
    private UIElement SourceChip(StageItem item)
    {
        var label = new StackPanel { Orientation = Orientation.Horizontal };
        label.Children.Add(new TextBlock
        {
            FontFamily = (FontFamily)Application.Current.Resources["Icons"],
            Text = item.Kind == StageSourceKind.Camera ? Glyphs.Video : Glyphs.Window,
            FontSize = 12,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
        });
        label.Children.Add(new TextBlock { Text = item.ChipName, FontWeight = FontWeights.SemiBold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 180 });
        // A minimized window isn't drawn by Windows, so its picture is stuck.
        bool minimized = item.Kind == StageSourceKind.Window && Stage.WindowSource(item) is { IsMinimized: true };
        if (minimized)
        {
            label.Children.Add(new TextBlock
            {
                FontFamily = (FontFamily)Application.Current.Resources["Icons"],
                Text = Glyphs.Warning,
                FontSize = 12,
                Foreground = Brushes.Orange,
                Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            });
        }
        var id = item.Id;
        // The full name first, since the chip may have cut it short.
        string tip = item.Label + "\n" + (minimized ? "This window is minimized, so its picture is stuck. Restore it to update."
            : item.IsHidden ? "Hidden. Click to show it on the Stage again."
            : "On the Stage. Click to hide it; the arrow has its options.");
        return Chip(!item.IsHidden, tip, label,
            () => Model.SetHidden(id, !item.IsHidden),
            () => menus.Item(item));
    }

    /// <summary>A chip in the control bar: clicking it shows or hides that picture on the Stage, and its
    /// arrow opens the picture's options.</summary>
    private UIElement Chip(bool isOn, string tip, UIElement label, Action toggle, Func<IEnumerable<object>> menu)
    {
        var main = new Button
        {
            Content = label,
            Foreground = Brushes.White,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(10, 0, 4, 0),
            Height = 28,
            MinWidth = 0,
        };
        main.Click += (_, _) => toggle();
        var arrow = new Button
        {
            Content = new TextBlock { FontFamily = (FontFamily)Application.Current.Resources["Icons"], Text = Glyphs.ChevronDown, FontSize = 9 },
            Foreground = Brushes.White,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6, 0, 6, 0),
            Height = 28,
            MinWidth = 0,
            ToolTip = Tip("Options for this picture"),
        };
        TipTiming(arrow);
        arrow.Click += (_, _) => OpenMenu(arrow, menu());
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(main);
        row.Children.Add(arrow);
        var chip = new Border
        {
            Child = row,
            CornerRadius = new CornerRadius(8),
            Background = White(isOn ? (byte)46 : (byte)13),
            BorderBrush = White(isOn ? (byte)0 : (byte)64),
            BorderThickness = new Thickness(1),
            Opacity = isOn ? 1 : 0.6,
            Margin = new Thickness(2, 0, 2, 0),
            ToolTip = Tip(tip),
        };
        TipTiming(chip);
        return chip;
    }

    /// <summary>When the bar's tooltips appear and for how long: the same 0.4 seconds as the Mac's hover label, and
    /// until the pointer leaves it (Windows' default is half a second, then gone after five).</summary>
    private static void TipTiming(FrameworkElement element)
    {
        ToolTipService.SetInitialShowDelay(element, 400);
        ToolTipService.SetShowDuration(element, int.MaxValue);
    }

    /// <summary>A tooltip that wraps long text (a window's whole title, say) instead of running off the
    /// screen, and shows all of it, like the Mac's hover label.</summary>
    private ToolTip Tip(string text)
    {
        var tip = new ToolTip
        {
            Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 },
        };
        tip.Opened += (_, _) =>
        {
            if (presenter) ExcludePopup(tip);
            openTip = tip;
        };
        tip.Closed += (_, _) =>
        {
            if (openTip == tip) openTip = null;
        };
        return tip;
    }
}
