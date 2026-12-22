namespace MirrorWall.Core;

/// <summary>Caps the pictures a recorder holds, including the one being written. Even very
/// large pictures get three places, so a short burst doesn't starve the encoder.</summary>
public sealed class RecordingBacklog
{
    private const int MaxPictures = 30;
    private const long MaxBytes = 160L * 1024 * 1024;
    private const int MinPictures = 3;
    private readonly object gate = new();
    private int pictures;
    private long bytes;
    private long dropped;

    /// <summary>Kept pictures, including the one being written.</summary>
    public int Count
    {
        get { lock (gate) return pictures; }
    }

    public bool TryKeep(long pictureBytes)
    {
        lock (gate)
        {
            if (pictures >= MaxPictures || (pictures >= MinPictures && pictureBytes > MaxBytes - bytes))
            {
                dropped++;
                return false;
            }
            pictures++;
            bytes += pictureBytes;
            return true;
        }
    }

    public void Release(long pictureBytes)
    {
        lock (gate)
        {
            pictures--;
            bytes -= pictureBytes;
        }
    }

    public long TakeDropped()
    {
        lock (gate)
        {
            long count = dropped;
            dropped = 0;
            return count;
        }
    }
}
