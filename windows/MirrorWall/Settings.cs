using System.Text.Json;
using System.Text.Json.Serialization;
using MirrorWall.Core;

namespace MirrorWall;

/// <summary>The size of slots' own windows (see <see cref="PopOutWindow"/>).</summary>
public enum PopOutSize { Small, Medium, Large, Custom }

/// <summary>Which phones the Stage shows, as on the Mac.</summary>
public enum StagePhones
{
    /// <summary>None at launch; put phones on it as you go.</summary>
    None,
    /// <summary>Every phone, as it connects.</summary>
    All,
    /// <summary>The phones ticked last time, remembered from one launch to the next.</summary>
    Chosen,
}

/// <summary>
/// Everything the app remembers, saved as JSON in %APPDATA%\Mirror Wall\settings.json (the Mac
/// app keeps the same things in its user defaults).
/// </summary>
internal sealed class Settings
{
    public List<SlotConfig>? Slots { get; set; }
    /// <summary>The uxplay chosen with File › Choose uxplay…, if any.</summary>
    public string? UxPlayPath { get; set; }
    /// <summary>Slots whose own windows were open when the app last quit.</summary>
    public List<int> PoppedOut { get; set; } = new();
    /// <summary>Reopen those windows when the app starts. Off by default.</summary>
    public bool ReopenOwnWindows { get; set; }
    /// <summary>Every slot sends its picture to OBS through Spout unless its own menu says
    /// otherwise (<see cref="SlotConfig.ObsFeed"/>). Off by default.</summary>
    public bool ObsFeedForAllSlots { get; set; }
    /// <summary>Every slot shows a phone frame around its picture unless its own menu says otherwise
    /// (<see cref="SlotConfig.Bezel"/>). Off by default.</summary>
    public bool BezelsForAllSlots { get; set; }
    /// <summary>Keep the PC and its screen awake while a phone is mirroring or a slot is recording.</summary>
    public bool KeepAwake { get; set; } = true;
    /// <summary>Show an icon in the notification area, and keep running when the wall is closed.</summary>
    public bool TrayIcon { get; set; } = true;
    /// <summary>Ask AppleDB for the name of an iPhone model newer than this copy of Mirror Wall (see
    /// <see cref="PhoneModelDirectory"/>), sending only the model code. Off until the person says yes,
    /// in the one-time question (<see cref="AskedAboutPhoneModelLookup"/>) or in Settings.</summary>
    public bool LookUpPhoneModels { get; set; }
    /// <summary>Whether the one-time question about <see cref="LookUpPhoneModels"/> has been answered. It's
    /// asked the first time a copy with phone-name lookups opens: a fresh install, or an update from a
    /// copy without them.</summary>
    public bool AskedAboutPhoneModelLookup { get; set; }
    /// <summary>Where each slot's own window was, by slot number.</summary>
    public Dictionary<int, double[]> PopOutPositions { get; set; } = new();
    /// <summary>Each slot's own Custom size: its window's longer side, by slot number.</summary>
    public Dictionary<int, double> PopOutCustomLongSides { get; set; } = new();
    public int MaxFrameRate { get; set; } = 30;
    // Written in Settings and read on each slot's decoding thread.
    private volatile bool hardwareDecoding = true;
    /// <summary>Settings › General › Video: try the graphics card (Direct3D 11) before the processor.
    /// On by default. Each slot picks up a change at its next keyframe.</summary>
    public bool HardwareDecoding
    {
        get => hardwareDecoding;
        set => hardwareDecoding = value;
    }
    public bool SmoothMotion { get; set; }
    public bool SharpPicture { get; set; }
    public PopOutSize PopOutSize { get; set; } = PopOutSize.Medium;
    /// <summary>How the Stage arranged the phones before it had free layouts and scenes; the starting point
    /// for <see cref="StageArrangement"/> the first time this version opens.</summary>
    public StageLayout StageLayout { get; set; }
    /// <summary>What's on the Stage and how it's placed (null before it has been used).</summary>
    public StageArrangement? StageArrangement { get; set; }
    /// <summary>The Stage's scenes, in the order of their buttons.</summary>
    public List<SavedStageLayout>? StageScenes { get; set; }
    /// <summary>Names the person gave their cameras, by device ID.</summary>
    [JsonConverter(typeof(CameraNamesConverter))]
    public Dictionary<string, string>? StageCameraNames { get; set; }
    /// <summary>The scene the Stage is showing, if any.</summary>
    public Guid? StageCurrentScene { get; set; }
    /// <summary>What's behind the pictures in scenes that don't have their own background; null for plain black.</summary>
    public StageBackground? StageDefaultBackground { get; set; }
    /// <summary>Whether the Stage is covered by its standby screen.</summary>
    public bool StageOnStandby { get; set; }
    /// <summary>The copied Stage background used for standby, or null for the Mirror Wall screen.</summary>
    public string? StageStandbyPicture { get; set; }
    /// <summary>What the Stage's windows were (program and title), by the name each goes by in its scenes, so
    /// they're found again at the next launch.</summary>
    public Dictionary<string, RememberedWindow>? StageWindows { get; set; }
    /// <summary>The control bar is in a floating window of its own instead of on the Stage.</summary>
    public bool StageControlsPoppedOut { get; set; }
    /// <summary>The Stage window's place: left, top, width, height.</summary>
    public double[]? StageWindowBounds { get; set; }
    /// <summary>The Presenter View's place: left, top.</summary>
    public double[]? StageControlsPosition { get; set; }
    public bool PopOutSizeLocked { get; set; } = true;
    public List<KnownPhone> KnownPhones { get; set; } = new();
    public bool AllowListEnabled { get; set; }
    public List<string> AllowedDevices { get; set; } = new();
    /// <summary>Android phones have to be paired once before they can share (Settings › Phones ›
    /// Android phones). Off by default.</summary>
    public bool RequireCastPairing { get; set; }
    /// <summary>Android phones paired with this PC, newest first.</summary>
    public List<PairedPhone> PairedPhones { get; set; } = new();
    public StandbyPicture DefaultStandby { get; set; } = StandbyPicture.Message;
    /// <summary>Flash the taskbar button when a mirroring phone drops.</summary>
    public bool FlashOnDisconnect { get; set; } = true;
    public bool ShowStats { get; set; }
    public string? RecordingsFolder { get; set; }
    public string? ScreenshotsFolder { get; set; }
    /// <summary>Check for Update also offers test builds (the Beta channel). Off by default.</summary>
    public bool BetaUpdates { get; set; }
    /// <summary>The most recent beta checklist shown at startup, stored as joined item text.</summary>
    public string? LastShownBetaNotes { get; set; }
    /// <summary>Open the Stage instead of the wall when Mirror Wall starts. Off by default.</summary>
    public bool OpenToStage { get; set; }
    /// <summary>Show a QR code for Android phones on empty slots (Settings › Phones › Android phones).</summary>
    public bool ShowAndroidQr { get; set; } = true;
    /// <summary>Settings › Wall &amp; Stage › Wall: keep slots with no phone in the wall's grid instead of
    /// the Free slots column beside it.</summary>
    public bool EmptySlotsInWall { get; set; }
    /// <summary>Which phones the Stage shows (Settings › Wall &amp; Stage › Stage). None at launch by default.</summary>
    public StagePhones StagePhones { get; set; } = StagePhones.None;
    /// <summary>Lets a Stream Deck plugin on this PC switch scenes. Off by default.</summary>
    public bool StreamDeckControl { get; set; }
    public string? StreamDeckDeclinedUpdate { get; set; }
    /// <summary>Whether the Stage shows its "Live demo" caption bar. Off until changed.</summary>
    public bool StageCaptionStandard { get; set; }
    /// <summary>A random number made once per PC that goes into every slot's AirPlay device ID (see
    /// <see cref="SlotConfig.DeviceIdOn"/>), so slots on two computers on the same network never
    /// claim the same identity. 0 until first needed.</summary>
    public uint ReceiverTag { get; set; }

