using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class LiteSavesTests
{
    private const LiteSaveKind Photo = LiteSaveKind.Screenshot;
    private const LiteSaveKind Movie = LiteSaveKind.Recording;

    [Fact]
    public void AskSeparatelyOnceAndRememberOnlyUntilQuit()
    {
        var folders = new LiteFolders();
        Assert.Null(folders.Get(Photo, _ => true, () => null));
        Assert.Equal("A", folders.Get(Photo, _ => true, () => "A"));
        Assert.Equal("B", folders.Get(Movie, _ => true, () => "B"));
        Assert.Equal("A", folders.Get(Photo, _ => true, () => throw new Exception()));
        Assert.Equal("B", folders.Get(Movie, _ => true, () => throw new Exception()));
        Assert.Null(new LiteFolders().Get(Movie, _ => true, () => null));
    }

    [Fact]
    public void LostFolderCancelAndReadOnlyReplacement()
    {
        var folders = new LiteFolders();
        Assert.Equal("A", folders.Get(Movie, _ => true, () => "A"));
        Assert.Null(folders.Get(Movie, _ => false, () => null));
        Assert.Equal("B", folders.Get(Movie, _ => true, () => "B"));
        Assert.Equal("C", folders.Get(Movie, path => path != "B", () => "C"));
        Assert.Throws<IOException>(() => folders.Get(Movie, _ => false, () => "D"));
        Assert.Null(folders.Get(Movie, _ => true, () => null));
    }

    [Theory]
    [InlineData(null, "iPhone")]
    [InlineData("  ... ", "iPhone")]
    [InlineData("  Pat’s 📱. ", "Pat’s 📱")]
    [InlineData("..\\../A:B*?\"<>|", "..-..-A-B------")]
    [InlineData("CON.txt", "_CON.txt")]
    [InlineData("lpt1", "_lpt1")]
    [InlineData("aux .png", "_aux .png")]
    [InlineData("a\r\nb\u202Ecod", "a--b-cod")]
    public void SafeOnWindowsEvenWhenTestedElsewhere(string? phone, string expected)
    {
        Assert.Equal(expected, LiteFiles.Safe(phone));
    }

    [Fact]
    public void LongNamesDoNotSplitSurrogatePairs()
    {
        string start = new('x', 99);
        Assert.Equal(start, LiteFiles.Safe(start + "📱"));
        Assert.Equal("a-b", LiteFiles.Safe("a\U000E0001b")); // supplementary format character
        Assert.Equal("a\uFFFDb", LiteFiles.Safe("a\uD800b"));
    }

    [Fact]
    public void SameNameAndSecondNeverOverwrite()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var time = new DateTime(2026, 12, 15, 11, 2, 3);
            using var first = LiteFiles.Create(folder.FullName, null, time, Movie);
            using var second = LiteFiles.Create(folder.FullName, "iPhone", time, Movie);
            using var photo = LiteFiles.Create(folder.FullName, "iPhone", time, Photo);
            Assert.Equal("iPhone 2026-12-15 11.02.03.mp4", Path.GetFileName(first.Name));
            Assert.Equal("iPhone 2026-12-15 11.02.03 2.mp4", Path.GetFileName(second.Name));
            Assert.Equal("iPhone 2026-12-15 11.02.03.png", Path.GetFileName(photo.Name));
        }
        finally { folder.Delete(recursive: true); }
    }
}
