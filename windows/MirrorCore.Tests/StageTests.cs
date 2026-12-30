using System.Text.Json;
using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class StageSceneTests
{
    private static readonly StageRect Area = new(0, 0, 1000, 600);

    [Fact]
    public void FitCentersAPictureInABox()
    {
        // A 2:1 picture in a square box fills its width, with room above and below.
        Assert.Equal(new StageRect(100, 150, 200, 100), Stage.Fit(2, new StageRect(100, 100, 200, 200)));
        // A 1:2 picture fills its height, with room at the sides.
        Assert.Equal(new StageRect(150, 100, 100, 200), Stage.Fit(0.5, new StageRect(100, 100, 200, 200)));
        // No shape known: the box itself.
        var box = new StageRect(1, 2, 3, 4);
        Assert.Equal(box, Stage.Fit(0, box));
    }

    [Fact]
    public void ALongTitleIsCutShortOnItsChipAndANameWins()
    {
        var window = StageItem.Create(StageSourceKind.Window, "k", "Google Chrome – Credit Card, Mortgage, Banking, Auto | Chase Online");
        Assert.Equal(StageItem.ChipNameLimit, window.ChipName.Length);
        Assert.EndsWith("…", window.ChipName);
        Assert.StartsWith(window.ChipName[..^1], window.Label);
        var named = window with { Name = "  Bank  " };
        Assert.Equal("Bank", named.DisplayName);
        Assert.Equal("Bank", named.ChipName);
        Assert.Equal(window.Label, (window with { Name = "   " }).DisplayName);
        Assert.Equal("Cam", StageItem.Create(StageSourceKind.Camera, "c", "Cam").ChipName);
    }

    [Fact]
    public void SourceSizes()
    {
        Assert.Equal(1.2, Stage.SourceSize(2).Width, 4);
        Assert.Equal(0.6, Stage.SourceSize(2).Height, 4);
        Assert.Equal(0.5, Stage.SourceSize(0.5).Width, 4);
        Assert.Equal(1, Stage.SourceSize(0.5).Height, 4);
        Assert.Equal(1.2, Stage.SourceSize(0).Width, 4);
    }

    [Fact]
    public void ClampKeepsARectangleInside()
    {
        Assert.Equal(new StageRect(0, 550, 100, 50), new StageRect(-20, 590, 100, 50).Clamped(Area));
        Assert.Equal(new StageRect(900, 0, 100, 50), new StageRect(950, -5, 100, 50).Clamped(Area));
        // Bigger than the area: lined up with its top left.
        Assert.Equal(new StageRect(0, 30, 2000, 50), new StageRect(30, 30, 2000, 50).Clamped(Area));
    }

    [Fact]
    public void ResizingKeepsTheShapeAndTheOppositeCorner()
    {
        var rect = new StageRect(100, 100, 200, 100);
        // Dragging the bottom right corner outward grows it from the top left.
        var bigger = rect.Resizing(StageCorner.BottomRight, 100, 50, 20, Area);
        Assert.Equal(100, bigger.X, 4);
        Assert.Equal(100, bigger.Y, 4);
        Assert.Equal(300, bigger.Width, 4);
        Assert.Equal(150, bigger.Height, 4);
        // Dragging the top left corner outward (up and left) grows it from the bottom right.
        var fromTopLeft = rect.Resizing(StageCorner.TopLeft, -40, -20, 20, Area);
        Assert.Equal(300, fromTopLeft.MaxX, 4);
        Assert.Equal(200, fromTopLeft.MaxY, 4);
        Assert.Equal(240, fromTopLeft.Width, 4);
        Assert.Equal(120, fromTopLeft.Height, 4);
    }

    [Fact]
    public void ResizingStopsAtTheSmallestAndTheEdge()
    {
        var rect = new StageRect(100, 100, 200, 100);
        var tiny = rect.Resizing(StageCorner.BottomRight, -500, -500, 40, Area);
        Assert.Equal(40, tiny.Width, 4);
        Assert.Equal(20, tiny.Height, 4);
        // Growing past the right edge stops at the Stage's width, moving left to stay inside.
        var huge = rect.Resizing(StageCorner.BottomRight, 5000, 2500, 40, Area);
        Assert.Equal(1000, huge.Width, 4);
        Assert.Equal(0, huge.X, 4);
        Assert.Equal(2, huge.Width / huge.Height, 4);
        // Against the right edge, dragging the right corner out still grows it, leftward.
        var atEdge = new StageRect(800, 100, 200, 100);
        var grown = atEdge.Resizing(StageCorner.BottomRight, 100, 50, 40, Area);
        Assert.Equal(300, grown.Width, 4);
        Assert.Equal(1000, grown.MaxX, 4);
    }

    [Fact]
    public void TurnsSwapTheShape()
    {
        var item = StageItem.Create(StageSourceKind.Camera, "c", "Cam");
        Assert.Equal(16.0 / 9.0, item.TurnedAspect(16.0 / 9.0), 4);
        Assert.Equal(9.0 / 16.0, (item with { Turns = 1 }).TurnedAspect(16.0 / 9.0), 4);
        Assert.Equal(2, (item with { Turns = 2 }).TurnedAspect(2), 4);
        Assert.Equal(3, (item with { Turns = -1 }).QuarterTurns);
        Assert.False(item.IsHidden);
    }

    [Fact]
    public void SnapPullsEdgesAndMiddlesToTargets()
    {
        var rect = new StageRect(8, 100, 100, 50);
        // Its left edge is 8 from the Stage's edge, within 12: snaps left by 8. Vertically nothing is near.
        var offset = Stage.SnapOffset(rect, [0, 500, 1000], [0, 300, 600], 12);
        Assert.Equal(-8, offset.Dx, 4);
        Assert.Equal(0, offset.Dy, 4);
        // Its middle (x = 58 + 450) lines up with the Stage's middle.
        Assert.Equal(5, Stage.SnapOffset(new StageRect(445, 100, 100, 50), [500], [], 12).Dx, 4);
        // Too far to snap.
        Assert.Equal(0, Stage.SnapOffset(new StageRect(100, 100, 50, 50), [0], [0], 12).Dx);
    }

    [Fact]
    public void DefaultFramesCascadeAndStayInside()
    {
        Assert.NotEqual(Stage.DefaultFrame(0), Stage.DefaultFrame(1));
        for (int index = 0; index < 20; index++)
        {
            var frame = Stage.DefaultFrame(index);
            Assert.True(frame.MaxX <= 1);
            Assert.True(frame.MaxY <= 1);
        }
    }

    [Fact]
    public void ArrangementsSurviveSaving()
    {
        var phone = StageItem.Create(StageSourceKind.Phone, "1", "Slot 1", new StageRect(0.1, 0.2, 0.3, 0.4));
        var window = StageItem.Create(StageSourceKind.Window, "Docs – Edge", "Docs – Edge");
        var camera = StageItem.Create(StageSourceKind.Camera, @"\\?\usb#vid_046d", "Brio") with { Turns = 1, Hidden = true };
        var free = new SavedStageLayout(Guid.NewGuid(), "Demo", new StageArrangement { Automatic = null, Items = [phone, window, camera] });
        var automatic = new SavedStageLayout(Guid.NewGuid(), "Row", new StageArrangement { Automatic = StageLayout.Grid, Items = [window] });
        var json = JsonSerializer.Serialize(new[] { free, automatic });
        var back = JsonSerializer.Deserialize<SavedStageLayout[]>(json)!;
        Assert.Equal(free, back[0]);
        Assert.Equal(automatic, back[1]);
        Assert.True(back[0].Arrangement.IsFree);
        Assert.False(back[1].Arrangement.IsFree);
        Assert.Null(back[0].Arrangement.Items[1].Frame);
        Assert.Equal(1, back[0].Arrangement.Items[2].QuarterTurns);
        Assert.True(back[0].Arrangement.Items[2].IsHidden);
    }

    [Fact]
    public void LockAndBackgroundSurviveSaving()
    {
        var scene = new SavedStageLayout(Guid.NewGuid(), "Demo", new StageArrangement { Background = new StageBackground("#00B140", "a.png") }, true);
        var back = JsonSerializer.Deserialize<SavedStageLayout>(JsonSerializer.Serialize(scene))!;
        Assert.Equal(scene, back);
        Assert.True(back.IsLocked);
        // A scene saved before locking and backgrounds reads as unlocked, with no background.
        var old = JsonSerializer.Deserialize<SavedStageLayout>("""{"Id":"6F9619FF-8B86-D011-B42D-00C04FC964FF","Name":"Old","Arrangement":{"Automatic":"SideBySide","Items":[]}}""")!;
        Assert.False(old.IsLocked);
        Assert.Null(old.Arrangement.Background);
    }

    [Fact]
    public void BuiltInBackgroundChoicesAndLookup()
    {
        var choices = StageBuiltInBackgrounds.Choices;
        string[] slugs = ["deep-slate", "deep-pine", "warm-umber", "deep-cobalt", "deep-plum"];
        Assert.Equal(new[] { "Deep Slate", "Deep Pine", "Warm Umber", "Deep Cobalt", "Deep Plum" }, choices.Select(choice => choice.Name));
        Assert.Equal(slugs.Select(slug => $"builtin:{slug}"), choices.Select(choice => choice.Image));
        Assert.Equal(slugs, choices.Select(choice => StageBuiltInBackgrounds.Slug(choice.Image)));
        foreach (string unknown in new[] { "builtin:missing", "builtin:Deep-Slate", "builtin:deep-slate.png", "builtin:../deep-slate", "builtin:" })
        {
            Assert.True(StageBuiltInBackgrounds.IsBuiltIn(unknown));
            Assert.Null(StageBuiltInBackgrounds.Slug(unknown));
        }
        Assert.False(StageBuiltInBackgrounds.IsBuiltIn("BUILTIN:deep-slate"));
        Assert.False(StageBuiltInBackgrounds.IsBuiltIn("deep-slate.png"));
        Assert.Null(StageBuiltInBackgrounds.Slug("deep-slate"));
    }

    [Fact]
    public void BuiltInBackgroundSurvivesSaving()
    {
        var scene = new SavedStageLayout(Guid.NewGuid(), "Demo", new StageArrangement { Background = new StageBackground(Image: "builtin:deep-slate") });
        var back = JsonSerializer.Deserialize<SavedStageLayout>(JsonSerializer.Serialize(scene))!;
        Assert.Equal(scene, back);
        Assert.Equal("builtin:deep-slate", back.Arrangement.Background?.Image);
    }

    [Fact]
    public void TheLayoutSettingStillReadsOldNumbers()
    {
        // Before scenes, the Stage's layout was saved as a number.
        Assert.Equal(StageLayout.Stacked, JsonSerializer.Deserialize<StageLayout>("1"));
        Assert.Equal("\"Grid\"", JsonSerializer.Serialize(StageLayout.Grid));
    }

    [Fact]
    public void HexColors()
    {
        var green = StageColor.Components("#00B140");
        Assert.Equal(0, green!.Value.Red);
        Assert.Equal(177.0 / 255, green.Value.Green, 4);
        Assert.Equal(64.0 / 255, green.Value.Blue, 4);
        Assert.NotNull(StageColor.Components("ffffff"));
        Assert.Null(StageColor.Components("#FFF"));
        Assert.Null(StageColor.Components("#GGGGGG"));
        Assert.Equal("#00B140", StageColor.Hex(0, 177.0 / 255, 64.0 / 255));
        Assert.Equal("#FF00FF", StageColor.Hex(2, -1, 1));
    }
}