    public uint ReceiverTagValue()
    {
        if (ReceiverTag == 0)
        {
            ReceiverTag = (uint)Random.Shared.NextInt64(1, uint.MaxValue);
            Save();
        }
        return ReceiverTag;
    }

    /// <summary>The main window's place: left, top, width, height.</summary>
    public double[]? MainWindowBounds { get; set; }

    private static string FilePath => Path.Combine(AppPaths.Data, "settings.json");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static Settings Current { get; } = Load();

    // A damaged camera name shouldn't discard the rest of the settings.
    private sealed class CameraNamesConverter : JsonConverter<Dictionary<string, string>>
    {
        public override Dictionary<string, string>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in document.RootElement.EnumerateObject())
            {
                if (entry.Value.ValueKind == JsonValueKind.String && entry.Value.GetString() is { } name) names.TryAdd(entry.Name, name);
            }
            return names;
        }

        public override void Write(Utf8JsonWriter writer, Dictionary<string, string> value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value, options);
    }

    private static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath)) return JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath), Options) ?? new Settings();
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            // A damaged file starts over rather than keeping the app from opening.
            try { File.Copy(FilePath, FilePath + ".damaged", overwrite: true); } catch (IOException) { }
        }
        return new Settings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Data);
            string temporary = FilePath + ".new";
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, Options));
            File.Move(temporary, FilePath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }
}
