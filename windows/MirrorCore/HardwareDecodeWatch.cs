namespace MirrorWall.Core;

/// <summary>
/// Judges a GPU video decoder by its results, so the app can give up on it and decode on the CPU
/// instead. A GPU decoder can fail in ways a CPU one doesn't (a driver that can't do this stream, a
/// graphics device that was reset), and it usually fails by the same thing happening every frame.
///
/// Fed one result per frame that went in. Pictures come out one per frame (iPhones send no B-frames,
/// and the decoder runs in low-delay mode), so a run of frames with nothing coming out, or a run of
/// frames the decoder refused, means it isn't working.
/// </summary>
public sealed class HardwareDecodeWatch
{
    /// <summary>Frames in a row that may produce no picture at all: a second of video at 30 a second.</summary>
    public const int SilentFramesAllowed = 30;
    /// <summary>Frames in a row the decoder may refuse. Fewer than the silent ones: an outright error is a stronger sign.</summary>
    public const int FailedFramesAllowed = 8;

    private int silent;
    private int failed;

    /// <summary>Records what one frame did: whether a picture came out, and whether the decoder reported an error.</summary>
    public void Record(bool pictureCame, bool decoderFailed)
    {
        if (pictureCame)
        {
            silent = 0;
            failed = 0;
            return;
        }
        silent++;
        if (decoderFailed) failed++;
    }

    /// <summary>Why the GPU decoder should be given up on, or null while it's doing its job.</summary>
    public string? Verdict =>
        failed >= FailedFramesAllowed ? $"{failed} frames in a row failed to decode"
        : silent >= SilentFramesAllowed ? $"{silent} frames in a row gave no picture"
        : null;

    /// <summary>Starts again, e.g. after a new keyframe is the first thing to expect.</summary>
    public void Reset()
    {
        silent = 0;
        failed = 0;
    }
}

/// <summary>One frame kept by <see cref="FrameReplay"/>: its bytes (Annex B) and RTP timestamp.</summary>
public readonly record struct ReplayFrame(byte[] Data, uint Timestamp);

/// <summary>
/// Keeps the frames since the last keyframe, so that when the GPU decoder is given up on, a CPU
/// decoder can be caught up on them and the picture carries straight on instead of waiting for
/// the next keyframe (an iPhone may not send one for a long time).
///
/// Only a stretch that starts at a keyframe and has every frame since can be replayed. A stretch too
/// long to keep (the limits below) is let go, and nothing is kept until the next keyframe.
/// </summary>
public sealed class FrameReplay
{
    private readonly List<ReplayFrame> frames = new();
    private long bytes;
    private bool complete;

    public FrameReplay(int maxFrames = 150, long maxBytes = 12L * 1024 * 1024)
    {
        MaxFrames = maxFrames;
        MaxBytes = maxBytes;
    }

    public int MaxFrames { get; }
    public long MaxBytes { get; }

    /// <summary>Whether the frames held start at a keyframe and miss none since: they can be replayed.</summary>
    public bool CanReplay => complete && frames.Count > 0;

    /// <summary>The frames to replay, oldest first (only meaningful when <see cref="CanReplay"/>).</summary>
    public IReadOnlyList<ReplayFrame> Frames => frames;

    /// <summary>Adds the next frame. A keyframe starts the stretch over.</summary>
    public void Add(byte[] data, uint timestamp, bool isKeyframe)
    {
        if (isKeyframe)
        {
            frames.Clear();
            bytes = 0;
            complete = true;
        }
        else if (!complete)
        {
            return; // no keyframe to start from yet, or the stretch got too long
        }
        if (frames.Count >= MaxFrames || bytes + data.Length > MaxBytes)
        {
            Clear();
            return;
        }
        frames.Add(new ReplayFrame(data, timestamp));
        bytes += data.Length;
    }

    /// <summary>Lets everything go.</summary>
    public void Clear()
    {
        frames.Clear();
        bytes = 0;
        complete = false;
    }
}