public class WindowFeedNameTests
{
    [Fact]
    public void NamesFromAppAndTitle()
    {
        Assert.Equal("Remote Desktop – Studio PC", WindowFeedName.Make("Remote Desktop", "Studio PC"));
        Assert.Equal("Edge", WindowFeedName.Make("Edge", "  "));
        Assert.Equal("Calculator", WindowFeedName.Make("Calculator", "Calculator"));
        Assert.Equal("Untitled", WindowFeedName.Make(null, "Untitled"));
        Assert.Equal("Window", WindowFeedName.Make(null, null));
    }

    [Fact]
    public void LongTitlesAreShortened()
    {
        var name = WindowFeedName.Make("Edge", new string('a', 200));
        Assert.Equal("Edge – " + new string('a', WindowFeedName.LongestTitle) + "…", name);
    }

    [Fact]
    public void UniqueNames()
    {
        Assert.Equal("Edge", WindowFeedName.Unique("Edge", ["Notes"]));
        Assert.Equal("Edge 2", WindowFeedName.Unique("Edge", ["Edge"]));
        Assert.Equal("Edge 3", WindowFeedName.Unique("Edge", ["Edge", "Edge 2"]));
    }

    [Fact]
    public void StageKeyReusesASavedMatchEvenWhenTheBaseIsFree()
    {
        var saved = new HashSet<string> { "Edge 2", "Edge 10" };
        Assert.Equal("Edge 2", WindowFeedName.Choose("Edge", new HashSet<string>(), saved, _ => true));
        Assert.Equal("Edge 10", WindowFeedName.Choose("Edge", new HashSet<string> { "Edge 2" }, saved, _ => true));
        Assert.Equal("Edge", WindowFeedName.Choose("Edge", new HashSet<string>(), new HashSet<string> { "Edge" }, _ => true));
    }

