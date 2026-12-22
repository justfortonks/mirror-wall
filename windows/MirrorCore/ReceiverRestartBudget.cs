namespace MirrorWall.Core;

/// <summary>Allows up to five unexpected receiver restarts in a rolling two-minute window.
/// Call only for unexpected exits, with times from a steady clock.</summary>
public sealed class ReceiverRestartBudget
{
    private readonly List<double> restarts = new();

    public bool AllowRestart(double now, double receiverUptime)
    {
        if (receiverUptime <= 5) return false;
        restarts.RemoveAll(time => now - time >= 120);
        if (restarts.Count >= 5) return false;
        restarts.Add(now);
        return true;
    }

    public void Reset() => restarts.Clear();
}
