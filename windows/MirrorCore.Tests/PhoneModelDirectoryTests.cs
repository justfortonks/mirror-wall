using System.Text;
using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

/// <summary>A stand-in for the network: counts the pages asked for and answers with whatever it's given.</summary>
internal sealed class FakeNetwork
{
    private readonly List<Uri> asked = new();
    public (byte[] Data, int Status) Reply = (Array.Empty<byte>(), 404);
    public Exception? Failure;
    /// <summary>How long an answer takes, for checking that two lookups share one question.</summary>
    public TimeSpan Delay;

    public IReadOnlyList<Uri> Asked { get { lock (asked) return asked.ToList(); } }

    public async Task<(byte[] Data, int Status)> Fetch(Uri url)
    {
        lock (asked) asked.Add(url);
        if (Delay > TimeSpan.Zero) await Task.Delay(Delay);
        if (Failure != null) throw Failure;
        return Reply;
    }
}

public class PhoneModelDirectoryTests : IDisposable
{
    /// <summary>AppleDB's page for the iPhone 17e, trimmed to the fields that matter.</summary>
    private static readonly byte[] Page17e = Encoding.UTF8.GetBytes(
        """{"name":"iPhone 17e","identifier":["iPhone18,5"],"soc":"A19","type":"iPhone","board":["V159AP"],"model":["A3575","A3634","A3635"],"released":"2026-03-11","key":"iPhone18,5","imageKey":"iPhone18,5"}""");

    private static byte[] Json(string text) => Encoding.UTF8.GetBytes(text);

    private readonly string folder = Path.Combine(Path.GetTempPath(), "mirror-wall-tests-" + Guid.NewGuid().ToString("N"));
    private string SavedFile => Path.Combine(folder, "phone-models.json");

    public void Dispose()
    {
        try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
    }

    private static PhoneModelDirectory Make(FakeNetwork network, string? file = null, Func<bool>? enabled = null) =>
        new(file, enabled, network.Fetch);

    // MARK: The built-in table

    [Fact]
    public void IPhone17eIsKnownWithoutAnyLookup()
    {
        Assert.Equal("iPhone 17e", PhoneModels.Name("iPhone18,5"));
        Assert.True(PhoneModels.IsKnown("iPhone18,5"));
        Assert.Equal(6.1, PhoneModels.ScreenDiagonal("iPhone18,5"));
        Assert.Equal(BezelStyle.Notch, BezelGeometry.StyleFor("iPhone18,5"));
    }

    // MARK: Codes and pages

    [Theory]
    [InlineData("iPhone18,5")]
    [InlineData("iPhone10,3")]
    [InlineData("iPad14,3")]
    [InlineData("iPod9,1")]
    [InlineData("iPhone100,12")]
    public void AppleModelCodesAreLookedUp(string code) => Assert.True(PhoneModelDirectory.IsModelCode(code));

    [Theory]
    [InlineData("")]
    [InlineData("iPhone")]
    [InlineData("iPhone18")]
    [InlineData("iPhone18,")]
    [InlineData("iPhone,5")]
    [InlineData("iPhone18,5,1")]
    [InlineData("iPhone18,5\n")]
    [InlineData("iPhone18,5/../x")]
    [InlineData(" iPhone18,5")]
    [InlineData("iPhone1234,5")]
    [InlineData("Pixel 8")]
    [InlineData("Zebra Technologies HC50")]
    [InlineData("iPhone18,٥")]
    public void OtherStringsAreNeverSentAnywhere(string code)
    {
        Assert.False(PhoneModelDirectory.IsModelCode(code));
        Assert.Null(PhoneModelDirectory.LookupUrl(code));
    }

    [Fact]
    public void LookupAddress()
    {
        Assert.Equal("https://api.appledb.dev/device/iPhone18,5.json", PhoneModelDirectory.LookupUrl("iPhone18,5")?.AbsoluteUri);
    }