    [Fact]
    public void StageKeySkipsWindowsOnStageAndSavedKeysForOtherWindows()
    {
        Assert.Equal("Edge 4", WindowFeedName.Choose("Edge", new HashSet<string> { "Edge 2" }, new HashSet<string> { "Edge", "Edge 3" }, _ => false));
        var otherFamilies = new HashSet<string> { "Edge 02", "Edge 1", "Edge 2 3", "Edge News" };
        Assert.Equal("Edge", WindowFeedName.Choose("Edge", new HashSet<string>(), otherFamilies, _ => true));
    }
}

/// <summary>A stand-in for the app: slots that can be on the Stage, and pictures that exist or not.</summary>
internal sealed class FakeStageHost : IStageHost
{
    public List<(string Key, string Name, bool OnStage, bool Mirroring)> Slots { get; } = new();
    public Dictionary<string, StagePictureSize> Pictures { get; } = new();

    public FakeStageHost(params string[] keys)
    {
        foreach (string key in keys) Slots.Add((key, $"Slot {key}", false, true));
    }

    public IReadOnlyList<StagePhoneInfo> Phones => Slots.Select(slot => new StagePhoneInfo(slot.Key, slot.Name, slot.OnStage)).ToList();

    public void SetPhoneOnStage(string key, bool on)
    {
        int index = Slots.FindIndex(slot => slot.Key == key);
        Slots[index] = Slots[index] with { OnStage = on };
    }

