namespace MirrorWall.Core;

/// <summary>Owned by the UI thread. Slot numbers determine the ports and can outlive the Slot
/// object. Both the receiver and its UDP reader finish independently of the UI thread.</summary>
public sealed class ReceiverStops
{
    private readonly Dictionary<int, Task> stops = new();

    public void Track(int slot, Task stop)
    {
        stops[slot] = stops.TryGetValue(slot, out var prior) && !prior.IsCompleted
            ? Task.WhenAll(prior, stop) : stop;
    }

    public Task WhenReady(int slot) => stops.GetValueOrDefault(slot, Task.CompletedTask);

    public void WaitForAll() => Task.WhenAll(stops.Values).GetAwaiter().GetResult();
}
