using System.Text.Json;
using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class WindowMatcherTests
{
    private static RememberedWindow Remember(string program, params string[] titles) =>
        new() { Program = program, ProgramName = program, Titles = titles };

    private static WindowCandidate Open(string id, string program, string title) => new(id, program, title);

    [Fact]
    public void TheSameTitleIsTheBestMatch()
    {
        var memory = Remember("chrome.exe", "Inbox - me@example.com - Gmail - Google Chrome");
        var found = WindowMatcher.Find(memory, [
            Open("1", "chrome.exe", "Docs - Google Chrome"),
            Open("2", "chrome.exe", "Inbox - me@example.com - Gmail - Google Chrome"),
        ]);
        Assert.Equal("2", found?.Id);
    }

    [Fact]
    public void OtherProgramsNeverMatch()
    {
        var memory = Remember("notepad.exe", "notes.txt - Notepad");
        Assert.Null(WindowMatcher.Find(memory, [Open("1", "code.exe", "notes.txt - Notepad")]));
    }

    [Fact]
    public void ProgramsAreComparedWithoutCase()
    {
        var memory = Remember("Chrome.exe", "Maps");
        Assert.Equal("1", WindowMatcher.Find(memory, [Open("1", "chrome.EXE", "Maps")])?.Id);
    }

    [Fact]
    public void CountsAndUnsavedMarksDontMakeADifferentWindow()
    {
        Assert.Equal(95, WindowMatcher.TitleScore("Inbox - Mail", "(3) Inbox - Mail"));
        Assert.Equal(95, WindowMatcher.TitleScore("report.docx - Word", "*report.docx - Word"));
        Assert.Equal(95, WindowMatcher.TitleScore("Inbox - Mail", "inbox  -  mail"));
        Assert.Equal(100, WindowMatcher.TitleScore("Inbox - Mail", "Inbox - Mail"));
    }

    [Fact]
    public void TwoPagesInOneBrowserAreNotAlikeForSharingItsName()
    {
        // "Microsoft Edge" at the end is the same in both; it isn't what makes them alike.
        Assert.True(WindowMatcher.TitleScore("Gmail - Microsoft Edge", "Docs - Microsoft Edge") == 0);
        Assert.True(WindowMatcher.TitleScore("Chat | John | Microsoft Teams", "Chat | Jane | Microsoft Teams") == 0);
    }

    [Fact]
    public void SimilarTitlesNeedAnExplicitChoice()
    {
        var memory = Remember("browser", "Quarterly Report");
        foreach (var title in new[] { "Quarterly Report (Draft)", "Quarterly Report — Private", "Quarterly Expense Report" })
            Assert.Null(WindowMatcher.Find(memory, [Open("1", "browser", title)]));
    }

    [Fact]
    public void LastUnmatchedBrowserWindowIsNotAutomaticallyShared()
    {
        var slides = Open("1", "browser", "Team presentation");
        var messages = Open("2", "browser", "Private messages");
        var dashboard = Remember("browser", "Live dashboard");
        Assert.Equal("1", WindowMatcher.Find(Remember("browser", slides.Title), [slides, messages])?.Id);
        // The first window is already in use. A retry sees just the unrelated one.
        Assert.Null(WindowMatcher.Find(dashboard, [messages]));
        var returned = Open("3", "browser", "Live dashboard");
        Assert.Equal("3", WindowMatcher.Find(dashboard, [messages, returned])?.Id);
    }

    [Fact]
    public void AnOlderTitleStillFindsTheWindow()
    {
        // The window has had two titles; the newer one is gone but the older is back.
        var memory = Remember("chrome.exe", "Maps - Google Chrome", "Gmail - Google Chrome");
        var found = WindowMatcher.Find(memory, [Open("1", "chrome.exe", "News - Google Chrome"), Open("2", "chrome.exe", "Gmail - Google Chrome")]);
        Assert.Equal("2", found?.Id);
    }

    [Fact]
    public void IdenticalTitlesNeedAnExplicitChoice()
    {
        var memory = Remember("app.exe", "Same");
        var found = WindowMatcher.Find(memory, [Open("front", "app.exe", "Same"), Open("back", "app.exe", "Same")]);
        Assert.Null(found);
    }

    [Fact]
    public void ANoMatchIsNull()
    {
        Assert.Null(WindowMatcher.Find(Remember("app.exe", "One"), []));
        Assert.Null(WindowMatcher.Find(Remember("app.exe", ""), [Open("1", "app.exe", ""), Open("2", "app.exe", "x")]));
    }

    [Fact]
    public void TheWindowsTitleGoesToTheFrontOfWhatsRemembered()
    {
        var memory = Remember("chrome.exe", "A", "B");
        Assert.Equal(["C", "A", "B"], memory.WithTitle("C").Titles);
        Assert.Equal(["B", "A"], memory.WithTitle("B").Titles);
        Assert.Same(memory, memory.WithTitle("A"));
        Assert.Same(memory, memory.WithTitle("   "));
        var many = Remember("x", "1", "2", "3", "4").WithTitle("5");
        Assert.Equal(["5", "1", "2", "3"], many.Titles);
    }

    [Fact]
    public void WhatsRememberedSurvivesBeingSaved()
    {
        var memory = new RememberedWindow { Program = "chrome.exe", ProgramName = "Google Chrome", Titles = ["Gmail", "Maps"] };
        var back = JsonSerializer.Deserialize<RememberedWindow>(JsonSerializer.Serialize(memory));
        Assert.Equal(memory, back);
        // Saved by an older version: nothing there is fine.
        var empty = JsonSerializer.Deserialize<RememberedWindow>("{}");
        Assert.NotNull(empty);
        Assert.Empty(empty.Titles);
    }
}
