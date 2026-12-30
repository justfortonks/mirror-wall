using System.Collections.ObjectModel;

namespace MirrorWall.Core;

/// <summary>One phone slot, as the Stage model sees it.</summary>
public sealed record StagePhoneInfo(string Key, string Name, bool OnStage);

/// <summary>The size of an item's picture: pixels for a window or a camera; for a phone, its size on
/// the Stage in the units of <see cref="Stage.PhoneSize"/> (its frame included, if it has one).</summary>
public readonly record struct StagePictureSize(double Width, double Height);

/// <summary>What the Stage model needs to know about the app around it.</summary>
public interface IStageHost
{
    /// <summary>Every slot, with whether it's on the Stage.</summary>
    IReadOnlyList<StagePhoneInfo> Phones { get; }

    /// <summary>Puts a slot's phone on the Stage or takes it off.</summary>
    void SetPhoneOnStage(string key, bool on);

    /// <summary>The size of the item's picture now, or null when there's no picture to draw (a phone
    /// that isn't mirroring, a window that hasn't started or has stopped, a camera that isn't live).</summary>
    StagePictureSize? PictureOf(StageItem item);
}

/// <summary>One item as the Stage draws it.</summary>
/// <param name="Rect">The picture's place on the Stage, in points, y pointing down.</param>
public sealed record StagePlacedItem(StageItem Item, StageRect Rect, bool HasPicture)
{
    public Guid Id => Item.Id;
}

/// <summary>
/// What's on the Stage and where: phones, windows and cameras, placed by one of the automatic layouts
/// or freely by dragging, and the scenes saved under names. This is the Mac app's StageController
/// without anything that draws, captures or asks: the Stage window draws what this says, and the
/// sources behind the pictures are the app's (StageSources.cs).
///
/// A phone is on the Stage when its slot says so, and this keeps one item per such phone, so the
/// slot's menu, the Stage's chips and View › Phones on Stage all work in a free arrangement too.
/// UI thread only.
/// </summary>
public sealed class StageModel
{
    private IStageHost? host;
    private StageArrangement arrangement;
    private readonly List<SavedStageLayout> scenes;
    private readonly Dictionary<string, string> cameraNames = new(StringComparer.OrdinalIgnoreCase);
    private bool migratedCameraNames;
    private Guid? currentSceneId;
    private StageBackground? defaultBackground;
    /// <summary>Phones taken off the Stage by their slot's switch, with where they were, so one that
    /// comes back goes back to the same place (and the same place in line) instead of the end.</summary>
    private readonly Dictionary<string, (int Index, StageItem Item)> parkedPhones = new();

    public StageModel(StageArrangement arrangement, IEnumerable<SavedStageLayout>? scenes, Guid? currentSceneId,
        StageBackground? defaultBackground, IReadOnlyDictionary<string, string>? cameraNames = null,
        bool isOnStandby = false, string? standbyPicture = null)
    {
        this.arrangement = arrangement;
        this.scenes = scenes?.ToList() ?? [];
        this.currentSceneId = this.scenes.Any(scene => scene.Id == currentSceneId) ? currentSceneId : null;
        this.defaultBackground = defaultBackground;
        IsOnStandby = isOnStandby;
        StandbyPicture = standbyPicture;
        if (cameraNames != null)
        {
            foreach (var (key, name) in cameraNames)
            {
                if (key.Length > 0 && !ScenePreset.IsUnassigned(key) && !string.IsNullOrWhiteSpace(name))
                    this.cameraNames.TryAdd(key, name.Trim());
            }
        }
        CameraNames = new ReadOnlyDictionary<string, string>(this.cameraNames);
        MigrateCameraNames();
    }

    /// <summary>The structure changed: the items, scenes, hiding, locking, editing or selection. The
    /// control bar and the pictures need drawing again.</summary>
    public event Action? Changed;

    /// <summary>Only where pictures are changed (while one is being dragged).</summary>
    public event Action? FramesChanged;

    /// <summary>Something worth saving changed.</summary>
    public event Action? StateChanged;

    // MARK: State

    /// <summary>What's on the Stage now.</summary>
    public StageArrangement Arrangement => arrangement;

    public IReadOnlyList<SavedStageLayout> Scenes => scenes;

    public IReadOnlyDictionary<string, string> CameraNames { get; }

