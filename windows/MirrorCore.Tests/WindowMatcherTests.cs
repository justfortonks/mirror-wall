using System.Text.Json;
using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class WindowMatcherTests
{
    private static RememberedWindow Remember(string program, params string[] titles) =>
        new() { Program = program, ProgramName = program, Titles = titles };

    private static WindowCandidate Open(string id, string program, string title) => new(id, program, title);

    [Fact]
    public void SharedKeyRequiresThePickedWindowToBeTheOnlyStrongMatch()
    {
        var memory = Remember("app.exe", "Inbox");
        var picked = Open("1", "APP.EXE", "(3) Inbox");
        var otherProgram = Open("2", "other.exe", "Inbox");
        var partial = Open("3", "app.exe", "My Inbox");
        var duplicate = Open("4", "app.exe", "(3) Inbox");

        Assert.True(WindowMatcher.IsOnlyStrongMatch(memory, picked, [picked, otherProgram, partial]));
        Assert.False(WindowMatcher.IsOnlyStrongMatch(memory, picked, [picked, duplicate]));
        Assert.False(WindowMatcher.IsOnlyStrongMatch(memory, picked, [duplicate]));
        Assert.False(WindowMatcher.IsOnlyStrongMatch(memory, picked, []));
        Assert.False(WindowMatcher.IsOnlyStrongMatch(memory, partial, [partial]));
        Assert.False(WindowMatcher.IsOnlyStrongMatch(memory, otherProgram, [otherProgram]));
    }

    [Fact]
    public void TheSameTitleIsTheBestMatch()
    {
        var memory = Remember("chrome.exe", "Inbox - me@example.com - Gmail - Google Chrome");
        var found = WindowMatcher.Find(memory, [
            Open("1", "chrome.exe", "Docs - Google Chrome"),
            Open("2", "chrome.exe", "Inbox - me@example.com - Gmail - Google Chrome"),
        ], allowOnlyWindow: false);
        Assert.Equal("2", found?.Id);
    }

    [Fact]
    public void OtherProgramsNeverMatch()
    {
        var memory = Remember("notepad.exe", "notes.txt - Notepad");
        Assert.Null(WindowMatcher.Find(memory, [Open("1", "code.exe", "notes.txt - Notepad")], allowOnlyWindow: true));
    }

    [Fact]
    public void ProgramsAreComparedWithoutCase()
    {
        var memory = Remember("Chrome.exe", "Maps");
        Assert.Equal("1", WindowMatcher.Find(memory, [Open("1", "chrome.EXE", "Maps")], allowOnlyWindow: false)?.Id);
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
        Assert.True(WindowMatcher.TitleScore("Gmail - Microsoft Edge", "Docs - Microsoft Edge") < WindowMatcher.MinimumScore);
        Assert.True(WindowMatcher.TitleScore("Chat | John | Microsoft Teams", "Chat | Jane | Microsoft Teams") < WindowMatcher.MinimumScore);
    }

    [Fact]
    public void AnEditedTitleStillMatchesByItsWords()
    {
        int score = WindowMatcher.TitleScore("Quarterly Report - Google Docs - Google Chrome", "Quarterly Report (Draft) - Google Docs - Google Chrome");
        Assert.True(score >= WindowMatcher.MinimumScore, $"score {score}");
        Assert.True(WindowMatcher.TitleScore("Q4 Report - Google Docs - Google Chrome", "Quarterly Report - Google Docs - Google Chrome") >= WindowMatcher.MinimumScore);
    }

    [Fact]
    public void OneTitleInsideAnotherIsALikelyMatch()
    {
        Assert.Equal(70, WindowMatcher.TitleScore("Studio Mac", "Studio Mac — Screen Sharing"));
    }

    [Fact]
    public void ABrowserWindowWhoseTabChangedIsTakenWhenItsTheOnlyOne()
    {
        var memory = Remember("chrome.exe", "Gmail - Google Chrome");
        var only = new[] { Open("7", "chrome.exe", "Maps - Google Chrome") };
        Assert.Equal("7", WindowMatcher.Find(memory, only, allowOnlyWindow: true)?.Id);
        // Not when the caller says another window is looking for the same program too.
        Assert.Null(WindowMatcher.Find(memory, only, allowOnlyWindow: false));
        // And not when there's more than one to choose from and none fits.
        Assert.Null(WindowMatcher.Find(memory, [only[0], Open("8", "chrome.exe", "News - Google Chrome")], allowOnlyWindow: true));
    }

    [Fact]
    public void AnOlderTitleStillFindsTheWindow()
    {
        // The window has had two titles; the newer one is gone but the older is back.
        var memory = Remember("chrome.exe", "Maps - Google Chrome", "Gmail - Google Chrome");
        var found = WindowMatcher.Find(memory, [Open("1", "chrome.exe", "News - Google Chrome"), Open("2", "chrome.exe", "Gmail - Google Chrome")], allowOnlyWindow: false);
        Assert.Equal("2", found?.Id);
    }

    [Fact]
    public void ListedFirstWinsATie()
    {
        var memory = Remember("app.exe", "Same");
        var found = WindowMatcher.Find(memory, [Open("front", "app.exe", "Same"), Open("back", "app.exe", "Same")], allowOnlyWindow: false);
        Assert.Equal("front", found?.Id);
    }

    [Fact]
    public void ANoMatchIsNull()
    {
        Assert.Null(WindowMatcher.Find(Remember("app.exe", "One"), [], allowOnlyWindow: true));
        Assert.Null(WindowMatcher.Find(Remember("app.exe", ""), [Open("1", "app.exe", ""), Open("2", "app.exe", "x")], allowOnlyWindow: false));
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