    public void Mirroring(string key, bool on)
    {
        int index = Slots.FindIndex(slot => slot.Key == key);
        Slots[index] = Slots[index] with { Mirroring = on };
    }

    public StagePictureSize? PictureOf(StageItem item)
    {
        if (item.Kind == StageSourceKind.Phone)
        {
            return Slots.Any(slot => slot.Key == item.Key && slot.Mirroring) ? new StagePictureSize(0.5, 1) : null;
        }
        return Pictures.TryGetValue(item.Key, out var size) ? size : null;
    }
}

public class StageModelTests
{
    private static StageModel NewModel(FakeStageHost host, StageArrangement? arrangement = null, IEnumerable<SavedStageLayout>? scenes = null, Guid? current = null)
    {
        var model = new StageModel(arrangement ?? new StageArrangement(), scenes, current, null);
        model.Attach(host);
        return model;
    }

    private static string[] Keys(StageModel model) => model.Arrangement.Items.Select(item => item.Key).ToArray();

    [Fact]
    public void PhonesOnTheStageGetOneItemEachInTheOrderTheyWerePut()
    {
        var host = new FakeStageHost("1", "2", "3");
        var model = NewModel(host);
        Assert.Empty(model.Arrangement.Items);
        model.AddPhone("2");
        model.AddPhone("1");
        Assert.Equal(["2", "1"], Keys(model));
        // Named after the slot, and renamed with it.
        host.Slots[0] = host.Slots[0] with { Name = "Demo" };
        model.Sync();
        Assert.Equal("Demo", model.PhoneItem("1")!.Label);
    }

    [Fact]
    public void APhoneTakenOffAndPutBackReturnsToTheSamePlace()
    {
        var host = new FakeStageHost("1", "2", "3");
        var model = NewModel(host);
        foreach (string key in new[] { "1", "2", "3" }) model.AddPhone(key);
        model.MakeFree();
        model.SetPicture(model.PhoneItem("2")!.Id, new StageRect(100, 50, 200, 400), 1600, 900);
        model.CommitChange();
        var frame = model.PhoneItem("2")!.Frame;
        // Its slot's own switch takes it off the Stage.
        host.SetPhoneOnStage("2", false);
        model.Sync();
        Assert.Equal(["1", "3"], Keys(model));
        host.SetPhoneOnStage("2", true);
        model.Sync();
        Assert.Equal(["1", "2", "3"], Keys(model));
        Assert.Equal(frame, model.PhoneItem("2")!.Frame);
        // Taken off with Remove on purpose, it goes to the end.
        model.Remove(model.PhoneItem("1")!.Id);
        Assert.False(host.Slots[0].OnStage);
        model.AddPhone("1");
        Assert.Equal(["2", "3", "1"], Keys(model));
    }

    [Fact]
    public void PhonesComeBackAtLaunchForFreeArrangementsAndScenes()
    {
        var phone = StageItem.Create(StageSourceKind.Phone, "2", "Slot 2", new StageRect(0.1, 0.1, 0.3, 0.6));
        var free = new StageArrangement { Automatic = null, Items = [phone] };
        var host = new FakeStageHost("1", "2");
        NewModel(host, free);
        Assert.False(host.Slots[0].OnStage);
        Assert.True(host.Slots[1].OnStage);

        // An automatic layout with no scene follows the setting instead.
        var automatic = new StageArrangement { Items = [phone] };
        var other = new FakeStageHost("1", "2");
        NewModel(other, automatic);
        Assert.False(other.Slots[1].OnStage);

        // With a scene showing, the phones it names come back.
        var scene = new SavedStageLayout(Guid.NewGuid(), "Demo", automatic);
        var third = new FakeStageHost("1", "2");
        NewModel(third, automatic, [scene], scene.Id);
        Assert.True(third.Slots[1].OnStage);
    }

