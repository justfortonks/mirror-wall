using System.Text;
using Setup = MirrorWall.Core.StreamDeckSetup;

namespace MirrorWall.Core.Tests;

public class StreamDeckSetupTests
{
    [Fact]
    public void VersionsCompareNumericallyAndPadMissingParts()
    {
        Assert.Equal(Parse("7"), Parse("7.0.0.0"));
        Assert.Equal(Parse("7.1"), Parse("07.01.0"));
        Assert.True(Parse("7.10").CompareTo(Parse("7.9")) > 0);
        Assert.True(Parse("7.1.0.1").CompareTo(Parse("7.1")) > 0);
        Assert.True(Parse("7.1.1").CompareTo(Parse("7.1.0.10")) > 0);
        Assert.True(Parse("7.100000000000000000000").CompareTo(Parse("7.99999999999999999999")) > 0);
        foreach (string text in new[] { "", "v7.1", "7.1 beta", "7.1 ", "7..1", "7.", ".7", "1.2.3.4.5", "7.-1", "+7", "７" })
            Assert.Null(Setup.Version.Parse(text));
    }

    [Fact]
    public void ManifestRequiresAValidVersionString()
    {
        Assert.Equal(Parse("0.100"), Setup.ManifestVersion("""{"Version":"0.100.0.0","Name":"Mirror Wall"}"""u8.ToArray()));
        foreach (string json in new[] { "{", "[]", "null", "{}", """{"version":"7.1"}""", """{"Version":7.1}""", """{"Version":"bad"}""" })
            Assert.Null(Setup.ManifestVersion(Encoding.UTF8.GetBytes(json)));
    }

    [Fact]
    public void AppChecksTakePriorityOverPluginChecks()
    {
        var old = Parse("6.9");
        var plugin = Parse("1.2");
        Assert.Equal(new Setup.Decision(Setup.Result.AppMissing), Setup.Decide(Setup.App.NotInstalled, plugin, plugin));
        Assert.Equal(new Setup.Decision(Setup.Result.AppTooOld, old), Setup.Decide(Setup.App.Installed(old), null, plugin));
        Assert.Equal(Setup.Result.Ready, Setup.Decide(Setup.App.Installed(null), plugin, plugin).Result);
        Assert.Equal(new Setup.Decision(Setup.Result.AppTooOld, Parse("7.0.9")),
            Setup.Decide(Setup.App.Installed(Parse("7.0.9")), plugin, null));
    }

    [Fact]
    public void PluginDecisions()
    {
        var app = Setup.App.Installed(Parse("7.1"));
        var bundled = Parse("1.10");
        Assert.Equal(Setup.Result.InstallPlugin, Setup.Decide(app, null, bundled).Result);
        Assert.Equal(Setup.Result.InstallPlugin, Setup.Decide(app, null, null).Result);
        Assert.Equal(Setup.Result.UpdatePlugin, Setup.Decide(app, Parse("1.9"), bundled).Result);
        Assert.Equal(Setup.Result.Ready, Setup.Decide(app, Parse("1.10.0"), bundled).Result);
        Assert.Equal(Setup.Result.Ready, Setup.Decide(app, Parse("1.11"), bundled).Result);
        Assert.Equal(Setup.Result.Ready, Setup.Decide(app, Parse("1.9"), null).Result);
    }

    [Fact]
    public void OnlyAnOlderPluginWithDifferentOrMissingContentNeedsAnUpdate()
    {
        var app = Setup.App.Installed(Parse("7.1"));
        var bundled = Parse("2");
        Assert.Equal(Setup.Result.Ready, Setup.Decide(app, Parse("1"), bundled, "same", "same").Result);
        Assert.Equal(Setup.Result.UpdatePlugin, Setup.Decide(app, Parse("1"), bundled, "old", "new").Result);
        Assert.Equal(Setup.Result.UpdatePlugin, Setup.Decide(app, Parse("1"), bundled, bundledContent: "new").Result);
        Assert.Equal(Setup.Result.UpdatePlugin, Setup.Decide(app, Parse("1"), bundled, installedContent: "old").Result);
        foreach (var installed in new[] { bundled, Parse("3") })
            Assert.Equal(Setup.Result.Ready, Setup.Decide(app, installed, bundled, "other", "new").Result);
    }

