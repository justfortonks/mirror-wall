namespace MirrorWall.Core;

public sealed class BetaNotes
{
    public IReadOnlyList<string> Items { get; }

    public string Text => string.Join("\n", Items);

    private BetaNotes(List<string> items) => Items = items.AsReadOnly();

    public bool ShouldShow(bool isBeta, string? lastShown)
    {
        // Remember the list so a beta that reuses old notes doesn't show them as new.
        return isBeta && Items.Count > 0 && !string.Equals(Text, lastShown, StringComparison.Ordinal);
    }

    public static BetaNotes Parse(string markdown)
    {
        var items = new List<string>();
        List<string>? bullet = null;

        void FinishBullet()
        {
            if (bullet is { Count: > 0 }) items.Add(string.Join(" ", bullet));
        }

        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (string line in lines)
        {
            string content = line.TrimStart();
            if (content.StartsWith("- ", StringComparison.Ordinal))
            {
                FinishBullet();
                bullet = new List<string>();
                content = content[2..];
            }
            else if (content.Length == 0)
            {
                FinishBullet();
                bullet = null;
            }
            string text = content.Replace("**", "").Trim();
            if (text.Length > 0) bullet?.Add(text);
        }
        FinishBullet();
        return new BetaNotes(items);
    }
}