    [Fact]
    public void AutomaticLayoutsPlaceWhatHasAPictureAndSkipIdlePhones()
    {
        var host = new FakeStageHost("1", "2");
        var model = NewModel(host);
        model.AddPhone("1");
        model.AddPhone("2");
        host.Mirroring("2", false);
        var window = model.AddItem(StageSourceKind.Window, "Edge", "Edge");
        host.Pictures["Edge"] = new StagePictureSize(1920, 1080);
        var placed = model.PlacedItems(1600, 900);
        // The idle phone isn't drawn; the phone and the window are, inside the Stage.
        Assert.Equal([model.PhoneItem("1")!.Id, window.Id], placed.Select(entry => entry.Id).ToArray());
        Assert.All(placed, entry =>
        {
            Assert.True(entry.HasPicture);
            Assert.True(entry.Rect.X >= 0 && entry.Rect.MaxX <= 1600.0001);
            Assert.True(entry.Rect.Y >= 0 && entry.Rect.MaxY <= 900.0001);
        });
        // A window with no picture yet still takes a place, as a 16:9 box.
        host.Pictures.Clear();
        Assert.Equal(2, model.PlacedItems(1600, 900).Count);
        // Hidden items aren't drawn.
        model.SetHidden(window.Id, true);
        Assert.Single(model.PlacedItems(1600, 900));
    }

    [Fact]
    public void FreeArrangementKeepsPicturesWhereTheyWereAndFitsThemInTheirBoxes()
    {
        var host = new FakeStageHost("1");
        var model = NewModel(host);
        model.AddPhone("1");
        var window = model.AddItem(StageSourceKind.Window, "Edge", "Edge");
        host.Pictures["Edge"] = new StagePictureSize(1920, 1080);
        var before = model.PlacedItems(1600, 900).Select(entry => entry.Rect).ToArray();
        model.BeginFreeArrangement(1600, 900);
        Assert.True(model.Arrangement.IsFree);
        var after = model.PlacedItems(1600, 900).Select(entry => entry.Rect).ToArray();
        for (int index = 0; index < before.Length; index++)
        {
            Assert.Equal(before[index].X, after[index].X, 3);
            Assert.Equal(before[index].Y, after[index].Y, 3);
            Assert.Equal(before[index].Width, after[index].Width, 3);
            Assert.Equal(before[index].Height, after[index].Height, 3);
        }
        // A turned window fits its box with the shape swapped.
        model.Rotate(window.Id, 1);
        var turned = model.PlacedItems(1600, 900).Single(entry => entry.Id == window.Id).Rect;
        Assert.True(turned.Height > turned.Width);
        // Items added to a free arrangement get a box of their own.
        var camera = model.AddItem(StageSourceKind.Camera, "cam", "Cam");
        Assert.NotNull(model.Arrangement.Items.Single(item => item.Id == camera.Id).Frame);
    }

    [Fact]
    public void MovingSkipsIdlePhones()
    {
        var host = new FakeStageHost("1", "2");
        var model = NewModel(host);
        model.AddPhone("1");
        model.AddPhone("2");
        var window = model.AddItem(StageSourceKind.Window, "Edge", "Edge");
        host.Mirroring("2", false);
        // Phone 2 isn't mirroring, so the window moves past it to the front of the line.
        Assert.True(model.CanMoveItem(window.Id, -1));
        model.MoveItem(window.Id, -1);
        Assert.Equal(["Edge", "1", "2"], Keys(model));
        Assert.False(model.CanMoveItem(window.Id, -1));
        Assert.True(model.CanMoveItem(window.Id, 1));
    }

