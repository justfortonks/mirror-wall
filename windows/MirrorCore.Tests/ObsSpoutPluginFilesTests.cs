using MirrorWall.Core;

namespace MirrorWall.Core.Tests;

public class ObsSpoutPluginFilesTests
{
    [Fact]
    public void PluginFoldersCoverCurrentAndOlderLayouts()
    {
        string shared = Path.Combine("ProgramData", "obs-studio", "plugins", "win-spout");
        string perUser = Path.Combine("AppData", "Roaming", "obs-studio", "plugins", "win-spout");

        Assert.Equal(new[]
        {
            Path.Combine(shared, "win-spout.dll"),
            Path.Combine(shared, "bin", "64bit", "win-spout.dll"),
            Path.Combine(perUser, "win-spout.dll"),
            Path.Combine(perUser, "bin", "64bit", "win-spout.dll"),
        }, ObsSpoutPluginFiles.Candidates([shared, perUser], [], []));
    }

    [Fact]
    public void RecordedInstallFoldersAlsoCoverTheOldObsInstallLayout()
    {
        string folder = Path.Combine("Custom", "Spout");

        Assert.Equal(new[]
        {
            Path.Combine(folder, "win-spout.dll"),
            Path.Combine(folder, "bin", "64bit", "win-spout.dll"),
            Path.Combine(folder, "obs-plugins", "64bit", "win-spout.dll"),
        }, ObsSpoutPluginFiles.Candidates([], [folder], []));
    }

    [Fact]
    public void ObsFoldersCoverTheOldObsInstallLayout()
    {
        string folder = Path.Combine("Program Files", "obs-studio");

        Assert.Equal(new[] { Path.Combine(folder, "obs-plugins", "64bit", "win-spout.dll") },
            ObsSpoutPluginFiles.Candidates([], [], [folder]));
    }
}
