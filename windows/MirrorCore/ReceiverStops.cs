namespace MirrorWall.Core;

/// <summary>Owned by the UI thread. Slot numbers determine the ports and can outlive the Slot
/// object. Both the receiver and its UDP reader finish independently of the UI thread.</summary>
public sealed class ReceiverStops
{
    private readonly Dictionary<int, Task> stops = new();
    internal TimeSpan WaitLimit { get; init; } = TimeSpan.FromSeconds(10);

    public void Track(int slot, Task stop)
    {
        var observedStop = ObserveStop(slot, stop);
        stops[slot] = stops.TryGetValue(slot, out var prior) && !prior.IsCompletedSuccessfully
            ? Task.WhenAll(prior, observedStop) : observedStop;
    }

    private static async Task ObserveStop(int slot, Task stop)
    {
        try
        {
            await stop.ConfigureAwait(false);
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceError($"Stopping receiver for slot {slot}: {error}");
        }
    }

    /// <summary>Time out the launch attempt without releasing ports still in use.</summary>
    public Task WhenReady(int slot) => stops.GetValueOrDefault(slot, Task.CompletedTask).WaitAsync(WaitLimit);

    /// <summary>Quit still needs to finish recordings even if a receiver fails to stop.</summary>
    public void WaitForAll()
    {
        try
        {
            if (!Task.WhenAll(stops.Values).Wait(WaitLimit))
                System.Diagnostics.Trace.TraceError("Timed out stopping receivers");
        }
        catch (AggregateException error)
        {
            System.Diagnostics.Trace.TraceError($"Stopping receivers: {error.Flatten()}");
        }
    }
}
