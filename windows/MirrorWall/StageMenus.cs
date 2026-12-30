using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>
/// The Stage's menus: what to add, how to arrange, scenes, backgrounds, and one picture's options. They
/// serve the control bar, the Stage's right-click menu and the wall's View menu, so each is built when it
/// opens, from what's on the Stage then. <paramref name="owner"/> is the window dialogs and pickers belong
/// to.
/// </summary>
internal sealed class StageMenus
{
    private readonly SlotStore store;
    private readonly Func<Window> owner;

    public StageMenus(SlotStore store, Func<Window> owner)
    {
        this.store = store;
        this.owner = owner;
    }

    private StageController Stage => store.Stage;
    private StageModel Model => store.Stage.Model;

    public MenuItem Standby(string? shortcut = null) =>
        Menus.Item("Standby", store.ToggleStageStandby, isChecked: Model.IsOnStandby, shortcut: shortcut);

    public void BindStandbyShortcut(Window window) =>
        window.InputBindings.Add(new KeyBinding(new RelayCommand(store.ToggleStageStandby), Key.D1, ModifierKeys.Control | ModifierKeys.Shift));

    public MenuItem PresenterView()
    {
        bool showing = store.StageIsOpen && Stage.ControlsPoppedOut;
        return Menus.Item("Presenter View", () => store.SetPresenterView(!showing), isChecked: showing);
    }

    public MenuItem StandbyScreen() => Menus.Submenu("Standby Screen",
    [
        Menus.Item("Plain Black", () => Stage.SetStandbyPicture(null), isChecked: Model.StandbyPicture == null),
        BuiltInBackgrounds(Model.StandbyPicture, picture => Stage.SetStandbyPicture(picture)),
        Menus.Item("Picture…", () =>
        {
            if (Stage.ChooseBackgroundPicture(owner(), "Choose a picture for the standby screen")?.Image is { } picture)
                Stage.SetStandbyPicture(picture);
        }, isChecked: Model.StandbyPicture != null && !StageBuiltInBackgrounds.IsBuiltIn(Model.StandbyPicture)),
    ]);

    /// <summary>What can be added to the Stage: a window, a camera, or a phone's slot.</summary>
    public IEnumerable<object> Add()
    {
        yield return Menus.Item("Window…", () => Stage.AddWindow(owner()), enabled: StageWindowSource.IsSupported);
        var cameras = new List<object>();
        if (Stage.Cameras.Count == 0) cameras.Add(Menus.Item("No cameras found", () => { }, enabled: false));
        foreach (var device in Stage.Cameras) cameras.Add(Menus.Item(Stage.CameraDisplayName(device), () => Stage.AddCamera(device)));
        if (Stage.Cameras.Count > 0)
        {
            cameras.Add(new Separator());
            cameras.Add(Menus.Submenu("Rename", Stage.Cameras.Select(device =>
                Menus.Item(Stage.CameraDisplayName(device), () => Stage.PromptRenameCamera(owner(), device.Id, Stage.CameraDisplayName(device))))));
        }
        yield return Menus.Submenu("Camera", cameras);
        var offStage = store.Slots.Where(slot => !slot.ShowsOnStage).ToList();
        if (offStage.Count > 0)
        {
            yield return Menus.Submenu("Phone Slot", offStage.Select(slot =>
            {
                string key = slot.Id.ToString();
                return Menus.Item(slot.Name, () => Model.AddPhone(key));
            }));
        }
    }

    /// <summary>The Stage's layouts: the automatic ones and free placement, ticked for the one in use.</summary>
    public IEnumerable<object> Layout()
    {
        foreach (var layout in Enum.GetValues<StageLayout>())
        {
            yield return Menus.Item(MirrorWall.Core.Stage.Title(layout), () => Model.SetAutomatic(layout), isChecked: Model.Arrangement.Automatic == layout);
        }
        yield return Menus.Item("Free (Drag to Arrange)", Model.MakeFree, isChecked: Model.Arrangement.IsFree);
    }