    [Fact]
    public void ReadsTheNameFromAppleDbsPage()
    {
        Assert.Equal("iPhone 17e", PhoneModelDirectory.NameFromAppleDb(Page17e, "iPhone18,5"));
        // The identifier may be a single string.
        Assert.Equal("iPad Pro 11-inch (M5)",
            PhoneModelDirectory.NameFromAppleDb(Json("""{"name":"iPad Pro 11-inch (M5)","identifier":"iPad17,3"}"""), "iPad17,3"));
    }

    [Theory]
    [InlineData("""{"identifier":["iPhone18,5"]}""")]                                   // no name
    [InlineData("""{"name":"iPhone 17e"}""")]                                            // no identifier
    [InlineData("""{"name":"Battery Charger","identifier":["iPhone18,5"]}""")]          // not a phone's name
    [InlineData("""{"name":"  ","identifier":["iPhone18,5"]}""")]                       // empty
    [InlineData("""{"name":"iPhone 17e\nfree gift","identifier":["iPhone18,5"]}""")]    // a line break
    [InlineData("""{"name":"iPhone 17e","identifier":["iPhone18,3"]}""")]               // another device's page
    [InlineData("<html>")]                                                              // not JSON
    [InlineData("[]")]                                                                  // not an object
    public void RefusesPagesThatAreNotForThisModel(string page)
    {
        Assert.Null(PhoneModelDirectory.NameFromAppleDb(Json(page), "iPhone18,5"));
    }

    [Fact]
    public void RefusesAnOverlongName()
    {
        string page = $$"""{"name":"iPhone {{new string('x', 80)}}","identifier":["iPhone18,5"]}""";
        Assert.Null(PhoneModelDirectory.NameFromAppleDb(Json(page), "iPhone18,5"));
    }

    // MARK: Looking up and remembering

    [Fact]
    public async Task LooksUpANameAndRemembersItAcrossLaunches()
    {
        var network = new FakeNetwork { Reply = (Page17e, 200) };
        var directory = Make(network, SavedFile);

        Assert.Null(directory.NameFor("iPhone18,5"));
        Assert.Equal(new PhoneModelLookup.Found("iPhone 17e"), await directory.LookUpAsync("iPhone18,5"));
        Assert.Equal("iPhone 17e", directory.NameFor("iPhone18,5"));
        Assert.Equal(new[] { "https://api.appledb.dev/device/iPhone18,5.json" }, network.Asked.Select(url => url.AbsoluteUri));

        // Asking again doesn't ask the network again.
        Assert.Equal(new PhoneModelLookup.Found("iPhone 17e"), await directory.LookUpAsync("iPhone18,5"));
        Assert.Single(network.Asked);

        // A later launch reads it from the file, with no network at all.
        var offline = new FakeNetwork { Failure = new HttpRequestException("offline") };
        var later = Make(offline, SavedFile);
        Assert.Equal("iPhone 17e", later.NameFor("iPhone18,5"));
        Assert.Equal(new PhoneModelLookup.Found("iPhone 17e"), await later.LookUpAsync("iPhone18,5"));
        Assert.Empty(offline.Asked);
    }

    [Fact]
    public async Task TellsTheAppAboutANewName()
    {
        var network = new FakeNetwork { Reply = (Page17e, 200) };
        var directory = Make(network);
        int learned = 0;
        directory.Learned += () => Interlocked.Increment(ref learned);
        await directory.LookUpAsync("iPhone18,5");
        await directory.LookUpAsync("iPhone18,5");
        Assert.Equal(1, learned);
    }

    [Fact]
    public async Task AModelAppleDbDoesNotKnowIsLeftAloneForADay()
    {
        var network = new FakeNetwork(); // answers 404
        var directory = Make(network, SavedFile);
        var start = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

        Assert.Equal(new PhoneModelLookup.NotFound(), await directory.LookUpAsync("iPhone99,1", start));
        Assert.Equal(new PhoneModelLookup.Skipped(), await directory.LookUpAsync("iPhone99,1", start.AddHours(1)));
        Assert.Single(network.Asked);

        // The wait survives a relaunch, and ends after a day, when the page may exist.
        var relaunched = Make(network, SavedFile);
        Assert.Equal(new PhoneModelLookup.Skipped(), await relaunched.LookUpAsync("iPhone99,1", start.AddHours(1)));
        network.Reply = (Json("""{"name":"iPhone 99","identifier":["iPhone99,1"]}"""), 200);
        Assert.Equal(new PhoneModelLookup.Found("iPhone 99"),
            await relaunched.LookUpAsync("iPhone99,1", start + PhoneModelDirectory.RetryAfterMiss + TimeSpan.FromSeconds(1)));
        Assert.Equal(2, network.Asked.Count);
    }

