using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class LogHistoryTests
{
    private static readonly DateTime Now = new(2027, 1, 15, 12, 0, 0);

    [Fact]
    public void ReadsStartFromFirstLine()
    {
        var started = LogHistory.StartDate("2026-11-30 14:57:54.025 Started: uxplay -n iPhone");
        Assert.NotNull(started);
        Assert.Equal("slot-2 2026-11-30 14.57.54.log", LogHistory.ArchivedName(2, started!.Value));
        Assert.Null(LogHistory.StartDate("uxplay exited"));
    }

    [Fact]
    public void ExpiresOldFilesThenOldestBeyondSize()
    {
        var entries = new[]
        {
            new LogHistory.Entry("new.log", Now.AddDays(-1), 400),
            new LogHistory.Entry("month.log", Now.AddDays(-29), 400),
            new LogHistory.Entry("middle.log", Now.AddDays(-2), 400),
            new LogHistory.Entry("old.log", Now.AddDays(-31), 10),
        };
        Assert.Equal(new[] { "old.log" }, LogHistory.Expired(entries, Now));
        Assert.Equal(new[] { "month.log", "old.log" }, LogHistory.Expired(entries, Now, maxBytes: 1000));
    }

    [Fact]
    public void ArchivesIntoHistoryAndSkipsEmptyLogs()
    {
        string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(folder);
        try
        {
            string history = Path.Combine(folder, "History");
            string log = Path.Combine(folder, "slot-1.log");
            File.WriteAllText(log, "2026-11-30 10:12:50.081 Started: uxplay\n");
            LogHistory.Archive(log, 1, history);
            File.WriteAllText(log, "2026-11-30 10:12:50.081 Started again in the same second\n");
            LogHistory.Archive(log, 1, history);
            File.WriteAllText(log, "");
            LogHistory.Archive(log, 1, history);

            Assert.False(File.Exists(log));
            var names = Directory.GetFiles(history).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Assert.Equal(new[] { "slot-1 2026-11-30 10.12.50 (2).log", "slot-1 2026-11-30 10.12.50.log" }, names);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
