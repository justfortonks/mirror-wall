namespace MirrorWall.Core;

public static class ObsSpoutPluginFiles
{
    private const string PluginFile = "win-spout.dll";

    /// <summary>DLL paths for current and older Spout2 installs. Plugin folders are the individual
    /// folders under OBS's plugins directory.</summary>
    public static IEnumerable<string> Candidates(
        IEnumerable<string> pluginFolders, IEnumerable<string> recordedInstallFolders, IEnumerable<string> obsFolders)
    {
        foreach (string folder in pluginFolders)
        {
            yield return Path.Combine(folder, PluginFile);
            yield return Path.Combine(folder, "bin", "64bit", PluginFile);
        }
        foreach (string folder in recordedInstallFolders)
        {
            yield return Path.Combine(folder, PluginFile);
            yield return Path.Combine(folder, "bin", "64bit", PluginFile);
            yield return Path.Combine(folder, "obs-plugins", "64bit", PluginFile);
        }
        foreach (string folder in obsFolders)
        {
            yield return Path.Combine(folder, "obs-plugins", "64bit", PluginFile);
        }
    }
}