    /// <summary>The scenes, ticked for the one showing, and making, renaming and deleting them.</summary>
    public IEnumerable<object> Scenes()
    {
        foreach (var scene in Model.Scenes)
        {
            var id = scene.Id;
            yield return Menus.Item(scene.Name, () => ApplyScene(id), isChecked: Model.CurrentSceneId == id);
        }
        if (Model.Scenes.Count > 0) yield return new Separator();
        foreach (var item in SceneManagement(Model.Scenes.Count == 0 ? "Make a Scene of This Setup…" : "New Scene…"))
            yield return item;
    }

    public IEnumerable<object> SceneManagement(string newTitle = "New Scene…")
    {
        yield return Menus.Item(newTitle, () => Stage.PromptNewScene(owner()));
        if (Model.CurrentScene is { } current)
        {
            yield return Menus.Item($"Rename “{current.Name}”…", () => Stage.PromptRename(owner()));
            yield return Menus.Item($"Move “{current.Name}” Left", () => Model.MoveCurrentScene(-1), enabled: Model.Scenes[0].Id != current.Id);
            yield return Menus.Item($"Move “{current.Name}” Right", () => Model.MoveCurrentScene(1), enabled: Model.Scenes[^1].Id != current.Id);
            yield return Menus.Item($"Delete “{current.Name}”…", () => Stage.PromptDelete(owner()));
        }
        yield return new Separator();
        yield return Menus.Item("Import Scenes…", () => Stage.ImportScenes(owner()));
        yield return Menus.Item("Export Scenes…", () => Stage.ExportScenes(owner()),
            enabled: Model.Scenes.Count > 0 || Model.Arrangement.Items.Count > 0);
    }

    /// <summary>Switches to a scene by its ID, as it is when the click lands.</summary>
    public void ApplyScene(Guid id)
    {
        if (Model.Scenes.FirstOrDefault(scene => scene.Id == id) is { } scene) Model.Apply(scene);
    }

    /// <summary>The background choices: for the scene showing, and for every scene without its own.</summary>
    public IEnumerable<object> Background()
    {
        if (Model.CurrentScene is { } current)
        {
            yield return new MenuItem { Header = $"“{current.Name}” only", IsEnabled = false };
            yield return Menus.Item("Same as Other Scenes", () => Stage.SetSceneBackground(null), isChecked: !Model.SceneHasOwnBackground);
            foreach (var item in BackgroundChoices(Model.Arrangement.Background, Stage.SetSceneBackground)) yield return item;
            yield return new Separator();
            yield return Menus.Submenu("Other Scenes", DefaultBackground());
        }
        else
        {
            foreach (var item in DefaultBackground()) yield return item;
        }
    }

    private IEnumerable<object> DefaultBackground()
    {
        yield return Menus.Item("Plain Black", () => Stage.SetDefaultBackground(null), isChecked: Model.DefaultBackground == null);
        foreach (var item in BackgroundChoices(Model.DefaultBackground, Stage.SetDefaultBackground)) yield return item;
    }

    private static readonly (string Name, string Hex)[] Colors =
    [
        ("Black", "#000000"),
        ("Charcoal", "#1C1C1E"),
        ("Slate", "#2E3440"),
        ("Navy", "#0B1F3A"),
        ("Green Screen", "#00B140"),
        ("White", "#FFFFFF"),
    ];

    /// <summary>A color (a few ready-made, or any) or a picture.</summary>
    private IEnumerable<object> BackgroundChoices(StageBackground? current, Action<StageBackground?> choose)
    {
        var colors = new List<object>();
        foreach (var (name, hex) in Colors)
        {
            colors.Add(Menus.Item(name, () => choose(new StageBackground(hex)), isChecked: current?.Image == null && current?.Color == hex));
        }
        colors.Add(new Separator());
        colors.Add(Menus.Item("Other Color…", () =>
        {
            if (StageController.ChooseBackgroundColor(owner(), current?.Color) is { } hex) choose(new StageBackground(hex));
        }));
        yield return Menus.Submenu("Color", colors);
        yield return BuiltInBackgrounds(current?.Image, picture => choose(new StageBackground(Image: picture)));
        yield return Menus.Item("Picture…", () =>
        {
            if (Stage.ChooseBackgroundPicture(owner()) is { } picture) choose(picture);
        }, isChecked: current?.Image != null && !StageBuiltInBackgrounds.IsBuiltIn(current.Image));
    }

