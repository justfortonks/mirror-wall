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

/// <summary>The window that fits, and how well (0 to 100; 0 for the program's only window taken without
/// its title fitting).</summary>
public sealed record WindowMatch(WindowCandidate Candidate, int Score);

public static class WindowMatcher
{
    /// <summary>The least a title's score can be for its window to be taken.</summary>
    public const int MinimumScore = 30;

    /// <summary>The picked window must be an exact or cosmetic title match from the remembered
    /// program before it can take over a saved scene's missing window.</summary>
    public static bool IsStrongMatch(RememberedWindow memory, WindowCandidate candidate) =>
        string.Equals(candidate.Program, memory.Program, StringComparison.OrdinalIgnoreCase) && Score(memory, candidate.Title) >= 95;

    /// <summary>A shared key is safe to reuse only when the pick is the sole strong match still open.</summary>
    public static bool IsOnlyStrongMatch(RememberedWindow memory, WindowCandidate picked, IEnumerable<WindowCandidate> candidates)
    {
        if (!IsStrongMatch(memory, picked)) return false;
        var matches = candidates.Where(candidate => IsStrongMatch(memory, candidate)).Take(2).ToList();
        return matches.Count == 1 && matches[0].Id == picked.Id;
    }

    /// <summary>
    /// The open window that's most likely the remembered one, or null if none is.
    /// </summary>
    /// <param name="allowOnlyWindow">Take the program's one open window even when its title says something
    /// quite different (a browser window whose tab changed). The caller says no when more than one
    /// remembered window is looking for the same program.</param>
    public static WindowCandidate? Find(RememberedWindow memory, IEnumerable<WindowCandidate> candidates, bool allowOnlyWindow) =>
        Match(memory, candidates, allowOnlyWindow)?.Candidate;

    /// <summary>Gives each open window to the remembered window it fits best.</summary>
    public static IEnumerable<(string Key, WindowCandidate Candidate)> Matches(IEnumerable<string> keys,
        IReadOnlyDictionary<string, RememberedWindow> memory, IEnumerable<WindowCandidate> candidates)
    {
        var pending = keys.Distinct().ToList();
        var free = candidates.ToList();
        while (pending.Count > 0 && free.Count > 0)
        {
            string? bestKey = null;
            WindowMatch? best = null;
            foreach (string key in pending)
            {
                if (!memory.TryGetValue(key, out var remembered)) continue;
                // A leftover window may be unrelated when we remember several from the same program.
                bool onlyOne = memory.Values.Count(other => string.Equals(other.Program, remembered.Program, StringComparison.OrdinalIgnoreCase)) == 1;
                var match = Match(remembered, free, onlyOne);
                if (match == null || (best != null && match.Score <= best.Score)) continue;
                best = match;
                bestKey = key;
            }
            if (best == null || bestKey == null) yield break;
            yield return (bestKey, best.Candidate);
            pending.Remove(bestKey);
            free.RemoveAll(candidate => candidate.Id == best.Candidate.Id);
        }
    }

    /// <summary>The same, with how well it fits, so several remembered windows looking at once can give
    /// each open window to the one it fits best.</summary>
    public static WindowMatch? Match(RememberedWindow memory, IEnumerable<WindowCandidate> candidates, bool allowOnlyWindow)
    {
        var same = candidates.Where(candidate => string.Equals(candidate.Program, memory.Program, StringComparison.OrdinalIgnoreCase)).ToList();
        WindowCandidate? best = null;
        int bestScore = 0;
        foreach (var candidate in same)
        {
            int score = Score(memory, candidate.Title);
            // The first of equals wins: callers list windows front to back.
            if (score > bestScore)
            {
                best = candidate;
                bestScore = score;
            }
        }
        if (best != null && bestScore >= MinimumScore) return new WindowMatch(best, bestScore);
        return allowOnlyWindow && same.Count == 1 ? new WindowMatch(same[0], 0) : null;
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

    /// <summary>How alike two titles are, 0 to 100. The same title is 100. The same but for case, a
    /// count of unread things before it ("(3) Inbox") or an unsaved mark is 95. One inside the other is
    /// 70. Otherwise it's the share of words they have, ignoring what both have (a browser's name at
    /// the end, say), so two pages in one browser aren't alike for being in it.</summary>
    public static int TitleScore(string remembered, string current)
    {
        if (string.Equals(remembered.Trim(), current.Trim(), StringComparison.OrdinalIgnoreCase)) return remembered.Trim().Length == 0 ? 0 : 100;
        string a = Normalize(remembered), b = Normalize(current);
        if (a.Length == 0 || b.Length == 0) return 0;
        if (a == b) return 95;
        if (Math.Min(a.Length, b.Length) >= 4 && (a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal))) return 70;

        var first = Segments(a);
        var second = Segments(b);
        int shared = 0;
        while (first.Count > 1 && second.Count > 1 && first[^1] == second[^1])
        {
            first.RemoveAt(first.Count - 1);
            second.RemoveAt(second.Count - 1);
            shared++;
        }
        while (first.Count > 1 && second.Count > 1 && first[0] == second[0])
        {
            first.RemoveAt(0);
            second.RemoveAt(0);
            shared++;
        }
        var wordsA = Words(first);
        var wordsB = Words(second);
        if (wordsA.Count == 0 || wordsB.Count == 0) return 0;
        double alike = (double)wordsA.Intersect(wordsB).Count() / wordsA.Union(wordsB).Count();
        return (int)(80 * alike) + Math.Min(shared, 3) * 5;
    }

    private static readonly string[] Separators = [" - ", " – ", " — ", " | ", " · ", " • "];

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

    private static List<string> Segments(string normalized)
    {
        string text = normalized;
        foreach (string separator in Separators) text = text.Replace(separator, "\u0001", StringComparison.Ordinal);
        return text.Split('\u0001').Select(part => part.Trim()).Where(part => part.Length > 0).ToList();
    }

    /// <summary>The words (letters and digits together), leaving out numbers on their own.</summary>
    private static HashSet<string> Words(IEnumerable<string> segments)
    {
        var words = new HashSet<string>();
        var current = new System.Text.StringBuilder();
        void Finish()
        {
            if (current.Length > 0 && !current.ToString().All(char.IsAsciiDigit)) words.Add(current.ToString());
            current.Clear();
        }
        foreach (string segment in segments)
        {
            foreach (char letter in segment)
            {
                if (char.IsLetterOrDigit(letter)) current.Append(letter);
                else Finish();
            }
            Finish();
        }
        return words;
    }
}
