namespace MirrorWall.Core;

public enum StageWindowReadiness { NotChosen, NotOpen, Minimized, Drawn }

public enum StageReadinessKind { Empty, Ready, Waiting }

public sealed record StageReadinessIssue(string Name, string Reason);

/// <summary>What the Presenter View needs to know to say whether a scene is ready to show.</summary>
public sealed record StageReadiness(StageReadinessKind Kind, IReadOnlyList<StageReadinessIssue> Issues)
{
    public static SavedStageLayout? NextScene(IReadOnlyList<SavedStageLayout> scenes, Guid? currentId)
    {
        for (int index = 0; index < scenes.Count; index++)
        {
            if (scenes[index].Id == currentId) return index + 1 < scenes.Count ? scenes[index + 1] : null;
        }
        return scenes.FirstOrDefault();
    }

    public static StageReadiness Summarize(SavedStageLayout scene, Guid? currentId, StageArrangement current,
        Func<StageItem, string?> reason)
    {
        var items = (scene.Id == currentId ? current : scene.Arrangement).Items.Where(item => !item.IsHidden).ToList();
        if (items.Count == 0) return new(StageReadinessKind.Empty, []);
        var issues = new List<StageReadinessIssue>();
        foreach (var item in items)
        {
            if (reason(item) is { } text) issues.Add(new(item.DisplayName, text));
        }
        return new(issues.Count == 0 ? StageReadinessKind.Ready : StageReadinessKind.Waiting, issues);
    }

    public static string? PhoneReason(bool slotExists, bool hasPicture) =>
        !slotExists ? "Slot removed" : hasPicture ? null : "No phone";

    public static string? WindowReason(bool hasAccess, StageWindowReadiness window) => !hasAccess ? "No access" : window switch
    {
        StageWindowReadiness.NotChosen => "Not chosen",
        StageWindowReadiness.NotOpen => "Not open",
        StageWindowReadiness.Minimized => "Minimized",
        _ => null,
    };

    public static string? CameraReason(bool isConnected, bool hasAccess, bool hasFailed)
    {
        if (!isConnected) return "Not plugged in";
        if (!hasAccess) return "No access";
        return hasFailed ? "Not plugged in" : null;
    }
}
