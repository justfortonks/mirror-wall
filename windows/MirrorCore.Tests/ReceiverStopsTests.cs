using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class ReceiverStopsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReusedSlotWaitsForBothProcessAndSocketButOtherSlotsCanStart(bool processFirst)
    {
        var stops = new ReceiverStops();
        var process = new TaskCompletionSource();
        var socket = new TaskCompletionSource();
        stops.Track(1, process.Task);
        stops.Track(1, socket.Task);
        var replacement = stops.WhenReady(1);
        Assert.True(stops.WhenReady(2).IsCompleted);
        (processFirst ? process : socket).SetResult();
        Assert.False(replacement.IsCompleted);
        (processFirst ? socket : process).SetResult();
        await replacement.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(stops.WhenReady(1).IsCompleted);
    }

    [Fact]
    public async Task FaultedStopBlocksLaunchButDoesNotThrowAtQuit()
    {
        var stops = new ReceiverStops();
        stops.Track(1, Task.FromException(new IOException("stop failed")));
        stops.Track(1, Task.CompletedTask); // UDP shutdown cannot hide a failed process stop.
        await Assert.ThrowsAsync<IOException>(() => stops.WhenReady(1));
        stops.WaitForAll();
    }

    [Fact]
    public async Task TimeoutBoundsQuitAndLaunchWithoutReleasingTheSlot()
    {
        var stops = new ReceiverStops { WaitLimit = TimeSpan.Zero };
        var process = new TaskCompletionSource();
        stops.Track(1, process.Task);
        try
        {
            await Task.Run(stops.WaitForAll).WaitAsync(TimeSpan.FromSeconds(2));
            await Assert.ThrowsAsync<TimeoutException>(() => stops.WhenReady(1));
        }
        finally
        {
            process.SetResult();
        }
        await stops.WhenReady(1);
    }

    [Fact]
    public async Task QuitIncludesEarlierStopsAcrossSlots()
    {
        var stops = new ReceiverStops();
        var first = new TaskCompletionSource();
        var second = new TaskCompletionSource();
        stops.Track(1, first.Task);
        stops.Track(2, second.Task);
        var quit = Task.Run(stops.WaitForAll);
        second.SetResult();
        Assert.False(quit.IsCompleted);
        first.SetResult();
        await quit.WaitAsync(TimeSpan.FromSeconds(2));
    }
}