    [Fact]
    public void ScenesKeepEveryChangeUntilLocked()
    {
        var host = new FakeStageHost("1", "2");
        var model = NewModel(host);
        model.AddPhone("1");
        var scene = model.CreateScene("Demo");
        Assert.Equal(scene.Id, model.CurrentSceneId);
        Assert.True(model.IsEditing);
        model.AddPhone("2");
        Assert.Equal(2, model.CurrentScene!.Arrangement.Items.Count);
        model.SetLocked(true);
        Assert.True(model.IsLocked);
        Assert.False(model.IsEditing);
        Assert.False(model.DiffersFromLockedScene);
        // Hiding a picture in a locked scene lasts only until the scene is chosen again.
        model.SetHidden(model.PhoneItem("2")!.Id, true);
        Assert.True(model.DiffersFromLockedScene);
        Assert.False(model.CurrentScene!.Arrangement.Items[1].IsHidden);
        model.Apply(model.CurrentScene!);
        Assert.False(model.DiffersFromLockedScene);
        Assert.False(model.PhoneItem("2")!.IsHidden);
        // Edit unlocks a locked scene and starts editing; Done locks it again, as it is now.
        model.ToggleEditing();
        Assert.False(model.IsLocked);
        Assert.True(model.IsEditing);
        model.AddPhone("1");
        model.ToggleEditing();
        Assert.True(model.IsLocked);
        Assert.False(model.IsEditing);
    }

    [Fact]
    public void LockedScenesRejectLayoutChangesButAllowTemporarySourceChanges()
    {
        var model = NewModel(new FakeStageHost("1"));
        var window = model.AddItem(StageSourceKind.Window, "Window", "Window");
        model.AddItem(StageSourceKind.Camera, "Camera", "Camera");
        model.CreateScene("Demo");
        model.SetLocked(true);
        var saved = model.Arrangement;

        model.SetAutomatic(StageLayout.Grid);
        model.MakeFree();
        model.BeginFreeArrangement(1600, 900);
        model.MoveItem(window.Id, 1);
        model.Rotate(window.Id, 1);
        model.SetPicture(window.Id, new StageRect(10, 10, 100, 100), 1600, 900);
        Assert.Equal(saved, model.Arrangement);
        Assert.False(model.CanMoveItem(window.Id, 1));

        model.AddPhone("1");
        model.ChangeSource(window.Id, "Another Window", "Another Window");
        Assert.True(model.DiffersFromLockedScene);
        Assert.Equal(saved, model.CurrentScene!.Arrangement);
        model.Apply(model.CurrentScene!);
        Assert.Equal(saved, model.Arrangement);
    }

    [Fact]
    public void EditAndDoneWorkWithoutAScene()
    {
        var model = NewModel(new FakeStageHost("1"));
        Assert.False(model.IsEditing);
        model.ToggleEditing();
        Assert.True(model.IsEditing);
        model.ToggleEditing();
        Assert.False(model.IsEditing);
        Assert.False(model.IsLocked);
    }

    [Fact]
    public void SwitchingScenesPutsTheirPhonesOnTheStage()
    {
        var host = new FakeStageHost("1", "2");
        var model = NewModel(host);
        model.AddPhone("1");
        var first = model.CreateScene("One");
        // The second scene starts as a copy of the first; changes now go into it, not the first.
        var second = model.CreateScene("Two");
        model.Remove(model.PhoneItem("1")!.Id);
        model.AddPhone("2");
        Assert.False(host.Slots[0].OnStage);
        Assert.True(host.Slots[1].OnStage);
        model.Apply(model.Scenes.Single(scene => scene.Id == first.Id));
        Assert.True(host.Slots[0].OnStage);
        Assert.False(host.Slots[1].OnStage);
        Assert.Equal(["1"], Keys(model));
        model.Apply(model.Scenes.Single(scene => scene.Id == second.Id));
        Assert.True(host.Slots[1].OnStage);
        Assert.False(host.Slots[0].OnStage);
        Assert.Equal(["2"], Keys(model));
    }

    [Fact]
    public void SceneNamesStayUniqueAndCanBeRenamedMovedAndDeleted()
    {
        var model = NewModel(new FakeStageHost("1"));
        var a = model.CreateScene("Demo");
        var b = model.CreateScene("Demo");
        Assert.Equal("Demo 2", b.Name);
        // Renaming to its own name keeps it; taking the other scene's name gets a number.
        model.RenameCurrentScene("Demo 2");
        Assert.Equal("Demo 2", model.CurrentScene!.Name);
        model.RenameCurrentScene("Demo");
        Assert.Equal("Demo 2", model.CurrentScene!.Name);
        model.MoveCurrentScene(-1);
        Assert.Equal(b.Id, model.Scenes[0].Id);
        model.MoveCurrentScene(-1);
        Assert.Equal(b.Id, model.Scenes[0].Id);
        model.DeleteCurrentScene();
        Assert.Null(model.CurrentSceneId);
        Assert.Single(model.Scenes);
        Assert.Equal(a.Id, model.Scenes[0].Id);
    }

