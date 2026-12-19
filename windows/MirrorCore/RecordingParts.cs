namespace MirrorWall.Core;

/// <summary>The connection a picture came from. Capture this before queueing the picture.</summary>
public sealed record RecordingSource(string Name, string DeviceId, int Session);

/// <summary>A connection gets its own movie. Only the same phone continues a numbered series.</summary>
public sealed class RecordingParts
{
    private RecordingSource? previous;
    private int part;

    public bool NeedsNewFile(RecordingSource source) => previous?.Session != source.Session;

    public int BeginFile(RecordingSource source)
    {
        if (previous != null && previous.Name == source.Name && previous.DeviceId == source.DeviceId
            && (source.DeviceId.Length != 0 || previous.Session == source.Session))
            part++;
        else
            part = 1;
        previous = source;
        return part;
    }
}