    private static MenuItem BuiltInBackgrounds(string? current, Action<string> choose) =>
        Menus.Submenu("Built-In", StageBuiltInBackgrounds.Choices.Select(choice =>
            Menus.Item(choice.Name, () => choose(choice.Image), isChecked: current == choice.Image)));

    /// <summary>The options for one picture on the Stage, for its chip and its right-click menu.</summary>
    public IEnumerable<object> Item(StageItem item)
    {
        switch (item.Kind)
        {
            case StageSourceKind.Window:
                var source = Stage.WindowSource(item);
                yield return Menus.Item("Show Mouse Pointer", () =>
                {
                    if (source != null) source.ShowsPointer = !source.ShowsPointer;
                }, isChecked: source?.ShowsPointer ?? false, enabled: source != null);
                yield return Menus.Item("Choose Another Window…", () => Stage.ChooseWindow(item, owner()), enabled: StageWindowSource.IsSupported);
                yield return Menus.Item("Rename…", () => Stage.PromptRenameItem(owner(), item), enabled: !Model.IsLocked);
                if (item.Name != null) yield return Menus.Item("Use the Window's Own Name", () => Model.RenameItem(item.Id, null), enabled: !Model.IsLocked);
                yield return new Separator();
                break;
            case StageSourceKind.Camera:
                // The chip may have kept its caption even though the camera's saved name changed.
                if (Model.Arrangement.Items.FirstOrDefault(current => current.Id == item.Id) is not { } camera) yield break;
                var cameras = Stage.Cameras.Select(device => (object)Menus.Item(Stage.CameraDisplayName(device), () => Stage.ChooseCamera(device, camera),
                    isChecked: string.Equals(device.Id, camera.Key, StringComparison.OrdinalIgnoreCase))).ToList();
                if (cameras.Count == 0) cameras.Add(Menus.Item("No cameras found", () => { }, enabled: false));
                yield return Menus.Submenu("Choose Another Camera", cameras);
                yield return Menus.Item("Rename…", () => Stage.PromptRenameItem(owner(), camera));
                if (camera.Name != null) yield return Menus.Item("Use the Camera's Own Name", () => Model.RenameCamera(camera.Key, null));
                yield return new Separator();
                break;
        }
        // A locked scene keeps its arrangement.
        bool locked = Model.IsLocked;
        var id = item.Id;
        if (item.Kind != StageSourceKind.Phone)
        {
            yield return Menus.Item("Rotate Right", () => Model.Rotate(id, 1), enabled: !locked);
            yield return Menus.Item("Rotate Left", () => Model.Rotate(id, -1), enabled: !locked);
            yield return new Separator();
        }
        bool free = Model.Arrangement.IsFree;
        yield return Menus.Item(free ? "Send Backward" : "Move Left", () => Model.MoveItem(id, -1), enabled: !locked && Model.CanMoveItem(id, -1));
        yield return Menus.Item(free ? "Bring Forward" : "Move Right", () => Model.MoveItem(id, 1), enabled: !locked && Model.CanMoveItem(id, 1));
        yield return new Separator();
        yield return Menus.Item("Remove from Stage", () => Stage.Remove(item), enabled: !locked);
    }

    /// <summary>A tick for each slot, to choose which phones appear on the Stage.</summary>
    public IEnumerable<object> PhonesOnStage() => store.Slots.Select(slot =>
    {
        int id = slot.Id;
        return Menus.Item(slot.PhoneName is { } phone ? $"{slot.Name} ({phone})" : slot.Name, () =>
        {
            if (store.Slots.FirstOrDefault(current => current.Id == id) is { } current)
                store.SetShowsOnStage(current, !current.ShowsOnStage);
        }, isChecked: slot.ShowsOnStage);
    }).ToList();
}
