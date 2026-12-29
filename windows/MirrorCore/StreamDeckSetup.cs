using System.Globalization;
using System.Numerics;
using System.Text.Json;

namespace MirrorWall.Core;

public static class StreamDeckSetup
{
    public const string DownloadsUrl = "https://www.elgato.com/s/downloads";
    public const string PluginFolder = "com.justfortonks.mirrorwall.sdPlugin";
    public const string PluginFile = "MirrorWall.streamDeckPlugin";

    public readonly record struct Version : IComparable<Version>
    {
        private readonly (BigInteger Major, BigInteger Minor, BigInteger Build, BigInteger Revision) parts;

        private Version(BigInteger[] parts) => this.parts = (parts[0], parts[1], parts[2], parts[3]);

        public static Version? Parse(string? text)
        {
            if (text == null) return null;
            string[] fields = text.Split('.');
            if (fields.Length > 4) return null;
            var parts = new BigInteger[4];
            for (int i = 0; i < fields.Length; i++)
            {
                if (!fields[i].All(char.IsAsciiDigit)
                    || !BigInteger.TryParse(fields[i], NumberStyles.None, CultureInfo.InvariantCulture, out parts[i]))
                    return null;
            }
            return new(parts);
        }

        public int CompareTo(Version other) => parts.CompareTo(other.parts);

        internal string Identifier => FormattableString.Invariant($"{parts.Major}.{parts.Minor}.{parts.Build}.{parts.Revision}");
    }

    public readonly record struct App(bool IsInstalled, Version? Version)
    {
        public static App NotInstalled => default;
        public static App Installed(Version? version) => new(true, version);
    }

    public enum Result { AppMissing, AppTooOld, InstallPlugin, UpdatePlugin, Ready }
    public readonly record struct Decision(Result Result, Version? AppVersion = null);

    private static readonly Version MinimumAppVersion = Version.Parse("7.1")!.Value;

    public static Version? ManifestVersion(ReadOnlyMemory<byte> data)
    {
        try
        {
            using var json = JsonDocument.Parse(data);
            if (json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("Version", out var version)
                && version.ValueKind == JsonValueKind.String)
                return Version.Parse(version.GetString());
        }
        catch (JsonException) { }
        return null;
    }

    public static Decision Decide(App app, Version? installedPlugin, Version? bundledPlugin,
        string? installedContent = null, string? bundledContent = null)
    {
        if (!app.IsInstalled) return new(Result.AppMissing);
        if (app.Version is { } version && version.CompareTo(MinimumAppVersion) < 0)
            return new(Result.AppTooOld, version);
        if (installedPlugin is not { } installed) return new(Result.InstallPlugin);
        if (bundledPlugin is { } bundled && installed.CompareTo(bundled) < 0
            && (bundledContent == null || installedContent != bundledContent))
            return new(Result.UpdatePlugin);
        return new(Result.Ready);
    }

    public static string? LaunchUpdateId(bool enabled, Decision decision, Version? bundledPlugin,
        string? bundledContent, string? declined)
    {
        if (!enabled || decision.Result != Result.UpdatePlugin || bundledPlugin is not { } version) return null;
        string id = bundledContent ?? version.Identifier;
        return id == declined ? null : id;
    }

    public enum WaitStatus { Idle, Waiting, TimedOut }

    public sealed class InstallWait
    {
        private Version required;
        private TimeSpan deadline;
        private bool updating;
        public WaitStatus Status { get; private set; }
        public bool EnablesSupportOnSuccess => Status == WaitStatus.Waiting && !updating;
        public string? StatusText => Status switch
        {
            WaitStatus.Waiting => updating ? "Waiting for the Stream Deck app to update the plugin…"
                : "Waiting for the Stream Deck app to install the plugin…",
            WaitStatus.TimedOut => updating ? "The plugin wasn't updated. Turn this off and on to try again."
                : "The plugin wasn't installed. Turn this on to try again.",
            _ => null,
        };

        public void Begin(Version version, TimeSpan now, bool updating = false)
        {
            if (Status == WaitStatus.Waiting) return;
            required = version;
            deadline = now + TimeSpan.FromMinutes(2);
            this.updating = updating;
            Status = WaitStatus.Waiting;
        }

        public void Cancel() => Status = WaitStatus.Idle;

        // True once the required version has appeared.
        public bool Poll(Version? installed, TimeSpan now)
        {
            if (Status != WaitStatus.Waiting) return false;
            if (installed is { } version && version.CompareTo(required) >= 0)
            {
                Status = WaitStatus.Idle;
                return true;
            }
            if (now >= deadline) Status = WaitStatus.TimedOut;
            return false;
        }
    }
}
