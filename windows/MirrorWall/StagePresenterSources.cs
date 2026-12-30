using System.Diagnostics;
using Windows.Devices.Enumeration;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>Looks at the sources other scenes would use, without taking them into use.</summary>
internal sealed class StagePresenterSources(
    IReadOnlyDictionary<Guid, string[]> scenes,
    IReadOnlyDictionary<string, (IntPtr Handle, bool IsScreen)> attached,
    IReadOnlyDictionary<string, RememberedWindow> memory,
    IReadOnlyList<CameraDevice> cameras)
{
    internal sealed record Snapshot(
        Dictionary<(Guid Scene, string Key), StageWindowReadiness> Windows, HashSet<string> CamerasDenied)
    {
        public bool SameAs(Snapshot other) => CamerasDenied.SetEquals(other.CamerasDenied) &&
            Windows.Count == other.Windows.Count &&
            Windows.All(pair => other.Windows.TryGetValue(pair.Key, out var status) && status == pair.Value);
    }

    public Snapshot Read()
    {
        var keys = scenes.Values.SelectMany(list => list).ToHashSet();
        var direct = attached.Where(pair => keys.Contains(pair.Key))
            .Select(pair => (pair.Key, Status: WindowCatalog.Readiness(pair.Value.Handle, pair.Value.IsScreen)))
            .Where(pair => pair.Status != StageWindowReadiness.NotOpen)
            .ToDictionary(pair => pair.Key, pair => pair.Status);
        var taken = attached.Values.ToHashSet();
        var free = keys.Any(key => !direct.ContainsKey(key) && memory.ContainsKey(key))
            ? WindowCatalog.Windows().Concat(WindowCatalog.Screens())
                .Where(window => !taken.Contains((window.Handle, window.IsScreen))).ToList()
            : [];
        var candidates = free.Select(window => window.ToCandidate()).ToList();
        var drawn = free.ToDictionary(window => window.ToCandidate().Id, window => !window.IsMinimized);
        var windows = new Dictionary<(Guid Scene, string Key), StageWindowReadiness>();
        foreach (var (scene, sceneKeys) in scenes)
        {
            foreach (string key in sceneKeys)
            {
                windows[(scene, key)] = direct.GetValueOrDefault(key,
                    memory.ContainsKey(key) || attached.ContainsKey(key) ? StageWindowReadiness.NotOpen : StageWindowReadiness.NotChosen);
            }
            var pending = sceneKeys.Where(key => !direct.ContainsKey(key) && memory.ContainsKey(key));
            foreach (var (key, candidate) in WindowMatcher.Matches(pending, memory, candidates))
                windows[(scene, key)] = drawn[candidate.Id] ? StageWindowReadiness.Drawn : StageWindowReadiness.Minimized;
        }
        var denied = cameras.Where(camera => CameraAccessDenied(camera.Id)).Select(camera => camera.Id).ToHashSet();
        return new(windows, denied);
    }

    private static bool CameraAccessDenied(string id)
    {
        try
        {
            return DeviceAccessInformation.CreateFromId(id).CurrentStatus is
                DeviceAccessStatus.DeniedByUser or DeviceAccessStatus.DeniedBySystem;
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Stage camera access: {error.Message}");
            return false;
        }
    }
}