    /// <summary>The scene the Stage is showing (every change is kept in it), if any.</summary>
    public Guid? CurrentSceneId => currentSceneId;

    public SavedStageLayout? CurrentScene => scenes.FirstOrDefault(scene => scene.Id == currentSceneId);

    public SavedStageLayout? NextScene => StageReadiness.NextScene(Scenes, CurrentSceneId);

    public bool IsOnStandby { get; private set; }

    /// <summary>The copied picture for standby, or null for the Mirror Wall screen.</summary>
    public string? StandbyPicture { get; private set; }

    public void SetStandby(bool on)
    {
        if (IsOnStandby == on) return;
        IsOnStandby = on;
        StateChanged?.Invoke();
        Changed?.Invoke();
    }

    public void SetStandbyPicture(string? picture)
    {
        if (StandbyPicture == picture) return;
        StandbyPicture = picture;
        StateChanged?.Invoke();
        Changed?.Invoke();
    }

    /// <summary>Layout editing: pictures can be dragged and resized.</summary>
    public bool IsEditing { get; private set; }

    public Guid? SelectedId { get; private set; }

    /// <summary>The Stage's background, for scenes that don't have their own. Null for plain black.</summary>
    public StageBackground? DefaultBackground => defaultBackground;

    /// <summary>What's behind the pictures now: the scene's own background, else the Stage's.</summary>
    public StageBackground? Background => arrangement.Background ?? defaultBackground;

    public bool SceneHasOwnBackground => arrangement.Background != null;

    /// <summary>The Stage's size in points, as its window last drew it, for placing new items.</summary>
    public (double Width, double Height) AreaSize { get; set; } = (1600, 900);

    /// <summary>Whether the scene showing is locked, so its arrangement can't be changed.</summary>
    public bool IsLocked => CurrentScene?.IsLocked ?? false;

    /// <summary>Whether what's on the Stage now differs from the locked scene it's showing (a picture
    /// hidden for now, say), so choosing the scene again puts it back.</summary>
    public bool DiffersFromLockedScene => CurrentScene is { IsLocked: true } current && !MatchesArrangement(current.Arrangement);

    private bool MatchesArrangement(StageArrangement other) =>
        arrangement.Automatic == other.Automatic && arrangement.Background == other.Background &&
        arrangement.Items.Count == other.Items.Count && arrangement.Items.Zip(other.Items).All(pair =>
        {
            var (item, otherItem) = pair;
            if (item.Kind == StageSourceKind.Camera && string.Equals(item.Key, otherItem.Key, StringComparison.OrdinalIgnoreCase))
                item = item with { Key = otherItem.Key, Name = otherItem.Name };
            return item == otherItem;
        });

    public IEnumerable<string> UsedBackgroundImages
    {
        get
        {
            var used = new HashSet<string>();
            if (StandbyPicture is { } standby) used.Add(standby);
            if (defaultBackground?.Image is { } own) used.Add(own);
            if (arrangement.Background?.Image is { } now) used.Add(now);
            foreach (var scene in scenes)
            {
                if (scene.Arrangement.Background?.Image is { } image) used.Add(image);
            }
            return used;
        }
    }

    // MARK: Phones

    /// <summary>Starts following the slots, which decide which phones are on the Stage.</summary>
    public void Attach(IStageHost stageHost)
    {
        host = stageHost;
        RestorePhones();
        Sync();
        if (migratedCameraNames)
        {
            migratedCameraNames = false;
            StateChanged?.Invoke();
        }
    }

    /// <summary>At launch, the phones that were on the Stage come back onto it, each where it was: always
    /// for a free arrangement or a scene, which say where each phone goes. (An automatic layout without
    /// scenes follows Settings › Wall › Stage › Phones on the Stage, as before layouts.)</summary>
    private void RestorePhones()
    {
        if (host == null || !(arrangement.IsFree || currentSceneId != null)) return;
        var wanted = arrangement.Items.Where(item => item.Kind == StageSourceKind.Phone).Select(item => item.Key).ToHashSet();
        foreach (var phone in host.Phones.Where(phone => wanted.Contains(phone.Key) && !phone.OnStage).ToList())
        {
            host.SetPhoneOnStage(phone.Key, true);
        }
    }

