namespace MirrorWall.Core;

public sealed class SettingChangeGate
{
    private bool handling;
    private List<(nint Window, nuint WParam)>? held;

    public bool TryEnter(nint window, nuint wParam)
    {
        if (!handling)
        {
            handling = true;
            return true;
        }

        held ??= [];
        var message = (window, wParam);
        if (!held.Contains(message)) held.Add(message);
        return false;
    }

    public IReadOnlyList<(nint Window, nuint WParam)> Finish()
    {
        var messages = held;
        held = null;
        handling = false;
        return messages is null ? [] : messages;
    }
}
