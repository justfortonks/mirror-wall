using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>
/// The Stage's control bar: a chip per connected phone, window and camera (click it to show or hide that
/// picture; its arrow has the picture's options), then add slot, add to the Stage, layout, scenes, edit,
/// bezels, record and more. On the Stage it's one bar along the top that fades with the mouse; in its
/// own window (<see cref="Panel"/>) it's laid out in sections instead. Built afresh whenever what it
/// shows changes; see <see cref="StageWindow"/>.
/// </summary>
internal sealed class StageControls
{
    private readonly SlotStore store;
    private readonly StageMenus menus;
    private readonly Func<Window> owner;

    public StageControls(SlotStore store, StageMenus menus, Func<Window> owner)
    {
        this.store = store;
        this.menus = menus;
        this.owner = owner;
    }

    private StageController Stage => store.Stage;
    private StageModel Model => store.Stage.Model;

    private List<Slot> Connected => store.Slots.Where(slot => slot.ShowsPicture).ToList();
    private List<StageItem> Sources => Model.Arrangement.Items.Where(item => item.Kind != StageSourceKind.Phone).ToList();

    private static Brush White(byte alpha) => Themes.Frozen(Color.FromArgb(alpha, 255, 255, 255));

    // MARK: The bar and the panel

    /// <summary>On the Stage: one bar along the top.</summary>
    public UIElement Bar()
    {
        // Wraps onto a second row in a narrow window instead of running off its edge.
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        if (Model.Scenes.Count > 0)
        {
            foreach (var button in SceneButtons()) row.Children.Add(button);
            row.Children.Add(Divider());
        }
        var chips = Chips();
        foreach (var chip in chips) row.Children.Add(chip);
        if (chips.Count > 0) row.Children.Add(Divider());
        row.Children.Add(AddSlotButton());
        row.Children.Add(AddMenu());
        row.Children.Add(LayoutMenu());
        row.Children.Add(ScenesMenu(Model.Scenes.Count == 0 ? "Scenes" : null));
        row.Children.Add(EditButton());
        row.Children.Add(BezelsButton());
        row.Children.Add(RecordButton());
        if (CameraButton(withTitle: false) is { } camera) row.Children.Add(camera);
        row.Children.Add(MoreMenu(withTitle: false));
        var panel = Themes.Panel();
        return new Border
        {
            Child = row,
            Background = new SolidColorBrush(Color.FromArgb(217, panel.R, panel.G, panel.B)),
            CornerRadius = new CornerRadius(13),
            BorderBrush = White(15),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(5),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Direction = 270, Opacity = 0.35 },
            HorizontalAlignment = HorizontalAlignment.Center,
        };
    }

    /// <summary>In its own window: Scenes, then what's on the Stage, then the tools, each in its own section,
    /// wrapping onto more rows instead of growing wider.</summary>
    public UIElement Panel()
    {
        var stack = new StackPanel { Margin = new Thickness(14) };

        var scenes = new WrapPanel();
        if (Model.Scenes.Count == 0)
        {
            scenes.Children.Add(Hint("None yet. Make one to switch setups with one click."));
        }
        else
        {
            foreach (var button in SceneButtons()) scenes.Children.Add(button);
        }
        scenes.Children.Add(ScenesMenu(Model.Scenes.Count == 0 ? "New Scene" : null));
        stack.Children.Add(Section("Scenes", scenes, first: true));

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
        if (CameraButton(withTitle: true) is { } camera) phones.Children.Add(camera);
        phones.Children.Add(MoreMenu(withTitle: true));
        stack.Children.Add(Section("Phones", phones));
        return stack;
    }

    private static UIElement Section(string title, UIElement content, bool first = false)
    {
        var stack = new StackPanel { Margin = new Thickness(0, first ? 0 : 14, 0, 0) };
        stack.Children.Add(new TextBlock
        {
            Text = title.ToUpperInvariant(),
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = White(128),
            Margin = new Thickness(0, 0, 0, 6),
        });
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

    private static UIElement Divider() =>
        new Rectangle { Width = 1, Height = 18, Fill = White(36), Margin = new Thickness(4, 0, 4, 0) };

    // MARK: Buttons

    /// <summary>One item in the control bar.</summary>
    private static Button HudButton(string? title, string? glyph, Action action, bool isOn = false, Brush? fill = null, bool enabled = true, string? tip = null)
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

    private static ControlTemplate BuildHudTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var chrome = new FrameworkElementFactory(typeof(Border), "Chrome");
        chrome.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        chrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        chrome.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        content.SetValue(System.Windows.Documents.TextElement.ForegroundProperty, new TemplateBindingExtension(Control.ForegroundProperty));
        chrome.AppendChild(content);
        template.VisualTree = chrome;

        var hover = new MultiTrigger();
        hover.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
        hover.Conditions.Add(new Condition(UIElement.IsEnabledProperty, true));
        hover.Setters.Add(new Setter(Border.BackgroundProperty, White(46), "Chrome"));
        template.Triggers.Add(hover);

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
        var menu = Menus.Context(() => items);
        menu.PlacementTarget = under;
        menu.Placement = PlacementMode.Bottom;
        menu.Opened += (_, _) => openMenus++;
        menu.Closed += (_, _) => openMenus--;
        menu.IsOpen = true;
    }

    private int openMenus;

    /// <summary>Whether one of the bar's menus is open, so the bar stays while it is.</summary>
    public bool IsMenuOpen => openMenus > 0;

    private UIElement AddSlotButton() =>
        HudButton("Slot", Glyphs.Add, store.AddSlot, enabled: store.CanAddSlot, tip: "Add a slot another phone can mirror to");

    private UIElement AddMenu() =>
        HudMenuButton("Add", Glyphs.Add, () => menus.Add(), enabled: !Model.IsLocked,
            tip: Model.IsLocked ? "Press Edit to add to this scene" : "Put a window, a camera or a phone on the Stage");

    private UIElement LayoutMenu() =>
        HudMenuButton("Layout", Glyphs.Layout, () => menus.Layout(), enabled: !Model.IsLocked,
            tip: Model.IsLocked ? "Press Edit to change how this scene is arranged" : "How the pictures are arranged");

    private UIElement ScenesMenu(string? title) =>
        HudMenuButton(title, title == "New Scene" ? Glyphs.Add : Glyphs.Scenes, () => menus.Scenes(), tip: "Scenes: setups you can switch between");

    private UIElement EditButton()
    {
        bool editing = Model.IsEditing;
        return HudButton(editing ? "Done" : "Edit", editing ? Glyphs.Done : Glyphs.Edit, Model.ToggleEditing, isOn: editing,
            tip: editing ? (Model.CurrentScene != null ? "Finish arranging. The scene keeps this arrangement until you press Edit again" : "Finish arranging")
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

    /// <summary>Stage as Camera, one click: lit while the camera is on. Nothing before Windows 11.</summary>
    private UIElement? CameraButton(bool withTitle)
    {
        if (!StageCamera.IsAvailable) return null;
        bool on = store.Camera.IsOn;
        return HudButton(withTitle ? "Stage as Camera" : null, Glyphs.Video, () => store.Camera.Toggle(owner()), isOn: on,
            tip: on ? "Stage as Camera is on. Click to turn it off" : "Show the Stage as a camera in Teams, Zoom and other apps");
    }

    private UIElement MoreMenu(bool withTitle) =>
        HudMenuButton(withTitle ? "More" : null, Glyphs.Settings, () => new object[]
        {
            Menus.Item("Caption Bar", () => store.SetShowsStageCaption(!store.ShowsStageCaption), isChecked: store.ShowsStageCaption),
            Menus.Submenu("Background", menus.Background()),
            Menus.Item("Controls in Their Own Window", () => Stage.SetControlsPoppedOut(!Stage.ControlsPoppedOut), isChecked: Stage.ControlsPoppedOut),
        }.Concat(Menus.StageCameraItems(store, owner())).Concat(new object[]
        {
            Menus.Item("Screenshot All Phones", store.ScreenshotAll, enabled: store.Slots.Any(slot => slot.ShowsPicture)),
            new Separator(),
            Menus.Item("Show Wall", MainWindow.ShowMain),
            Menus.Item("Settings…", () => SettingsWindow.Show(owner(), store)),
        }));

    // MARK: Scenes

    /// <summary>The scene selector: a button per scene, lit for the one showing.</summary>
    private IEnumerable<UIElement> SceneButtons()
    {
        foreach (var scene in Model.Scenes)
        {
            bool current = Model.CurrentSceneId == scene.Id;
            bool changed = current && Model.DiffersFromLockedScene;
            var id = scene.Id;
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new TextBlock { Text = scene.Name, FontWeight = FontWeights.SemiBold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 180 });
            if (changed) label.Children.Add(Icon("", 9)); // Undo
            else if (scene.IsLocked) label.Children.Add(Icon(Glyphs.Lock, 9));
            var button = new Button
            {
                Content = label,
                Foreground = current ? Brushes.Black : White(217),
                Background = current ? Brushes.White : White(20),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 0, 10, 0),
                Height = 28,
                MinWidth = 0,
                Margin = new Thickness(2, 0, 2, 0),
                ToolTip = Tip(changed ? "Changed for now. Click to put the scene back as you kept it."
                    : current ? (scene.IsLocked ? "Showing this scene. Its arrangement is kept until you press Edit." : "Showing this scene. Changes you make are kept in it.")
                    : "Switch to this scene"),
            };
            TipTiming(button);
            button.Click += (_, _) => menus.ApplyScene(id);
            yield return button;
        }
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
        label.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = Themes.StatusBrush(slot.State), Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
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
    private static ToolTip Tip(string text) => new()
    {
        Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 320 },
    };
}