    /// <summary>Makes the phone items match the slots that are on the Stage: one each, in the order they
    /// were put on, and none for a slot that's off the Stage or gone. Call it whenever a slot changes.</summary>
    public void Sync()
    {
        if (host == null) return;
        var phones = host.Phones;
        var items = arrangement.Items.ToList();
        bool changed = false;
        for (int index = items.Count - 1; index >= 0; index--)
        {
            var item = items[index];
            if (item.Kind != StageSourceKind.Phone) continue;
            if (phones.FirstOrDefault(phone => phone.Key == item.Key)?.OnStage ?? false) continue;
            parkedPhones[item.Key] = (index, item);
            items.RemoveAt(index);
            changed = true;
        }
        foreach (var phone in phones.Where(phone => phone.OnStage))
        {
            int index = items.FindIndex(item => item.Kind == StageSourceKind.Phone && item.Key == phone.Key);
            if (index >= 0)
            {
                if (items[index].Label != phone.Name)
                {
                    items[index] = items[index] with { Label = phone.Name, Name = null };
                    changed = true;
                }
            }
            else if (parkedPhones.Remove(phone.Key, out var parked))
            {
                // Back where it was.
                var item = parked.Item.Label == phone.Name ? parked.Item : parked.Item with { Label = phone.Name, Name = null };
                if (arrangement.IsFree && item.Frame == null) item = item with { Frame = Stage.DefaultFrame(items.Count) };
                items.Insert(Math.Min(parked.Index, items.Count), item);
                changed = true;
            }
            else
            {
                items.Add(StageItem.Create(StageSourceKind.Phone, phone.Key, phone.Name, arrangement.IsFree ? Stage.DefaultFrame(items.Count) : null));
                changed = true;
            }
        }
        if (!changed) return;
        arrangement = arrangement with { Items = items };
        if (SelectedId is { } selected && !items.Any(item => item.Id == selected)) SelectedId = null;
        Persist();
    }

    // MARK: What each item shows

    private bool HasPicture(StageItem item) => host?.PictureOf(item) != null;

    /// <summary>The shape of the item's picture (width over height) as the Stage draws it, a phone's with
    /// its frame if it has one; null while there's no picture.</summary>
    public double? AspectOf(StageItem item)
    {
        if (host?.PictureOf(item) is not { } size || size.Height <= 0) return null;
        double aspect = size.Width / size.Height;
        return item.Kind == StageSourceKind.Phone ? aspect : item.TurnedAspect(aspect);
    }

    // MARK: Placing items

    /// <summary>The items to draw on a Stage of this size, back to front. A phone that isn't mirroring
    /// isn't drawn, even while editing (its outline there was confusing); it keeps its place for when
    /// it connects.</summary>
    public IReadOnlyList<StagePlacedItem> PlacedItems(double width, double height)
    {
        if (host == null || width <= 0 || height <= 0) return [];
        var shown = new List<(StageItem Item, bool Picture, double? Aspect, StagePictureSize? Size)>();
        foreach (var item in arrangement.Items)
        {
            if (item.IsHidden) continue;
            var size = host.PictureOf(item);
            bool picture = size != null;
            if (item.Kind == StageSourceKind.Phone && !picture) continue;
            shown.Add((item, picture, AspectOf(item), size));
        }

        if (arrangement.Automatic is { } layout)
        {
            var sizes = shown.Select(entry => entry.Item.Kind == StageSourceKind.Phone && entry.Size is { } phone
                ? (phone.Width, phone.Height)
                : Stage.SourceSize(entry.Aspect ?? 16.0 / 9.0)).ToList();
            var frames = Stage.Frames(sizes, layout, width, height);
            return shown.Select((entry, index) => new StagePlacedItem(entry.Item, frames[index], entry.Picture)).ToList();
        }

        var placed = new List<StagePlacedItem>();
        for (int index = 0; index < shown.Count; index++)
        {
            var entry = shown[index];
            var box = (entry.Item.Frame ?? Stage.DefaultFrame(index)).Scaled(width, height);
            var rect = entry.Aspect is { } aspect ? Stage.Fit(aspect, box) : box;
            placed.Add(new StagePlacedItem(entry.Item, rect, entry.Picture));
        }
        return placed;
    }

    // MARK: Choosing the arrangement

    public void SetAutomatic(StageLayout layout)
    {
        if (IsLocked || arrangement.Automatic == layout) return;
        arrangement = arrangement with { Automatic = layout };
        Persist();
    }