    [Fact]
    public async Task AFailedLookupIsAskedAgainNextTime()
    {
        var network = new FakeNetwork { Failure = new HttpRequestException("offline") };
        var directory = Make(network);

        Assert.IsType<PhoneModelLookup.Failed>(await directory.LookUpAsync("iPhone18,5"));

        network.Failure = null;
        network.Reply = (Page17e, 200);
        Assert.Equal(new PhoneModelLookup.Found("iPhone 17e"), await directory.LookUpAsync("iPhone18,5"));
        Assert.Equal(2, network.Asked.Count);
    }

    [Fact]
    public async Task AServerErrorAndAnUnreadableAnswerAreFailures()
    {
        var network = new FakeNetwork { Reply = (Array.Empty<byte>(), 503) };
        var directory = Make(network);
        Assert.IsType<PhoneModelLookup.Failed>(await directory.LookUpAsync("iPhone18,5"));

        network.Reply = (Json("<html>Welcome</html>"), 200);
        Assert.IsType<PhoneModelLookup.Failed>(await directory.LookUpAsync("iPhone18,5"));
        Assert.Null(directory.NameFor("iPhone18,5"));
    }

    [Fact]
    public async Task SwitchedOffAsksNothing()
    {
        var network = new FakeNetwork { Reply = (Page17e, 200) };
        var directory = Make(network, enabled: () => false);
        Assert.Equal(new PhoneModelLookup.Skipped(), await directory.LookUpAsync("iPhone18,5"));
        Assert.Empty(network.Asked);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Zebra Technologies HC50")]
    [InlineData("iPhone18,5/../../etc")]
    [InlineData("iPhone18,5?x=1")]
    public async Task AnythingThatIsNotAnAppleCodeAsksNothing(string code)
    {
        var network = new FakeNetwork { Reply = (Page17e, 200) };
        var directory = Make(network);
        Assert.Equal(new PhoneModelLookup.Skipped(), await directory.LookUpAsync(code));
        Assert.Empty(network.Asked);
    }

    [Fact]
    public async Task TwoSlotsMeetingTheSameNewModelAskOnce()
    {
        var network = new FakeNetwork { Reply = (Page17e, 200), Delay = TimeSpan.FromMilliseconds(100) };
        var directory = Make(network);
        var first = directory.LookUpAsync("iPhone18,5");
        var second = directory.LookUpAsync("iPhone18,5");
        Assert.Equal(new PhoneModelLookup.Found("iPhone 17e"), await first);
        Assert.Equal(new PhoneModelLookup.Found("iPhone 17e"), await second);
        Assert.Single(network.Asked);
    }

    [Fact]
    public void IgnoresEditedOrBrokenSavedEntries()
    {
        Directory.CreateDirectory(folder);
        System.IO.File.WriteAllText(SavedFile,
            """{"names":{"iPhone18,5":"iPhone 17e","Zebra HC50":"Zebra","iPhone18,6":"","iPhone18,7":"bad\nname"},"misses":{}}""");
        var directory = Make(new FakeNetwork(), SavedFile);
        Assert.Equal("iPhone 17e", directory.NameFor("iPhone18,5"));
        Assert.Null(directory.NameFor("Zebra HC50"));
        Assert.Null(directory.NameFor("iPhone18,6"));
        Assert.Null(directory.NameFor("iPhone18,7"));

        System.IO.File.WriteAllText(SavedFile, "not json");
        Assert.Null(Make(new FakeNetwork(), SavedFile).NameFor("iPhone18,5"));
    }
}
