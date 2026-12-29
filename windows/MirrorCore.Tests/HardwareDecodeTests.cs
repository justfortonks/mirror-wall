using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class HardwareDecodeWatchTests
{
    [Fact]
    public void PicturesKeepItHappy()
    {
        var watch = new HardwareDecodeWatch();
        for (int i = 0; i < 1000; i++) watch.Record(pictureCame: true, decoderFailed: false);
        Assert.Null(watch.Verdict);
    }

    [Fact]
    public void ARunOfSilentFramesIsGivenUpOn()
    {
        var watch = new HardwareDecodeWatch();
        for (int i = 0; i < HardwareDecodeWatch.SilentFramesAllowed - 1; i++) watch.Record(false, false);
        Assert.Null(watch.Verdict);
        watch.Record(false, false);
        Assert.NotNull(watch.Verdict);
        Assert.Contains("no picture", watch.Verdict);
    }

    [Fact]
    public void ARunOfRefusedFramesIsGivenUpOnSooner()
    {
        var watch = new HardwareDecodeWatch();
        for (int i = 0; i < HardwareDecodeWatch.FailedFramesAllowed - 1; i++) watch.Record(false, true);
        Assert.Null(watch.Verdict);
        watch.Record(false, true);
        Assert.Contains("failed to decode", watch.Verdict);
    }

    [Fact]
    public void OnePictureClearsTheCount()
    {
        var watch = new HardwareDecodeWatch();
        for (int round = 0; round < 10; round++)
        {
            for (int i = 0; i < HardwareDecodeWatch.FailedFramesAllowed - 1; i++) watch.Record(false, true);
            watch.Record(true, false);
        }
        Assert.Null(watch.Verdict);
    }

    [Fact]
    public void AnOccasionalDamagedFrameAmongPicturesIsFine()
    {
        var watch = new HardwareDecodeWatch();
        for (int i = 0; i < 500; i++) watch.Record(pictureCame: i % 7 != 0, decoderFailed: i % 7 == 0);
        Assert.Null(watch.Verdict);
    }

    [Fact]
    public void ResetStartsAgain()
    {
        var watch = new HardwareDecodeWatch();
        for (int i = 0; i < 100; i++) watch.Record(false, true);
        Assert.NotNull(watch.Verdict);
        watch.Reset();
        Assert.Null(watch.Verdict);
    }
}

public class FrameReplayTests
{
    private static byte[] Bytes(int length, byte value = 1) => Enumerable.Repeat(value, length).ToArray();

    [Fact]
    public void NothingToReplayBeforeAKeyframe()
    {
        var replay = new FrameReplay();
        replay.Add(Bytes(10), 1, isKeyframe: false);
        Assert.False(replay.CanReplay);
        Assert.Empty(replay.Frames);
    }

    [Fact]
    public void ReplaysTheKeyframeAndEverythingAfterIt()
    {
        var replay = new FrameReplay();
        replay.Add(Bytes(100, 1), 10, true);
        replay.Add(Bytes(20, 2), 20, false);
        replay.Add(Bytes(30, 3), 30, false);
        Assert.True(replay.CanReplay);
        Assert.Equal(new uint[] { 10, 20, 30 }, replay.Frames.Select(frame => frame.Timestamp));
        Assert.Equal(100, replay.Frames[0].Data.Length);
    }

    [Fact]
    public void ANewKeyframeStartsOver()
    {
        var replay = new FrameReplay();
        replay.Add(Bytes(100), 10, true);
        replay.Add(Bytes(20), 20, false);
        replay.Add(Bytes(100), 30, true);
        replay.Add(Bytes(20), 40, false);
        Assert.Equal(new uint[] { 30, 40 }, replay.Frames.Select(frame => frame.Timestamp));
    }

    [Fact]
    public void TheDefaultReplayHolds300Frames()
    {
        var replay = new FrameReplay();
        byte[] data = Bytes(10);
        replay.Add(data, 0, true);
        for (uint i = 1; i < 300; i++) replay.Add(data, i, false);
        Assert.True(replay.CanReplay);
        Assert.Equal(300, replay.Frames.Count);

        replay.Add(data, 300, false);
        Assert.False(replay.CanReplay);
        Assert.Empty(replay.Frames);
    }

    [Fact]
    public void ATooLongStretchIsLetGoAndNothingIsKeptUntilTheNextKeyframe()
    {
        var replay = new FrameReplay(maxFrames: 5);
        replay.Add(Bytes(10), 0, true);
        for (uint i = 1; i <= 10; i++) replay.Add(Bytes(10), i, false);
        Assert.False(replay.CanReplay);
        Assert.Empty(replay.Frames);

        replay.Add(Bytes(10), 100, true);
        replay.Add(Bytes(10), 101, false);
        Assert.True(replay.CanReplay);
        Assert.Equal(2, replay.Frames.Count);
    }

    [Fact]
    public void ABigStretchIsLetGoToo()
    {
        var replay = new FrameReplay(maxFrames: 1000, maxBytes: 100);
        replay.Add(Bytes(60), 0, true);
        replay.Add(Bytes(60), 1, false);
        Assert.False(replay.CanReplay);
    }

    [Fact]
    public void ClearLetsEverythingGo()
    {
        var replay = new FrameReplay();
        replay.Add(Bytes(10), 0, true);
        replay.Clear();
        Assert.False(replay.CanReplay);
        replay.Add(Bytes(10), 1, false);
        Assert.False(replay.CanReplay);
    }
}