    /// <summary>Free placement: each picture stays where it is now, and can be dragged anywhere.</summary>
    public void MakeFree() => BeginFreeArrangement(AreaSize.Width, AreaSize.Height);

    /// <summary>Switches to a free arrangement, keeping every picture where it is now.</summary>
    public void BeginFreeArrangement(double width, double height)
    {
        if (IsLocked || arrangement.Automatic == null || width <= 0 || height <= 0) return;
        var items = arrangement.Items.ToList();
        foreach (var entry in PlacedItems(width, height))
        {
            int index = items.FindIndex(item => item.Id == entry.Item.Id);
            if (index >= 0) items[index] = items[index] with { Frame = entry.Rect.Scaled(1 / width, 1 / height) };
        }
        // What isn't on the Stage now (a phone that isn't mirroring) gets a box of its own.
        for (int index = 0; index < items.Count; index++)
        {
            if (items[index].Frame == null) items[index] = items[index] with { Frame = Stage.DefaultFrame(index) };
        }
        arrangement = arrangement with { Automatic = null, Items = items };
        Persist();
    }

    /// <summary>Edit and Done, the Stage's one way to arrange it. Done also locks the scene showing, which
    /// keeps its arrangement as it is now; Edit on a locked scene unlocks it, and starts editing.</summary>
    public void ToggleEditing()
    {
        if (IsOnStandby) return;
        if (IsEditing)
        {
            if (CurrentScene is { IsLocked: false })
            {
                SetLocked(true);
                return;
            }
            IsEditing = false;
            SelectedId = null;
        }
        else if (IsLocked)
        {
            SetLocked(false);
            return;
        }
        else
        {
            IsEditing = true;
        }
        Changed?.Invoke();
    }

    /// <summary>Locks the current scene, keeping its arrangement as it is now, or unlocks it to change it
    /// again (which starts editing).</summary>
    public void SetLocked(bool locked)
    {
        int index = scenes.FindIndex(scene => scene.Id == currentSceneId);
        if (index < 0) return;
        if (locked)
        {
            scenes[index] = scenes[index] with { Arrangement = arrangement, Locked = true };
            IsEditing = false;
            SelectedId = null;
        }
        else
        {
            scenes[index] = scenes[index] with { Locked = null };
            IsEditing = true;
        }
        Persist();
    }

    public void Select(Guid? id)
    {
        if (SelectedId == id) return;
        SelectedId = id;
        Changed?.Invoke();
    }

    /// <summary>Puts a picture, as it's drawn, at this place on a Stage of this size. Call
    /// <see cref="CommitChange"/> when the dragging is over.</summary>
    public void SetPicture(Guid id, StageRect rect, double width, double height)
    {
        int index = IndexOf(id);
        if (IsLocked || width <= 0 || height <= 0 || index < 0) return;
        var items = arrangement.Items.ToList();
        items[index] = items[index] with { Frame = rect.Scaled(1 / width, 1 / height) };
        arrangement = arrangement with { Items = items };
        FramesChanged?.Invoke();
    }

    public void CommitChange() => Persist();

    private int IndexOf(Guid id)
    {
        for (int index = 0; index < arrangement.Items.Count; index++)
        {
            if (arrangement.Items[index].Id == id) return index;
        }
        return -1;
    }

    /// <summary>Moves an item one place earlier (-1) or later (+1) among those on view: left or right in an
    /// automatic layout, behind or in front in a free one.</summary>
    public void MoveItem(Guid id, int step)
    {
        int index = IndexOf(id);
        if (IsLocked || step == 0 || index < 0) return;
        int target = index + step;
        while (target >= 0 && target < arrangement.Items.Count && !IsOnView(arrangement.Items[target])) target += step;
        if (target < 0 || target >= arrangement.Items.Count) return;
        var items = arrangement.Items.ToList();
        var moving = items[index];
        items.RemoveAt(index);
        items.Insert(target, moving);
        arrangement = arrangement with { Items = items };
        Persist();
    }

    public bool CanMoveItem(Guid id, int step)
    {
        int index = IndexOf(id);
        if (IsLocked || index < 0) return false;
        int target = index + step;
        while (target >= 0 && target < arrangement.Items.Count && !IsOnView(arrangement.Items[target])) target += step;
        return target >= 0 && target < arrangement.Items.Count;
    }

