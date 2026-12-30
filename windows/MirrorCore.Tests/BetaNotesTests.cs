namespace MirrorWall.Core.Tests;

public class BetaNotesTests
{
    [Fact]
    public void WrappedBulletsIgnoreIntroAndStopAtBlankLines()
    {
        const string markdown = """
            # Beta notes
            Publisher instructions.

            - Try this,
              then check the result.
            - Try that.

            Ignore this paragraph.
            - Try one more thing.
            """;
        Assert.Equal(new[] { "Try this, then check the result.", "Try that.", "Try one more thing." },
            BetaNotes.Parse(markdown).Items);
    }

    [Fact]
    public void CRLFAndBoldMarkers()
    {
        const string markdown = "Intro\r\n- Open **Presenter View**\r\n  and check **NEXT**.\r\n\r\nIgnore this.\r\n- **Done**.\r\n";
        var notes = BetaNotes.Parse(markdown);
        Assert.Equal(new[] { "Open Presenter View and check NEXT.", "Done." }, notes.Items);
        Assert.Equal("Open Presenter View and check NEXT.\nDone.", notes.Text);
    }

    [Fact]
    public void NoBulletsAndEmptyBullets()
    {
        Assert.Empty(BetaNotes.Parse("# Beta notes\nJust instructions.").Items);
        Assert.Empty(BetaNotes.Parse("- \n\n- **\n").Items);
    }

    [Fact]
    public void ShouldShowOnlyNewListsOnBeta()
    {
        var notes = BetaNotes.Parse("- Try this.\n- Try that.");
        Assert.False(notes.ShouldShow(isBeta: false, lastShown: null));
        Assert.False(BetaNotes.Parse("").ShouldShow(isBeta: true, lastShown: null));
        Assert.False(notes.ShouldShow(isBeta: true, lastShown: "Try this.\nTry that."));
        Assert.True(notes.ShouldShow(isBeta: true, lastShown: null));
        Assert.True(notes.ShouldShow(isBeta: true, lastShown: "Try this.\nTry something else."));
    }
}