    [Fact]
    public void LaunchUpdateOnlyOffersAnEligiblePluginThatWasNotDeclined()
    {
        var app = Setup.App.Installed(Parse("7.1"));
        var older = Parse("1");
        var bundled = Parse("2");
        string? Offer(Setup.App foundApp, Setup.Version? installed, Setup.Version? bundle, bool enabled = true,
            string? installedContent = null, string? content = "new", string? declined = null) =>
            Setup.LaunchUpdateId(enabled, Setup.Decide(foundApp, installed, bundle, installedContent, content),
                bundle, content, declined);

        Assert.Equal("new", Offer(app, older, bundled));
        Assert.Null(Offer(app, older, bundled, enabled: false));
        Assert.Null(Offer(Setup.App.NotInstalled, older, bundled));
        Assert.Null(Offer(Setup.App.Installed(Parse("7.0")), older, bundled));
        Assert.Null(Offer(app, null, bundled));
        Assert.Null(Offer(app, older, null));
        Assert.Null(Offer(app, bundled, bundled));
        Assert.Null(Offer(app, Parse("3"), bundled));
        Assert.Null(Offer(app, older, bundled, installedContent: "new"));
        Assert.Null(Offer(app, older, bundled, declined: "new"));
        Assert.Null(Offer(app, older, Parse("3"), declined: "new"));
        Assert.Equal("later", Offer(app, older, bundled, content: "later", declined: "new"));
        string? fallback = Offer(app, older, bundled, content: null);
        Assert.NotNull(fallback);
        Assert.Null(Offer(app, older, bundled, content: null, declined: fallback));
        Assert.NotNull(Offer(app, older, Parse("3"), content: null, declined: fallback));
    }

    [Fact]
    public void LaunchUpdateWaitKeepsSupportOnAndReportsItsOwnTimeout()
    {
        var wait = new Setup.InstallWait();
        wait.Begin(Parse("2"), Seconds(10), updating: true);
        Assert.Equal(Setup.WaitStatus.Waiting, wait.Status);
        Assert.False(wait.EnablesSupportOnSuccess);
        Assert.Equal("Waiting for the Stream Deck app to update the plugin…", wait.StatusText);
        Assert.False(wait.Poll(Parse("1"), Seconds(129)));
        Assert.False(wait.Poll(Parse("1"), Seconds(130)));
        Assert.Equal(Setup.WaitStatus.TimedOut, wait.Status);
        Assert.False(wait.EnablesSupportOnSuccess);
        Assert.Equal("The plugin wasn't updated. Turn this off and on to try again.", wait.StatusText);
        wait.Begin(Parse("2"), Seconds(140), updating: true);
        Assert.False(wait.EnablesSupportOnSuccess);
        Assert.True(wait.Poll(Parse("2"), Seconds(141)));
        Assert.Null(wait.StatusText);
        wait.Begin(Parse("2"), Seconds(150), updating: true);
        wait.Cancel();
        Assert.False(wait.Poll(Parse("2"), Seconds(151)));
        Assert.Null(wait.StatusText);
        wait.Begin(Parse("2"), Seconds(152));
        Assert.True(wait.EnablesSupportOnSuccess);
    }

    [Fact]
    public void WaitCompletesOnceForTheRequiredVersionOrNewer()
    {
        var wait = new Setup.InstallWait();
        wait.Begin(Parse("1.10"), Seconds(10));
        wait.Begin(Parse("1.8"), Seconds(11));
        Assert.False(wait.Poll(null, Seconds(12)));
        Assert.False(wait.Poll(Parse("1.9"), Seconds(13)));
        Assert.Equal(Setup.WaitStatus.Waiting, wait.Status);
        Assert.True(wait.Poll(Parse("1.10.0"), Seconds(14)));
        Assert.Equal(Setup.WaitStatus.Idle, wait.Status);
        Assert.False(wait.Poll(Parse("1.11"), Seconds(15)));
    }

    [Fact]
    public void WaitCanBeCancelledOrRetriedAfterTimeout()
    {
        var wait = new Setup.InstallWait();
        wait.Begin(Parse("1.10"), Seconds(10));
        wait.Cancel();
        Assert.False(wait.Poll(Parse("1.11"), Seconds(11)));
        Assert.Equal(Setup.WaitStatus.Idle, wait.Status);
        wait.Begin(Parse("1.10"), Seconds(20));
        Assert.False(wait.Poll(null, Seconds(139)));
        Assert.Equal(Setup.WaitStatus.Waiting, wait.Status);
        Assert.False(wait.Poll(Parse("1.9"), Seconds(140)));
        Assert.Equal(Setup.WaitStatus.TimedOut, wait.Status);
        wait.Begin(Parse("1.10"), Seconds(141));
        Assert.True(wait.Poll(Parse("1.11"), Seconds(142)));
        Assert.Equal(Setup.WaitStatus.Idle, wait.Status);
        // One that arrived while the PC slept past the deadline still counts.
        wait.Begin(Parse("1.10"), Seconds(200));
        Assert.True(wait.Poll(Parse("1.10"), Seconds(900)));
    }

    private static Setup.Version Parse(string text) => Setup.Version.Parse(text)!.Value;
    private static TimeSpan Seconds(int seconds) => TimeSpan.FromSeconds(seconds);
}
