using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class LatestReleaseTests
{
    private const string Answer = """
    {
      "tag_name": "v0.109",
      "body": "## What's new\n\n### October 14, 2026: Android app\n\n- Each release now includes\n  Mirror Wall Cast.\n- Second.\n\n## Install\n\n### Mac\n\nDownload it.",
      "assets": [
        {"name": "MirrorWall.dmg", "browser_download_url": "https://github.com/justfortonks/mirror-wall/releases/download/v0.109/MirrorWall.dmg"},
        {"name": "MirrorWall-Setup.exe", "browser_download_url": "https://github.com/justfortonks/mirror-wall/releases/download/v0.109/MirrorWall-Setup.exe", "digest": "sha256:54C0D135C9C255E9F89CABD93333785DF9B2B91DB772B3B0CE2996E0C8714754"}
      ]
    }
    """;

    [Fact]
    public void ReadsGitHubsAnswer()
    {
        var release = LatestRelease.Parse(Answer, "MirrorWall-Setup.exe");
        Assert.NotNull(release);
        Assert.Equal(109, release.Build);
        Assert.Equal("0.109", release.Version);
        Assert.EndsWith("/MirrorWall-Setup.exe", release.DownloadUrl?.AbsoluteUri);
        Assert.Equal("October 14, 2026: Android app\n\n• Each release now includes Mirror Wall Cast.\n• Second.", release.Notes);
        Assert.Null(LatestRelease.Parse(Answer, "Other.zip")?.DownloadUrl);
        Assert.Equal("54c0d135c9c255e9f89cabd93333785df9b2b91db772b3b0ce2996e0c8714754", release.Sha256);
        // The Mac download in the same answer has no digest.
        Assert.Null(LatestRelease.Parse(Answer, "MirrorWall.dmg")?.Sha256);
    }

    [Fact]
    public void ReadsDigests()
    {
        Assert.Equal(new string('a', 64), LatestRelease.Sha256FromDigest("sha256:" + new string('A', 64)));
        Assert.Null(LatestRelease.Sha256FromDigest("sha1:" + new string('a', 40)));
        Assert.Null(LatestRelease.Sha256FromDigest("sha256:abc"));
        Assert.Null(LatestRelease.Sha256FromDigest("sha256:" + new string('z', 64)));
        Assert.Null(LatestRelease.Sha256FromDigest(""));
    }

    [Fact]
    public void Tags()
    {
        Assert.Equal(new BuildNumber(109), BuildNumber.FromTag("v0.109"));
        Assert.Equal(new BuildNumber(7), BuildNumber.FromTag("0.7"));
        Assert.Equal(new BuildNumber(112, 7), BuildNumber.FromTag("v0.112-beta.7"));
        Assert.Equal(new BuildNumber(112, 7), BuildNumber.FromTag("0.112-beta.7"));
        Assert.Equal("0.112 beta 7", BuildNumber.FromTag("v0.112-beta.7")?.Version);
        Assert.Null(BuildNumber.FromTag("v1.2.3"));
        Assert.Null(BuildNumber.FromTag("v0.112-rc.1"));
        Assert.Null(BuildNumber.FromTag("nightly"));
        Assert.Null(BuildNumber.FromTag(""));
        Assert.Null(LatestRelease.Parse("{}", "MirrorWall-Setup.exe"));
        Assert.Null(LatestRelease.Parse("not json", "MirrorWall-Setup.exe"));
    }

    [Fact]
    public void BetasSortBeforeTheirRelease()
    {
        Assert.True(new BuildNumber(112, 7) < new BuildNumber(112));
        Assert.True(new BuildNumber(112, 7) < new BuildNumber(112, 8));
        Assert.True(new BuildNumber(111) < new BuildNumber(112, 1));
        Assert.True(new BuildNumber(112) >= new BuildNumber(112));
    }

    [Fact]
    public void TheBetaChannelListsEveryTestBuildNewestBuiltFirst()
    {
        static string Release(string tag, string name = "", bool draft = false, string asset = "MirrorWall-Setup.exe") =>
            $$"""{"tag_name": "{{tag}}", "name": "{{name}}", "draft": {{(draft ? "true" : "false")}}, "body": "", "published_at": "2026-10-16T12:56:54Z", "assets": [{"name": "{{asset}}", "browser_download_url": "https://example.com/{{tag}}/{{asset}}"}]}""";
        string list = "[" + string.Join(",", Release("v0.123-beta.48", name: "Mirror Wall 0.123 beta 48: Rename a slot's OBS feed"),
            Release("v0.111"), Release("v0.113-beta.9", draft: true), Release("v0.125-beta.45"),
            Release("v0.112-beta.8", asset: "MirrorWall.dmg"), Release("v0.110")) + "]";
        var choices = LatestRelease.Choices(list, "MirrorWall-Setup.exe");
        Assert.Equal(new[] { new BuildNumber(123, 48), new BuildNumber(125, 45), new BuildNumber(111) }, choices.Select(choice => choice.Number));
        Assert.Equal("Rename a slot's OBS feed", choices[0].Title);
        Assert.Equal("https://example.com/v0.123-beta.48/MirrorWall-Setup.exe", choices[0].DownloadUrl?.AbsoluteUri);
        Assert.Equal(new DateTimeOffset(2026, 10, 16, 12, 56, 54, TimeSpan.Zero), choices[0].Published);
        Assert.Equal("", choices[1].Title);
        Assert.Empty(LatestRelease.Choices("{}", "MirrorWall-Setup.exe"));
        Assert.Empty(LatestRelease.Choices("not json", "MirrorWall-Setup.exe"));
    }

    [Fact]
    public void Titles()
    {
        Assert.Equal("Fix: names", LatestRelease.TitleIn("Mirror Wall 0.123 beta 48: Fix: names"));
        Assert.Equal("", LatestRelease.TitleIn("Mirror Wall 0.125 beta 45"));
        Assert.Equal("", LatestRelease.TitleIn("Something: else"));
    }
}