    /// <summary>Phones that aren't mirroring have nothing to draw, so moving past them changes nothing.</summary>
    private bool IsOnView(StageItem item) => item.Kind != StageSourceKind.Phone || HasPicture(item);

    // MARK: Adding and removing

    private StageRect? NewFrame() => arrangement.IsFree ? Stage.DefaultFrame(arrangement.Items.Count) : null;

    /// <summary>Puts a phone's slot on the Stage, where it waits for the phone.</summary>
    public void AddPhone(string key)
    {
        host?.SetPhoneOnStage(key, true);
        Sync();
    }

    /// <summary>Puts a window or a camera on the Stage, selected.</summary>
    public StageItem AddItem(StageSourceKind kind, string key, string label)
    {
        var item = StageItem.Create(kind, key, label, NewFrame());
        if (kind == StageSourceKind.Camera) item = item with { Name = cameraNames.GetValueOrDefault(key) };
        arrangement = arrangement with { Items = arrangement.Items.Append(item).ToList() };
        SelectedId = item.Id;
        Persist();
        return item;
    }

    /// <summary>Points an item at another window or camera. Returns the key it had, or null if there's no
    /// such item.</summary>
    public string? ChangeSource(Guid id, string key, string label)
    {
        int index = IndexOf(id);
        if (index < 0) return null;
        var item = arrangement.Items[index];
        string? cameraName = item.Kind == StageSourceKind.Camera ? cameraNames.GetValueOrDefault(key) : null;
        if (item.Kind != StageSourceKind.Phone && ScenePreset.IsUnassigned(item.Key))
        {
            StageArrangement Fill(StageArrangement target)
            {
                if (!target.Items.Any(other => other.Kind == item.Kind && other.Key == item.Key) ||
                    (item.Kind == StageSourceKind.Window && target.Items.Any(other => other.Kind == item.Kind && other.Key == key)))
                    return target;
                return target with
                {
                    Items = target.Items.Select(other => other.Kind == item.Kind && other.Key == item.Key
                        ? other with { Key = key, Label = label, Name = item.Kind == StageSourceKind.Camera ? cameraName : other.Name }
                        : other).ToArray(),
                };
            }

            for (int sceneIndex = 0; sceneIndex < scenes.Count; sceneIndex++)
            {
                var scene = scenes[sceneIndex];
                var filled = Fill(scene.Arrangement);
                if (!ReferenceEquals(filled, scene.Arrangement)) scenes[sceneIndex] = scene with { Arrangement = filled };
            }
            arrangement = Fill(arrangement);
            SelectedId = id;
            Persist();
            return item.Key;
        }
        var items = arrangement.Items.ToList();
        items[index] = item with { Key = key, Label = label, Name = item.Kind == StageSourceKind.Camera ? cameraName : item.Name };
        arrangement = arrangement with { Items = items };
        SelectedId = id;
        Persist();
        return item.Key;
    }

    /// <summary>Shows or hides a picture, keeping its place in the scene (the control bar's chips).</summary>
    public void SetHidden(Guid id, bool hidden)
    {
        int index = IndexOf(id);
        if (index < 0) return;
        var items = arrangement.Items.ToList();
        items[index] = items[index] with { Hidden = hidden ? true : null };
        arrangement = arrangement with { Items = items };
        if (hidden && SelectedId == id) SelectedId = null;
        Persist();
    }

    /// <summary>A phone's chip: shows or hides its picture, putting the phone on the Stage first if it
    /// isn't.</summary>
    public void TogglePhone(string key)
    {
        var item = arrangement.Items.FirstOrDefault(item => item.Kind == StageSourceKind.Phone && item.Key == key);
        if (item != null) SetHidden(item.Id, !item.IsHidden);
        else AddPhone(key);
    }

    /// <summary>Whether a phone's picture is on the Stage now (on, and not hidden).</summary>
    public bool PhoneIsShown(string key) =>
        arrangement.Items.Any(item => item.Kind == StageSourceKind.Phone && item.Key == key && !item.IsHidden);

    public StageItem? PhoneItem(string key) =>
        arrangement.Items.FirstOrDefault(item => item.Kind == StageSourceKind.Phone && item.Key == key);

