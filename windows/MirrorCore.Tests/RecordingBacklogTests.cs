using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class RecordingBacklogTests
{
    private const long MiB = 1024 * 1024;

    [Fact]
    public void CountTracksKeptPicturesUntilReleased()
    {
        var backlog = new RecordingBacklog();
        Assert.Equal(0, backlog.Count);
        for (int i = 0; i < 3; i++) Assert.True(backlog.TryKeep(60 * MiB));
        Assert.False(backlog.TryKeep(MiB));
        Assert.Equal(3, backlog.Count);

        backlog.Release(60 * MiB);
        backlog.Release(60 * MiB);
        Assert.Equal(1, backlog.Count);
        backlog.Release(60 * MiB);
        Assert.Equal(0, backlog.Count);
    }

    [Fact]
    public void HoldsOnlyThirtySmallPictures()
    {
        var backlog = new RecordingBacklog();
        for (int i = 0; i < 30; i++) Assert.True(backlog.TryKeep(MiB));
        Assert.False(backlog.TryKeep(MiB));
        backlog.Release(MiB);
        Assert.True(backlog.TryKeep(MiB));
        Assert.False(backlog.TryKeep(MiB));
        Assert.Equal(2, backlog.TakeDropped());
        Assert.Equal(0, backlog.TakeDropped());
    }

    [Fact]
    public void ChecksTheIncomingPicturesBytesAndGetsThemBackOnRelease()
    {
        var backlog = new RecordingBacklog();
        for (int i = 0; i < 3; i++) Assert.True(backlog.TryKeep(40 * MiB));
        Assert.False(backlog.TryKeep(40 * MiB + 1));
        Assert.True(backlog.TryKeep(40 * MiB));
        Assert.False(backlog.TryKeep(1));
        backlog.Release(40 * MiB);
        Assert.True(backlog.TryKeep(40 * MiB));
    }

    [Fact]
    public void EvenPicturesOverTheByteLimitGetThreePlaces()
    {
        var backlog = new RecordingBacklog();
        for (int i = 0; i < 3; i++) Assert.True(backlog.TryKeep(170 * MiB));
        Assert.False(backlog.TryKeep(1));
        backlog.Release(170 * MiB);
        Assert.True(backlog.TryKeep(170 * MiB));
        Assert.False(backlog.TryKeep(1));
    }

    [Fact]
    public void ConcurrentPicturesShareTheSameBudgetAndDropCount()
    {
        var backlog = new RecordingBacklog();
        int kept = 0;
        Parallel.For(0, 100, _ =>
        {
            if (backlog.TryKeep(20 * MiB)) Interlocked.Increment(ref kept);
        });
        Assert.Equal(8, kept);
        Assert.Equal(92, backlog.TakeDropped());
    }
}