    [Fact]
    public void RenameAndDeleteKeepTheirTargetWhenAnotherSceneIsCurrent()
    {
        var model = NewModel(new FakeStageHost("1"));
        var first = model.CreateScene("First");
        model.SetSceneBackground(new StageBackground(null, "first.png"));
        var second = model.CreateScene("Second");
        var background = new StageBackground(null, "second.png");
        model.SetSceneBackground(background);

        model.RenameScene(first.Id, "Renamed");
        Assert.Equal("Renamed", model.Scenes[0].Name);
        Assert.Equal("Second", model.CurrentScene!.Name);

        model.DeleteScene(first.Id);
        model.RenameScene(first.Id, "Gone");
        model.DeleteScene(first.Id);
        Assert.Equal(second.Id, Assert.Single(model.Scenes).Id);
        Assert.Equal(second.Id, model.CurrentSceneId);
        Assert.Equal(background, model.Arrangement.Background);
        Assert.DoesNotContain("first.png", model.UsedBackgroundImages);

        model.DeleteScene(second.Id);
        Assert.Null(model.CurrentSceneId);
        Assert.Null(model.Arrangement.Background);
    }

    [Fact]
    public void BackgroundsBelongToASceneOrToTheStage()
    {
        var model = NewModel(new FakeStageHost("1"));
        Assert.Null(model.Background);
        model.SetDefaultBackground(new StageBackground("#000000"));
        Assert.Equal("#000000", model.Background!.Color);
        model.CreateScene("Demo");
        model.SetSceneBackground(new StageBackground(null, "a.png"));
        Assert.True(model.SceneHasOwnBackground);
        Assert.Equal("a.png", model.Background!.Image);
        Assert.Equal("a.png", model.CurrentScene!.Arrangement.Background!.Image);
        Assert.Contains("a.png", model.UsedBackgroundImages);
        // A new scene doesn't inherit the showing scene's own background.
        model.CreateScene("Other");
        Assert.False(model.SceneHasOwnBackground);
        Assert.Equal("#000000", model.Background!.Color);
        // Deleting a scene takes its background with it.
        model.Apply(model.Scenes[0]);
        model.DeleteCurrentScene();
        Assert.False(model.SceneHasOwnBackground);
        Assert.DoesNotContain("a.png", model.UsedBackgroundImages);
        // Changing the Stage's background with no scene showing drops a leftover scene background.
        model.SetDefaultBackground(null);
        Assert.Null(model.Background);
    }

    [Fact]
    public void RotatingWrapsAndRemovingWindowsForgetsThem()
    {
        var model = NewModel(new FakeStageHost("1"));
        var camera = model.AddItem(StageSourceKind.Camera, "cam", "Cam");
        model.Rotate(camera.Id, -1);
        Assert.Equal(3, model.Arrangement.Items[0].QuarterTurns);
        model.Rotate(camera.Id, 1);
        Assert.Null(model.Arrangement.Items[0].Turns);
        model.Remove(camera.Id);
        Assert.Empty(model.Arrangement.Items);
        Assert.Null(model.SelectedId);
    }

    [Fact]
    public void ChangingASourceKeepsItsPlace()
    {
        var model = NewModel(new FakeStageHost("1"));
        var window = model.AddItem(StageSourceKind.Window, "Edge", "Edge");
        Assert.Equal("Edge", model.ChangeSource(window.Id, "Notes", "Notes"));
        Assert.Equal("Notes", model.Arrangement.Items[0].Key);
        Assert.Equal(window.Id, model.Arrangement.Items[0].Id);
        Assert.Null(model.ChangeSource(Guid.NewGuid(), "x", "x"));
    }

    [Fact]
    public void CameraRenameAndResetReachEverySceneWithoutChangingTheLockedArrangement()
    {
        var model = NewModel(new FakeStageHost());
        var camera = model.AddItem(StageSourceKind.Camera, "CAM", "Brio");
        model.AddItem(StageSourceKind.Camera, "cam", "Brio");
        var window = model.AddItem(StageSourceKind.Window, "CAM", "Window");
        model.RenameItem(window.Id, "Notes");
        model.CreateScene("First");
        model.SetLocked(true);
        model.CreateScene("Second");
        model.CreateScene("Third");
        model.SetLocked(true);

        model.RenameItem(camera.Id, "  Desk camera  ");

        Assert.True(model.IsLocked);
        Assert.False(model.DiffersFromLockedScene);
        Assert.Equal("Desk camera", model.CameraNames["cam"]);
        foreach (var arrangement in model.Scenes.Select(scene => scene.Arrangement).Prepend(model.Arrangement))
        {
            Assert.Equal(["Desk camera", "Desk camera", "Notes"], arrangement.Items.Select(item => item.Name));
            Assert.Equal("Brio", arrangement.Items[0].Label);
        }

        model.RenameCamera("Cam", " \t ");
        Assert.Empty(model.CameraNames);
        Assert.False(model.DiffersFromLockedScene);
        foreach (var arrangement in model.Scenes.Select(scene => scene.Arrangement).Prepend(model.Arrangement))
            Assert.Equal([null, null, "Notes"], arrangement.Items.Select(item => item.Name));

        model.RenameCamera("Cam", "Desk");
        model.RenameCamera("CAM", null);
        Assert.Empty(model.CameraNames);
        Assert.Null(model.Arrangement.Items[0].Name);
    }

