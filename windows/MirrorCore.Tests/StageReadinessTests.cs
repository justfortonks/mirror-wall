using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class StageReadinessTests
{
    [Fact]
    public void NextSceneUsesSceneOrderWithoutWrapping()
    {
        var first = Scene("First");
        var second = Scene("Second");
        var third = Scene("Third");
        SavedStageLayout[] scenes = [first, second, third];

        Assert.Equal(first, StageReadiness.NextScene(scenes, null));
        Assert.Equal(first, StageReadiness.NextScene(scenes, Guid.NewGuid()));
        Assert.Equal(second, StageReadiness.NextScene(scenes, first.Id));
        Assert.Equal(first, StageReadiness.NextScene([third, first, second], third.Id));
        Assert.Null(StageReadiness.NextScene(scenes, third.Id));
        Assert.Null(StageReadiness.NextScene([], null));
    }

    [Fact]
    public void ReadinessUsesLiveArrangementForCurrentSceneAndIgnoresHiddenItems()
    {
        var phone = StageItem.Create(StageSourceKind.Phone, "1", "Slot 1") with { Name = "Demo phone" };
        var hidden = StageItem.Create(StageSourceKind.Window, "mail", "Mail") with { Hidden = true };
        var scene = Scene("Saved", phone) with { Locked = true };
        var live = new StageArrangement { Items = [hidden] };

        var here = StageReadiness.Summarize(scene, scene.Id, live, _ => throw new InvalidOperationException("Hidden item checked"));
        Assert.Equal(StageReadinessKind.Empty, here.Kind);
        Assert.Empty(here.Issues);
        var saved = StageReadiness.Summarize(scene, null, live, item =>
        {
            Assert.Equal(phone, item);
            return StageReadiness.PhoneReason(true, false);
        });
        Assert.Equal(StageReadinessKind.Waiting, saved.Kind);
        Assert.Equal(new StageReadinessIssue("Demo phone", "No phone"), Assert.Single(saved.Issues));
    }

    [Fact]
    public void ReadinessReportsIssuesInSourceOrderAndReadyWhenTheyClear()
    {
        var scene = Scene("Demo",
            StageItem.Create(StageSourceKind.Window, "window", "Window"),
            StageItem.Create(StageSourceKind.Phone, "1", "Phone"),
            StageItem.Create(StageSourceKind.Camera, "camera", "Camera"));
        StageReadiness Summary(bool ready) => StageReadiness.Summarize(scene, null, new StageArrangement(), item => item.Kind switch
        {
            StageSourceKind.Window => StageReadiness.WindowReason(true, ready ? StageWindowReadiness.Drawn : StageWindowReadiness.Minimized),
            StageSourceKind.Phone => StageReadiness.PhoneReason(true, true),
            _ => StageReadiness.CameraReason(true, ready, false),
        });

        var waiting = Summary(false);
        Assert.Equal(StageReadinessKind.Waiting, waiting.Kind);
        Assert.Equal([new("Window", "Minimized"), new("Camera", "No access")], waiting.Issues);
        Assert.Equal(StageReadinessKind.Ready, Summary(true).Kind);
    }

    [Theory]
    [InlineData(false, false, "Slot removed")]
    [InlineData(true, false, "No phone")]
    [InlineData(true, true, null)]
    public void PhoneReasons(bool exists, bool picture, string? reason) =>
        Assert.Equal(reason, StageReadiness.PhoneReason(exists, picture));

    [Theory]
    [InlineData(true, StageWindowReadiness.NotChosen, "Not chosen")]
    [InlineData(true, StageWindowReadiness.NotOpen, "Not open")]
    [InlineData(true, StageWindowReadiness.Minimized, "Minimized")]
    [InlineData(true, StageWindowReadiness.Drawn, null)]
    [InlineData(false, StageWindowReadiness.Drawn, "No access")]
    public void WindowReasons(bool access, StageWindowReadiness status, string? reason) =>
        Assert.Equal(reason, StageReadiness.WindowReason(access, status));

    [Theory]
    [InlineData(false, true, false, "Not plugged in")]
    [InlineData(true, false, false, "No access")]
    [InlineData(true, true, true, "Not plugged in")]
    [InlineData(true, true, false, null)]
    public void CameraReasons(bool connected, bool access, bool failed, string? reason) =>
        Assert.Equal(reason, StageReadiness.CameraReason(connected, access, failed));

    [Fact]
    public void RememberedWindowLookupUsesBestMatchWithoutReusingAWindow()
    {
        var memory = new Dictionary<string, RememberedWindow>
        {
            ["short"] = new() { Program = "Notes", Titles = ["Demo"] },
            ["exact"] = new() { Program = "notes", Titles = ["Demo Notes"] },
        };
        var matching = new WindowCandidate("1", "Notes", "Demo Notes");
        var unrelated = new WindowCandidate("2", "Notes", "Groceries");

        Assert.Equal(("exact", matching), Assert.Single(WindowMatcher.Matches(["short", "exact"], memory, [matching, unrelated])));
    }

    [Fact]
    public void StandbyLeavesEditingAndArrangementInPlace()
    {
        var model = new StageModel(new StageArrangement(), null, null, null, standbyPicture: "standby.png");
        var item = model.AddItem(StageSourceKind.Window, "notes", "Notes");
        var first = model.CreateScene("First");
        model.Select(item.Id);
        var arrangement = model.Arrangement;
        int saved = 0;
        int changed = 0;
        model.StateChanged += () => saved++;
        model.Changed += () => changed++;

        model.SetStandby(true);
        model.SetStandby(true);
        model.ToggleEditing();
        Assert.True(model.IsOnStandby);
        Assert.True(model.IsEditing);
        Assert.Equal(first.Id, model.CurrentSceneId);
        Assert.Equal(item.Id, model.SelectedId);
        Assert.Same(arrangement, model.Arrangement);
        Assert.Contains("standby.png", model.UsedBackgroundImages);
        Assert.Equal(1, saved);
        Assert.Equal(1, changed);

        model.SetStandby(false);
        Assert.Same(arrangement, model.Arrangement);
        Assert.True(model.IsEditing);
        Assert.Equal(item.Id, model.SelectedId);
    }

    [Fact]
    public void SwitchingScenesKeepsStandbyOn()
    {
        var first = Scene("First");
        var second = Scene("Second");
        var model = new StageModel(first.Arrangement, [first, second], first.Id, null, isOnStandby: true);
        Assert.Equal(second, model.NextScene);
        model.Apply(second);
        Assert.Equal(second.Id, model.CurrentSceneId);
        Assert.True(model.IsOnStandby);
        Assert.Null(model.NextScene);
    }

    private static SavedStageLayout Scene(string name, params StageItem[] items) =>
        new(Guid.NewGuid(), name, new StageArrangement { Items = items });
}
