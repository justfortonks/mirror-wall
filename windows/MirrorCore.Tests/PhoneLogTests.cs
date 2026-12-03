using System.Text;
using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

/// <summary>The Mac app's PhoneLogTests and LogBundleTests, for the Windows side.</summary>
public class PhoneLogTests
{
    private static string TemporaryFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact]
    public void FileNameIsSafeAndTellsPhonesWithTheSameNameApart()
    {
        Assert.Equal("phone-HC50 Front Desk-3f9a.log", PhoneLog.FileName("HC50 Front Desk", "android-1234-abcd-3F9A"));
        Assert.Equal("phone-HC50-0001.log", PhoneLog.FileName("HC50", "android-77aa-0001"));
        Assert.NotEqual(PhoneLog.FileName("HC50", "android-aaaa-1111"), PhoneLog.FileName("HC50", "android-bbbb-2222"));
        // Folders, drive letters and other tricks can't get out of the logs folder.
        Assert.Equal("phone-______etc_passwd-x.log", PhoneLog.FileName("../../etc/passwd", "x"));
        Assert.Equal("phone-C__Windows_x.log", PhoneLog.FileName("C:\\Windows\\x", ""));
        Assert.Equal("phone-Android phone.log", PhoneLog.FileName("   ", ""));
        Assert.True(PhoneLog.FileName(new string('a', 500), "id12").Length < 60);
    }

    [Fact]
    public void TextKeepsTheEndAtALineStartAndCleansLineEnds()
    {
        Assert.Equal("one\ntwo", PhoneLog.Text("one\r\ntwo\n\n"u8));
        Assert.Equal("", PhoneLog.Text(ReadOnlySpan<byte>.Empty));
        var long_ = new StringBuilder();
        for (int i = 1; i <= 100_000; i++) long_.Append("line ").Append(i).Append('\n');
        string kept = PhoneLog.Text(Encoding.UTF8.GetBytes(long_.ToString()));
        Assert.True(Encoding.UTF8.GetByteCount(kept) <= PhoneLog.MaxBytes);
        Assert.StartsWith("line ", kept);
        Assert.EndsWith("line 100000", kept);
    }

    [Fact]
    public void HeaderCannotBeBrokenByAPhonesName()
    {
        string file = PhoneLog.FileContents("Evil\nInjected: yes", "Zebra\r\nHC50", "Mirror Wall 2 · PC", new DateTime(2027, 1, 15, 12, 0, 0), "a\nb");
        var lines = file.Split('\n');
        Assert.Equal("Mirror Wall Cast log from Evil Injected: yes (Zebra  HC50)", lines[0]);
        Assert.Equal("Received 2027-01-15 12:00:00 by Mirror Wall 2 · PC: the last 2 lines the phone kept", lines[1]);
        Assert.Equal(new[] { "a", "b", "" }, lines[3..]);
    }

    [Fact]
    public void SaveReplacesThePhonesLastLogAndSkipsEmptyOnes()
    {
        string folder = TemporaryFolder();
        try
        {
            var first = PhoneLog.Save("old\n"u8, "HC50", "Zebra HC50", "android-0001", "S", folder);
            var second = PhoneLog.Save("new 1\nnew 2\n"u8, "HC50", "Zebra HC50", "android-0001", "S", folder);
            Assert.Equal(first!.Path, second!.Path);
            Assert.Equal(2, second.Lines);
            string saved = File.ReadAllText(second.Path);
            Assert.Contains("new 1\nnew 2\n", saved);
            Assert.DoesNotContain("old", saved);
            Assert.Null(PhoneLog.Save(ReadOnlySpan<byte>.Empty, "HC50", "", "android-0001", "S", folder));
            Assert.Single(Directory.GetFiles(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void PruneKeepsTheMostRecentPhoneLogsAndLeavesOtherFiles()
    {
        string folder = TemporaryFolder();
        try
        {
            var start = new DateTime(2027, 1, 15, 12, 0, 0, DateTimeKind.Utc);
            string[] names = ["phone-a.log", "phone-b.log", "phone-c.log", "slot-1.log"];
            for (int i = 0; i < names.Length; i++)
            {
                string path = Path.Combine(folder, names[i]);
                File.WriteAllText(path, "x");
                File.SetLastWriteTimeUtc(path, start.AddMinutes(i));
            }
            PhoneLog.Prune(folder, keep: 2);
            Assert.Equal(new[] { "phone-b.log", "phone-c.log", "slot-1.log" }, Directory.GetFiles(folder).Select(Path.GetFileName).Order().ToArray());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}

public class LogBundleTests
{
    private static readonly DateTime Now = new(2027, 1, 15, 12, 0, 0);

    [Fact]
    public void BundlesCurrentLogsAndAWeekOfHistory()
    {
        var files = new[]
        {
            new LogBundle.Entry("slot-1.log", Now, 100),
            new LogBundle.Entry("Mirror Wall Logs 2026-12-01 09.00.00.zip", Now, 100),
            new LogBundle.Entry("phone-HC50-0001.log", Now, 100),
            new LogBundle.Entry("crash.log", Now.AddDays(-40), 10),
            new LogBundle.Entry("History/slot-1 recent.log", Now.AddDays(-2), 100),
            new LogBundle.Entry("History/slot-1 old.log", Now.AddDays(-8), 100),
        };
        Assert.Equal(
            new[] { "History/slot-1 recent.log", "crash.log", "phone-HC50-0001.log", "slot-1.log" },
            LogBundle.Choose(files, Now).Select(f => f.Path).ToArray());
    }

    [Fact]
    public void HistoryStopsAtTheSizeLimitNewestFirst()
    {
        var files = new[]
        {
            new LogBundle.Entry("History/a.log", Now.AddDays(-3), 400),
            new LogBundle.Entry("History/b.log", Now.AddDays(-1), 400),
            new LogBundle.Entry("History/c.log", Now.AddDays(-2), 400),
            new LogBundle.Entry("slot-1.log", Now, 5000),
        };
        // The current log doesn't count against the limit; History keeps its newest two.
        Assert.Equal(
            new[] { "History/b.log", "History/c.log", "slot-1.log" },
            LogBundle.Choose(files, Now, maxHistoryBytes: 1000).Select(f => f.Path).ToArray());
    }

    [Fact]
    public void NameHasTheTimeToTheSecond()
    {
        Assert.Equal("Mirror Wall Logs 2027-01-15 12.00.00", LogBundle.Name(Now));
    }
}