    [Fact]
    public void AddingAndChangingCameraSourcesUsesTheNewDevicesSavedName()
    {
        var model = new StageModel(new StageArrangement(), null, null, null,
            new Dictionary<string, string> { ["CAM1"] = "Desk", ["cam2"] = "Door" });
        var camera = model.AddItem(StageSourceKind.Camera, "cam1", "Brio");
        Assert.Equal("Desk", camera.Name);
        Assert.Equal("Brio", camera.Label);

        Assert.Equal("cam1", model.ChangeSource(camera.Id, "CAM2", "Brio 2"));
        Assert.Equal("Door", model.Arrangement.Items[0].Name);
        Assert.Equal("Brio 2", model.Arrangement.Items[0].Label);

        model.ChangeSource(camera.Id, "cam3", "Brio 3");
        Assert.Null(model.Arrangement.Items[0].Name);
        Assert.Equal("Brio 3", model.Arrangement.Items[0].DisplayName);
    }

    [Fact]
    public void LegacyCameraNamesMigrateInOrderAndOnlyFillUnnamedItems()
    {
        var camera = StageItem.Create(StageSourceKind.Camera, "CAM", "Brio");
        var other = StageItem.Create(StageSourceKind.Camera, "other", "Brio");
        var saved = StageItem.Create(StageSourceKind.Camera, "saved", "Brio");
        var window = StageItem.Create(StageSourceKind.Window, "window", "Notes") with { Name = "My notes" };
        var arrangement = new StageArrangement { Items = [camera with { Name = " From the Stage " }, other, saved, window] };
        var first = new SavedStageLayout(Guid.NewGuid(), "First", new StageArrangement
        {
            Items = [camera with { Key = "cam", Name = "Old scene name" }, other with { Name = "From the first scene" }, saved, window]
        }, Locked: true);
        var second = new SavedStageLayout(Guid.NewGuid(), "Second", new StageArrangement
        {
            Items = [camera, other with { Name = "From the second scene" }, saved with { Name = "Old saved name" }]
        });
        var model = new StageModel(arrangement, [first, second], first.Id, null,
            new Dictionary<string, string> { ["SAVED"] = "Already saved" });
        int saves = 0;
        model.StateChanged += () => saves++;
        model.Attach(new FakeStageHost());

        Assert.Equal(1, saves);
        Assert.Equal("From the Stage", model.CameraNames["cam"]);
        Assert.Equal("From the first scene", model.CameraNames["OTHER"]);
        Assert.False(model.CameraNames.ContainsKey("window"));
        Assert.Equal([" From the Stage ", "From the first scene", "Already saved", "My notes"], model.Arrangement.Items.Select(item => item.Name));
        Assert.Equal(["Old scene name", "From the first scene", "Already saved", "My notes"], model.Scenes[0].Arrangement.Items.Select(item => item.Name));
        Assert.Equal(["From the Stage", "From the second scene", "Old saved name"], model.Scenes[1].Arrangement.Items.Select(item => item.Name));
        Assert.False(model.DiffersFromLockedScene);
    }

    [Fact]
    public void StateChangesAreAnnounced()
    {
        var model = NewModel(new FakeStageHost("1"));
        int saved = 0, changed = 0, frames = 0;
        model.StateChanged += () => saved++;
        model.Changed += () => changed++;
        model.FramesChanged += () => frames++;
        var item = model.AddItem(StageSourceKind.Camera, "cam", "Cam");
        Assert.Equal((1, 1, 0), (saved, changed, frames));
        model.BeginFreeArrangement(1600, 900);
        model.SetPicture(item.Id, new StageRect(10, 10, 100, 100), 1600, 900);
        // Dragging only moves things; letting go saves.
        Assert.Equal(1, frames);
        Assert.Equal(2, saved);
        model.CommitChange();
        Assert.Equal(3, saved);
    }
}
