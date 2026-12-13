namespace MirrorWall.Core;

// Finding a window again after Mirror Wall (or the program the window belongs to) has been closed
// and opened. A window's handle doesn't survive that, so what's kept is which program it belonged
// to and what its title said, and the new window that fits best is taken. The Mac app's
// WindowMatcher.swift, with the same rules.

/// <summary>What Mirror Wall remembers about a window on the Stage, to find it again at the next launch.</summary>
public sealed record RememberedWindow
{
    /// <summary>What <see cref="Program"/> is for a whole screen, which is remembered by its name.</summary>
    public const string ScreenProgram = "<screen>";

    /// <summary>The most titles kept for one window.</summary>
    public const int MostTitles = 4;

    /// <summary>The program the window belongs to: on Windows its file name ("chrome.exe"), on the Mac
    /// its bundle ID ("com.apple.ScreenSharing"). Compared without regard to case.</summary>
    public string Program { get; init; } = "";

    /// <summary>The program's name as people know it ("Google Chrome"), for saying what's being looked for.</summary>
    public string? ProgramName { get; init; }

    /// <summary>What the window's title has said, newest first. A browser window's changes with its tab.</summary>
    public IReadOnlyList<string> Titles { get; init; } = [];

    /// <summary>The same, with the window's title now at the front (when it isn't already).</summary>
    public RememberedWindow WithTitle(string title)
    {
        string trimmed = title.Trim();
        if (trimmed.Length == 0 || (Titles.Count > 0 && Titles[0] == trimmed)) return this;
        var titles = new List<string> { trimmed };
        titles.AddRange(Titles.Where(old => old != trimmed));
        if (titles.Count > MostTitles) titles.RemoveRange(MostTitles, titles.Count - MostTitles);
        return this with { Titles = titles };
    }

    public bool Equals(RememberedWindow? other) =>
        other != null && Program == other.Program && ProgramName == other.ProgramName && Titles.SequenceEqual(other.Titles);

    public override int GetHashCode() => HashCode.Combine(Program, ProgramName, Titles.Count);
}

/// <summary>A window that's open now, to be matched against what was remembered.</summary>
/// <param name="Id">Whatever the caller uses to tell it from the others (a window handle, say).</param>
public sealed record WindowCandidate(string Id, string Program, string Title);

/// <summary>A remembered title match, ranked by how recently the title was seen.</summary>
public sealed record WindowMatch(WindowCandidate Candidate, int Score);

public static class WindowMatcher
{
    /// <summary>An unmatched or ambiguous window stays off Stage until the person chooses it.</summary>
    public static WindowCandidate? Find(RememberedWindow memory, IEnumerable<WindowCandidate> candidates) =>
        Match(memory, candidates)?.Candidate;

    public static WindowMatch? Match(RememberedWindow memory, IEnumerable<WindowCandidate> candidates)
    {
        WindowMatch? best = null;
        bool tied = false;
        foreach (var candidate in candidates)
        {
            if (!string.Equals(candidate.Program, memory.Program, StringComparison.OrdinalIgnoreCase)) continue;
            int rank = Score(memory, candidate.Title);
            if (rank == 0) continue;
            if (best == null || rank > best.Score)
            {
                best = new WindowMatch(candidate, rank);
                tied = false;
            }
            else if (rank == best.Score) tied = true;
        }
        return tied ? null : best;
    }

    /// <summary>How well a window's title says it's the remembered window, 0 to 100: the best of the
    /// remembered titles, the newest slightly ahead.</summary>
    public static int Score(RememberedWindow memory, string title)
    {
        int best = 0;
        for (int index = 0; index < memory.Titles.Count; index++)
        {
            best = Math.Max(best, TitleScore(memory.Titles[index], title) - index);
        }
        return best;
    }

    /// <summary>Ignore cosmetic changes only. Shared words can belong to a different document.</summary>
    public static int TitleScore(string remembered, string current)
    {
        if (string.Equals(remembered.Trim(), current.Trim(), StringComparison.OrdinalIgnoreCase)) return remembered.Trim().Length == 0 ? 0 : 100;
        string a = Normalize(remembered), b = Normalize(current);
        return a.Length > 0 && a == b ? 95 : 0;
    }

    /// <summary>Lower case, without a leading count in brackets, unsaved marks or doubled spaces.</summary>
    public static string Normalize(string title)
    {
        string text = title.Trim().ToLowerInvariant();
        if (text.StartsWith('('))
        {
            int close = text.IndexOf(')');
            if (close is > 1 and <= 6 && text[1..close].All(char.IsAsciiDigit)) text = text[(close + 1)..].TrimStart();
        }
        text = text.Trim('*', '•', '●', ' ');
        var builder = new System.Text.StringBuilder();
        bool space = false;
        foreach (char letter in text)
        {
            if (char.IsWhiteSpace(letter))
            {
                space = true;
                continue;
            }
            if (space && builder.Length > 0) builder.Append(' ');
            space = false;
            builder.Append(letter);
        }
        return builder.ToString();
    }
}