    /// <summary>Turns a window's or camera's picture a quarter turn: 1 clockwise, -1 counterclockwise.</summary>
    public void Rotate(Guid id, int step)
    {
        int index = IndexOf(id);
        if (IsLocked || index < 0) return;
        var items = arrangement.Items.ToList();
        int turns = ((items[index].QuarterTurns + step) % 4 + 4) % 4;
        items[index] = items[index] with { Turns = turns == 0 ? null : turns };
        arrangement = arrangement with { Items = items };
        Persist();
    }

    /// <summary>Gives a window or camera on the Stage a name of its own, or (null) takes it back to its own.</summary>
    public void RenameItem(Guid id, string? name)
    {
        int index = IndexOf(id);
        if (index < 0) return;
        if (arrangement.Items[index].Kind == StageSourceKind.Camera)
        {
            RenameCamera(arrangement.Items[index].Key, name);
            return;
        }
        var items = arrangement.Items.ToList();
        items[index] = items[index] with { Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim() };
        arrangement = arrangement with { Items = items };
        Persist();
    }

    public void RenameCamera(string key, string? name)
    {
        name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        if (!ScenePreset.IsUnassigned(key))
        {
            if (name == null) cameraNames.Remove(key);
            else cameraNames[key] = name;
        }
        UpdateCameraItems(item => string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase) ? item with { Name = name } : item);
        Persist(updateCurrentScene: false);
    }

    private void MigrateCameraNames()
    {
        // The arrangement supplies older names first, then the scenes in their saved order.
        foreach (var item in arrangement.Items.Concat(scenes.SelectMany(scene => scene.Arrangement.Items)))
        {
            if (item.Kind == StageSourceKind.Camera && !ScenePreset.IsUnassigned(item.Key) && !string.IsNullOrWhiteSpace(item.Name))
                migratedCameraNames |= cameraNames.TryAdd(item.Key, item.Name.Trim());
        }
        migratedCameraNames |= UpdateCameraItems(item =>
            item.Name == null && cameraNames.TryGetValue(item.Key, out string? name) ? item with { Name = name } : item);
    }

    private bool UpdateCameraItems(Func<StageItem, StageItem> update)
    {
        bool changed = false;
        StageArrangement Update(StageArrangement original)
        {
            var items = original.Items.Select(item => item.Kind == StageSourceKind.Camera ? update(item) : item).ToList();
            if (original.Items.SequenceEqual(items)) return original;
            changed = true;
            return original with { Items = items };
        }

        arrangement = Update(arrangement);
        for (int index = 0; index < scenes.Count; index++)
        {
            var scene = scenes[index];
            var updated = Update(scene.Arrangement);
            if (!ReferenceEquals(updated, scene.Arrangement)) scenes[index] = scene with { Arrangement = updated };
        }
        return changed;
    }

    /// <summary>Takes an item off the Stage. A phone's slot stays; it's just off the Stage.</summary>
    public void Remove(Guid id)
    {
        int index = IndexOf(id);
        if (index < 0) return;
        var item = arrangement.Items[index];
        if (item.Kind == StageSourceKind.Phone) host?.SetPhoneOnStage(item.Key, false);
        arrangement = arrangement with { Items = arrangement.Items.Where(other => other.Id != id).ToList() };
        // Taken off on purpose: it doesn't keep its place for coming back.
        if (item.Kind == StageSourceKind.Phone) parkedPhones.Remove(item.Key);
        if (SelectedId == id) SelectedId = null;
        Persist();
        Sync();
    }

    // MARK: Window

    /// <summary>The Stage window closed.</summary>
    public void Suspend()
    {
        if (!IsEditing && SelectedId == null) return;
        IsEditing = false;
        SelectedId = null;
        Changed?.Invoke();
    }

    // MARK: Scenes

    /// <summary>Switches the Stage to a scene: its pictures where it put them, and its phones on the
    /// Stage (others off).</summary>
    public void Apply(SavedStageLayout scene)
    {
        // Choosing the scene showing again puts a locked one back as it was kept.
        if (scene.Id == currentSceneId && !(scene.IsLocked && !MatchesArrangement(scene.Arrangement))) return;
        arrangement = scene.Arrangement;
        currentSceneId = scene.Id;
        SelectedId = null;
        // The scene says where its phones go.
        parkedPhones.Clear();
        if (scene.IsLocked) IsEditing = false;
        if (host != null)
        {
            var wanted = arrangement.Items.Where(item => item.Kind == StageSourceKind.Phone).Select(item => item.Key).ToHashSet();
            foreach (var phone in host.Phones.ToList())
            {
                bool shouldBeOn = wanted.Contains(phone.Key);
                if (phone.OnStage != shouldBeOn) host.SetPhoneOnStage(phone.Key, shouldBeOn);
            }
        }
        Sync();
        Persist();
    }

    public string UniqueSceneName(string name, Guid? excluding = null) =>
        WindowFeedName.Unique(name, scenes.Where(scene => scene.Id != excluding).Select(scene => scene.Name));

    /// <summary>Appends imported scenes without applying one or saving edits into the current scene.</summary>
    public void AppendScenes(IEnumerable<SavedStageLayout> imported)
    {
        var added = imported.ToArray();
        if (added.Length == 0) return;
        var names = scenes.Select(scene => scene.Name).ToHashSet();
        foreach (var scene in added)
        {
            string name = WindowFeedName.Unique(scene.Name, names);
            scenes.Add(scene with { Name = name });
            names.Add(name);
        }
        StateChanged?.Invoke();
        Changed?.Invoke();
    }

    /// <summary>Makes a new scene, starting as a copy of what's on the Stage now, and switches to it,
    /// ready to arrange: it's kept as you change it until you lock it.</summary>
    public SavedStageLayout CreateScene(string name)
    {
        // A background the scene showing has for itself stays with that scene.
        var copy = arrangement with { Background = null };
        var scene = new SavedStageLayout(Guid.NewGuid(), UniqueSceneName(name), copy);
        scenes.Add(scene);
        arrangement = copy;
        currentSceneId = scene.Id;
        IsEditing = true;
        Persist();
        return scene;
    }

    public void RenameCurrentScene(string name)
    {
        if (currentSceneId is { } id) RenameScene(id, name);
    }

    public void RenameScene(Guid id, string name)
    {
        int index = scenes.FindIndex(scene => scene.Id == id);
        if (index < 0) return;
        scenes[index] = scenes[index] with { Name = UniqueSceneName(name, id) };
        Persist();
    }

    public void DeleteCurrentScene()
    {
        if (currentSceneId is { } id) DeleteScene(id);
    }

    public void DeleteScene(Guid id)
    {
        int removed = scenes.RemoveAll(scene => scene.Id == id);
        if (removed == 0) return;
        if (currentSceneId == id)
        {
            currentSceneId = null;
            // Its own background went with it.
            arrangement = arrangement with { Background = null };
        }
        Persist();
    }

    /// <summary>Moves the current scene one place earlier (-1) or later (+1) in the scene buttons.</summary>
    public void MoveCurrentScene(int step)
    {
        int index = scenes.FindIndex(scene => scene.Id == currentSceneId);
        int other = index + step;
        if (index < 0 || other < 0 || other >= scenes.Count) return;
        (scenes[index], scenes[other]) = (scenes[other], scenes[index]);
        Persist();
    }

    // MARK: Background

    /// <summary>Sets the Stage's background, for every scene without its own (null for plain black).</summary>
    public void SetDefaultBackground(StageBackground? background)
    {
        defaultBackground = background;
        if (currentSceneId == null && arrangement.Background != null) arrangement = arrangement with { Background = null };
        Persist();
    }

    /// <summary>Gives the current scene a background of its own, or (null) the Stage's again. Kept in the
    /// scene even when it's locked.</summary>
    public void SetSceneBackground(StageBackground? background)
    {
        arrangement = arrangement with { Background = background };
        int index = scenes.FindIndex(scene => scene.Id == currentSceneId);
        if (index >= 0) scenes[index] = scenes[index] with { Arrangement = scenes[index].Arrangement with { Background = background } };
        Persist();
    }

    // MARK: Saving

    /// <summary>Saves what's on the Stage, into the current scene too unless it's locked.</summary>
    private void Persist(bool updateCurrentScene = true)
    {
        int index = scenes.FindIndex(scene => scene.Id == currentSceneId);
        if (updateCurrentScene && index >= 0 && !scenes[index].IsLocked && scenes[index].Arrangement != arrangement)
        {
            scenes[index] = scenes[index] with { Arrangement = arrangement };
        }
        migratedCameraNames = false;
        StateChanged?.Invoke();
        Changed?.Invoke();
    }
}
