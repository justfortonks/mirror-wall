namespace MirrorWall.Core;

public enum LiteState { Waiting, Connecting, Live, Paused, Disconnected, Failed }

/// <summary>Times are seconds on the same steady clock as the decoded pictures.</summary>
public sealed class LiteConnection
{
    public LiteState State { get; private set; } = LiteState.Waiting;
    public string? Phone { get; private set; }
    public bool HasPicture { get; private set; }
    public bool Mirroring => streamStarted || HasPicture;
    public bool Waiting => State is LiteState.Waiting or LiteState.Disconnected;
    private bool streamStarted, casting, answeredPing;
    private double? lastHeard;
    private double? paused;
    private double started;
    private double? waitingSince;

    public void Start(double now, bool disconnected)
    {
        State = disconnected ? LiteState.Disconnected : LiteState.Waiting;
        Phone = null;
        HasPicture = streamStarted = casting = answeredPing = false;
        lastHeard = paused = null;
        waitingSince = started = now;
    }

    public void Fail()
    {
        HasPicture = streamStarted = casting = answeredPing = false;
        State = LiteState.Failed;
    }

    public bool CanRestart(double now) => now - started > 5;

    /// <summary>True if the phone left and needs a fresh receiver.</summary>
    public bool Apply(UxPlayEvent? message, double now)
    {
        switch (message)
        {
            case UxPlayEvent.ClientConnecting client:
                if (!Mirroring || Phone == null) Phone = client.Name;
                if (Waiting) State = LiteState.Connecting;
                waitingSince = null;
                break;
            case UxPlayEvent.StreamStarted when !Waiting:
                lastHeard = now;
                streamStarted = true;
                paused = null;
                State = HasPicture ? LiteState.Live : LiteState.Connecting;
                break;
            case UxPlayEvent.StreamPaused when !Waiting:
                paused = now;
                if (HasPicture) State = LiteState.Paused;
                break;
            case UxPlayEvent.Heartbeat:
                if (!Waiting) lastHeard = now;
                break;
            case UxPlayEvent.OpenConnections open when open.Count > 0:
                waitingSince = null;
                break;
            case UxPlayEvent.OpenConnections(0):
            case UxPlayEvent.LostConnection:
                if (!Waiting) return true;
                waitingSince = now;
                break;
        }
        return false;
    }

    public void CastConnected(string name, double now)
    {
        Start(now, false);
        Phone = name;
        casting = streamStarted = true;
        State = LiteState.Connecting;
    }

    // Android sends explicit resume messages, even after a long screen lock.
    public void CastPaused(bool off, double now)
    {
        paused = off ? now : null;
        State = off ? LiteState.Paused : HasPicture ? LiteState.Live : LiteState.Connecting;
        lastHeard = now;
    }

    public void CastHeartbeat(double now, bool pong = false)
    {
        answeredPing |= pong;
        lastHeard = now;
    }

    public void Picture(double now)
    {
        HasPicture = true;
        lastHeard = now;
        // A locked phone may send one or two last frames, as in Slot.
        if (!casting && paused is double at && now - at > 3) paused = null;
        State = paused == null ? LiteState.Live : LiteState.Paused;
    }

    public bool Silent(double now)
    {
        if (lastHeard == null || Waiting) return false;
        if (casting) return answeredPing && now - lastHeard.Value >= 10;
        if (now - lastHeard.Value > 10) return true;
        if (HasPicture && paused is double at && now - at > 75)
        {
            paused = null;
            State = LiteState.Live;
        }
        return false;
    }

    // Null means Windows wouldn't let us inspect its rules.
    public bool ShowHint(double now, bool? allowed) => Waiting && (allowed switch
    {
        false => now - started >= 8,
        null => waitingSince is double since && now - since >= 30,
        true => false,
    });
}
