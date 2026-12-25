using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class RecordingPartsTests
{
    [Fact]
    public void FirstRequestAfterVideoDoesNotSplitTheMovie()
    {
        var parts = new RecordingParts();
        var earlyVideo = new RecordingSource("Slot", "", 1);
        var identified = new RecordingSource("Demo", "a", 1);
        Assert.Equal(1, parts.BeginFile(earlyVideo));
        Assert.False(parts.NeedsNewFile(identified));
    }

    [Fact]
    public void FastHandoffStartsANewFileEvenWithTheSamePhoneName()
    {
        var parts = new RecordingParts();
        var first = new RecordingSource("HC50", "a", 1);
        var replacement = new RecordingSource("HC50", "b", 2);
        Assert.Equal(1, parts.BeginFile(first));
        Assert.False(parts.NeedsNewFile(first));
        Assert.True(parts.NeedsNewFile(replacement));
        Assert.Equal(1, parts.BeginFile(replacement));
    }

    [Fact]
    public void ReconnectingTheSamePhoneSplitsTheMovieAndKeepsItsNumbering()
    {
        var parts = new RecordingParts();
        var first = new RecordingSource("Demo", "a", 1);
        var next = new RecordingSource("Demo", "a", 2);
        Assert.Equal(1, parts.BeginFile(first));
        Assert.True(parts.NeedsNewFile(next));
        Assert.Equal(2, parts.BeginFile(next));
        Assert.False(parts.NeedsNewFile(next));
    }
}
