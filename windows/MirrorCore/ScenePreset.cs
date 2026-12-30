using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MirrorWall.Core;

/// <summary>The portable scene file shared with the Mac app. Local source keys and paths stay on the Stage.</summary>
public sealed record ScenePreset
{
    public const string FileExtension = "mirrorwallscenes";
    public const int MaximumFileSize = 200 * 1024 * 1024;
    public const string FormatIdentifier = "mirror-wall-scenes";
    public const int CurrentVersion = 1;
    public const string UnassignedPrefix = "unassigned-";
    private const int EntryLimit = 100;
    private const int NameLimit = 100;
    private const string BuiltinImagePrefix = "builtin:";

    public sealed class ReadException(bool newerVersion = false) : Exception
    {
        public bool NewerVersion { get; } = newerVersion;
    }

    public sealed record NamedSource(string Id, string Name);
    public sealed record Window(string Id, string App, string? Program = null);
    public sealed record Image(string Id, byte[] Data)
    {
        private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        private static readonly byte[] JpegSignature = [0xFF, 0xD8, 0xFF];

        [JsonIgnore]
        public string? Extension => Data.AsSpan().StartsWith(PngSignature) ? "png"
            : Data.AsSpan().StartsWith(JpegSignature) ? "jpg" : null;
    }

    public sealed record Background(string? Color = null, string? Image = null);

    // Keep the wire rectangle separate from StageRect's computed properties.
    public sealed record Frame(double X, double Y, double Width, double Height)
    {
        internal StageRect Rect => new(X, Y, Width, Height);
        internal static Frame From(StageRect rect) => new(rect.X, rect.Y, rect.Width, rect.Height);
    }

    public sealed record Item(string Source, string? Name = null, Frame? Frame = null, int? Turns = null, bool? Hidden = null);
    public sealed record Scene(string Name, string Layout, IReadOnlyList<Item> Items, bool? Locked = null, Background? Background = null);

    [JsonRequired] public string Format { get; init; } = FormatIdentifier;
    [JsonRequired] public int Version { get; init; } = CurrentVersion;
    [JsonRequired] public IReadOnlyList<NamedSource> Phones { get; init; } = [];
    [JsonRequired] public IReadOnlyList<Window> Windows { get; init; } = [];
    [JsonRequired] public IReadOnlyList<NamedSource> Cameras { get; init; } = [];
    [JsonRequired] public IReadOnlyList<Image> Images { get; init; } = [];
    [JsonRequired] public IReadOnlyList<Scene> Scenes { get; init; } = [];

    private sealed record Header(string Format, int Version);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    public static ScenePreset Decode(ReadOnlySpan<byte> data) => Decode(data, validateImage: null);

    public static ScenePreset Decode(ReadOnlySpan<byte> data, Action<Image>? validateImage)
    {
        try
        {
            var header = JsonSerializer.Deserialize<Header>(data, Json);
            if (header?.Format != FormatIdentifier) throw new ReadException();
            if (header.Version > CurrentVersion) throw new ReadException(newerVersion: true);
            if (header.Version != CurrentVersion) throw new ReadException();
            return (JsonSerializer.Deserialize<ScenePreset>(data, Json) ?? throw new ReadException()).Validated(validateImage);
        }
        catch (JsonException)
        {
            throw new ReadException();
        }
    }

    public byte[] Encode() => JsonSerializer.SerializeToUtf8Bytes(Validated(), Json);

    public void Encode(Stream destination) => JsonSerializer.Serialize(destination, Validated(), Json);

    private ScenePreset Validated(Action<Image>? validateImage = null)
    {
        if (Format != FormatIdentifier || Version != CurrentVersion || Scenes.Count == 0 ||
            new[] { Scenes.Count, Phones.Count, Windows.Count, Cameras.Count, Images.Count }.Any(count => count > EntryLimit))
            throw new ReadException();

        var sources = new HashSet<string>(StringComparer.Ordinal);
        var phoneIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var phone in Phones)
        {
            AddId(sources, phone?.Id);
            phoneIds.Add(phone!.Id);
        }
        foreach (var window in Windows) AddId(sources, window?.Id);
        foreach (var camera in Cameras) AddId(sources, camera?.Id);
        var pictures = new HashSet<string>(StringComparer.Ordinal);
        foreach (var image in Images)
        {
            if (image?.Extension == null || sources.Contains(image.Id)) throw new ReadException();
            AddId(pictures, image.Id);
            if (image.Id.StartsWith(BuiltinImagePrefix, StringComparison.Ordinal)) throw new ReadException();
        }

        var scenes = Scenes.Select((scene, index) =>
        {
            if (scene == null || scene.Items.Count > EntryLimit || scene.Layout is not ("sideBySide" or "stacked" or "grid" or "free"))
                throw new ReadException();
            string? image = scene.Background?.Image;
            if (image != null && !pictures.Contains(image) && !IsBuiltinImage(image)) throw new ReadException();
            var seenPhones = new HashSet<string>(StringComparer.Ordinal);
            var items = scene.Items.Select(item =>
            {
                if (item == null || !sources.Contains(item.Source) ||
                    (phoneIds.Contains(item.Source) && !seenPhones.Add(item.Source)))
                    throw new ReadException();
                return CleanItem(item);
            }).ToArray();
            return scene with
            {
                Name = Tidy(scene.Name) ?? $"Scene {index + 1}",
                Locked = scene.Locked == true ? true : null,
                Background = CleanBackground(scene.Background?.Color, image),
                Items = items,
            };
        }).ToArray();

        if (validateImage != null)
            foreach (var image in Images) validateImage(image);
        var referencedPictures = scenes.Select(scene => scene.Background?.Image).OfType<string>().ToHashSet(StringComparer.Ordinal);
        return this with
        {
            Phones = Phones.Select((phone, index) => phone with { Name = Tidy(phone.Name) ?? $"Phone {index + 1}" }).ToArray(),
            Windows = Windows.Select(window => window with { App = Tidy(window.App) ?? "Window", Program = ProgramComponent(window.Program) }).ToArray(),
            Cameras = Cameras.Select(camera => camera with { Name = Tidy(camera.Name) ?? "Camera" }).ToArray(),
            Images = Images.Where(image => referencedPictures.Contains(image.Id)).ToArray(),
            Scenes = scenes,
        };
    }

    private static void AddId(HashSet<string> ids, string? id)
    {
        if (string.IsNullOrWhiteSpace(id) || !ids.Add(id)) throw new ReadException();
    }

    private static string? Tidy(string? value)
    {
        if (value == null) return null;
        string[] words = Regex.Split(value, @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]");
        string name = Prefix(string.Join(' ', words.Select(word => word.Trim()).Where(word => word.Length > 0)), NameLimit).TrimEnd();
        return name.Length == 0 ? null : name;
    }

    private static string Prefix(string text, int limit)
    {
        var elements = new StringInfo(text);
        return elements.LengthInTextElements <= limit ? text : elements.SubstringByTextElements(0, limit);
    }

    private static string? ProgramComponent(string? program) =>
        Tidy(program?.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault());

    private static bool IsBuiltinImage(string image) =>
        Regex.IsMatch(image, @"\A" + BuiltinImagePrefix + @"[a-z0-9-]{1,64}\z");

    private static Background? CleanBackground(string? color, string? image)
    {
        color = color?.Trim();
        if (color?.StartsWith('#') == true) color = color[1..];
        if (color?.Length != 6 || !color.All(char.IsAsciiHexDigit)) color = null;
        return color == null && image == null ? null : new Background(color == null ? null : "#" + color.ToUpperInvariant(), image);
    }

    private static Item CleanItem(Item item)
    {
        Frame? frame = item.Frame;
        if (frame != null)
        {
            var (x, y, width, height) = frame;
            frame = double.IsFinite(x) && double.IsFinite(y) && double.IsFinite(width) && double.IsFinite(height) && width > 0 && height > 0
                ? Frame.From(new StageRect(x, y, Math.Clamp(width, 0.02, 1), Math.Clamp(height, 0.02, 1)).Clamped(new StageRect(0, 0, 1, 1)))
                : null;
        }
        int turns = ((item.Turns ?? 0) % 4 + 4) % 4;
        return item with { Name = Tidy(item.Name), Turns = turns == 0 ? null : turns, Hidden = item.Hidden == true ? true : null, Frame = frame };
    }

    // MARK: Export

    public static ScenePreset Export(IReadOnlyList<SavedStageLayout> scenes, StageBackground? defaultBackground,
        IReadOnlyList<SlotConfig> slots, IReadOnlyDictionary<string, RememberedWindow> windowMemory, Func<string, byte[]?> imageData)
    {
        var phones = new List<NamedSource>();
        var windows = new List<Window>();
        var cameras = new List<NamedSource>();
        var images = new List<Image>();
        var exported = new List<Scene>();
        var sourceIds = new Dictionary<(StageSourceKind, string), string>();
        var phoneNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var imageIds = new Dictionary<string, string?>();

        string SourceId(StageItem item)
        {
            var source = (item.Kind, item.Key);
            if (sourceIds.TryGetValue(source, out string? id)) return id;
            switch (item.Kind)
            {
                case StageSourceKind.Phone:
                    int index = phones.Count + 1;
                    id = $"phone-{index}";
                    int number = int.TryParse(item.Key, out int slotId) && slotId is >= 1 and <= 99 ? slotId : index;
                    var slot = slots.FirstOrDefault(slot => slot.Id == slotId);
                    string name = Tidy(slot is { HasCustomName: true } ? slot.Name : null) ?? Tidy(item.Name) ?? $"Phone {number}";
                    string basis = name;
                    for (int suffix = 2; !phoneNames.Add(name); suffix++)
                    {
                        string ending = $" {suffix}";
                        name = Prefix(basis, NameLimit - ending.Length) + ending;
                    }
                    phones.Add(new NamedSource(id, name));
                    break;
                case StageSourceKind.Window:
                    id = $"window-{windows.Count + 1}";
                    var memory = windowMemory.GetValueOrDefault(item.Key);
                    string? app = memory == null && IsUnassigned(item.Key) ? Tidy(item.Label)
                        : Tidy(memory?.ProgramName) ?? DisplayProgram(memory?.Program);
                    windows.Add(new Window(id, app ?? "Window", ProgramComponent(memory?.Program)));
                    break;
                default:
                    id = $"camera-{cameras.Count + 1}";
                    cameras.Add(new NamedSource(id, Tidy(SlotConfig.WithoutOwner(item.Label)) ?? "Camera"));
                    break;
            }
            sourceIds.Add(source, id);
            return id;
        }

        string? ImageId(string name)
        {
            if (name.StartsWith(BuiltinImagePrefix, StringComparison.Ordinal)) return IsBuiltinImage(name) ? name : null;
            if (imageIds.TryGetValue(name, out string? id)) return id;
            if (imageData(name) is { } data)
            {
                var picture = new Image($"image-{images.Count + 1}", data);
                if (picture.Extension != null)
                {
                    images.Add(picture);
                    id = picture.Id;
                }
            }
            imageIds.Add(name, id);
            return id;
        }

        foreach (var saved in scenes)
        {
            var arrangement = saved.Arrangement;
            var background = arrangement.Background ?? defaultBackground;
            var picture = CleanBackground(background?.Color, background?.Image is { } file ? ImageId(file) : null);
            var usedPhones = new HashSet<string>();
            var items = new List<Item>();
            foreach (var item in arrangement.Items)
            {
                if (item.Kind == StageSourceKind.Phone && !usedPhones.Add(item.Key)) continue;
                items.Add(CleanItem(new Item(SourceId(item), item.Kind == StageSourceKind.Phone ? null : item.Name,
                    item.Frame is { } frame ? Frame.From(frame) : null, item.QuarterTurns == 0 ? null : item.QuarterTurns,
                    item.IsHidden ? true : null)));
            }
            string layout = arrangement.Automatic switch
            {
                StageLayout.SideBySide => "sideBySide",
                StageLayout.Stacked => "stacked",
                StageLayout.Grid => "grid",
                _ => "free",
            };
            exported.Add(new Scene(Tidy(saved.Name) ?? $"Scene {exported.Count + 1}", layout, items, saved.IsLocked ? true : null, picture));
        }
        return new ScenePreset { Phones = phones, Windows = windows, Cameras = cameras, Images = images, Scenes = exported };
    }

    private static string? DisplayProgram(string? program)
    {
        program = Tidy(program);
        if (program == null || program.Contains('/') || program.Contains('\\') || SameName(program, RememberedWindow.ScreenProgram))
            return null;
        return Regex.IsMatch(program, @"^[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+$") ? null : program;
    }

    // MARK: Import

    public sealed record RemapRowName(string Id, string Title, string ToolTip);

    public (IReadOnlyList<RemapRowName> Windows, IReadOnlyList<RemapRowName> Cameras) RemapRowNames()
    {
        var firstNames = FirstItemNames();
        RemapRowName[] Rows(IEnumerable<(string Id, string Name)> sources)
        {
            var entries = sources.ToArray();
            var titles = NumberedNames(entries.Select(source => firstNames.GetValueOrDefault(source.Id) ?? source.Name));
            return entries.Zip(titles, (source, title) => new RemapRowName(source.Id, title, source.Name)).ToArray();
        }

        return (Rows(Windows.Select(window => (window.Id, window.App))), Rows(Cameras.Select(camera => (camera.Id, camera.Name))));
    }

    private Dictionary<string, string> FirstItemNames()
    {
        var names = new Dictionary<string, string>();
        foreach (var item in Scenes.SelectMany(scene => scene.Items))
        {
            if (Tidy(item.Name) is { } name) names.TryAdd(item.Source, name);
        }
        return names;
    }

    public sealed record CameraOption(string Id, string Name, string? SavedName = null);

    public static IReadOnlyList<string> CameraChoiceNames(IReadOnlyList<CameraOption> cameras) =>
        NumberedNames(cameras.Select(camera => camera.SavedName ?? camera.Name));

    private static IReadOnlyList<string> NumberedNames(IEnumerable<string> names)
    {
        var taken = new HashSet<string>();
        return names.Select(name =>
        {
            string title = WindowFeedName.Unique(name, taken);
            taken.Add(title);
            return title;
        }).ToArray();
    }

    public readonly record struct PhoneChoice(int? SlotId, bool NewSlot = false)
    {
        public static PhoneChoice Skip => default;
    }

    public sealed record Suggestions(IReadOnlyDictionary<string, PhoneChoice> Phones, IReadOnlyDictionary<string, string> Windows,
        IReadOnlyDictionary<string, string> Cameras);

    public Suggestions Suggest(IReadOnlyList<SlotConfig> slots, int newSlotCapacity,
        IReadOnlyList<(WindowCandidate Candidate, string App)> windows, IReadOnlyList<CameraOption> cameras)
    {
        var free = slots.OrderBy(slot => slot.Id).ToList();
        var phoneChoices = new Dictionary<string, PhoneChoice>();
        foreach (var phone in Phones)
        {
            int index = free.FindIndex(slot => slot.HasCustomName && SameName(slot.Name, phone.Name));
            if (index < 0) continue;
            phoneChoices.Add(phone.Id, new PhoneChoice(free[index].Id));
            free.RemoveAt(index);
        }
        foreach (var phone in Phones)
        {
            if (phoneChoices.ContainsKey(phone.Id)) continue;
            if (free.Count > 0)
            {
                phoneChoices.Add(phone.Id, new PhoneChoice(free[0].Id));
                free.RemoveAt(0);
            }
            else if (newSlotCapacity > 0)
            {
                phoneChoices.Add(phone.Id, new PhoneChoice(null, NewSlot: true));
                newSlotCapacity--;
            }
            else phoneChoices.Add(phone.Id, PhoneChoice.Skip);
        }

        var candidates = windows.Where(window => !SameName(window.Candidate.Program, RememberedWindow.ScreenProgram)).ToArray();
        var taken = new HashSet<string>();
        var windowChoices = new Dictionary<string, string>();
        var byApp = new List<Window>();
        foreach (var window in Windows)
        {
            if (SameName(window.Program, RememberedWindow.ScreenProgram)) continue;
            var matches = window.Program == null ? [] : candidates
                .Where(open => SameName(ProgramComponent(open.Candidate.Program), window.Program)).Take(2).ToArray();
            if (matches.Length == 0) byApp.Add(window);
            else if (matches.Length == 1 && taken.Add(matches[0].Candidate.Id))
                windowChoices.Add(window.Id, matches[0].Candidate.Id);
        }
        foreach (var window in byApp)
        {
            var matches = candidates.Where(open => SameName(open.App, window.App)).Take(2).ToArray();
            if (matches.Length == 1 && taken.Add(matches[0].Candidate.Id))
                windowChoices.Add(window.Id, matches[0].Candidate.Id);
        }

        var cameraChoices = new Dictionary<string, string>();
        var usedCameras = new HashSet<string>();
        void SuggestCamera(string id, IEnumerable<CameraOption> matches)
        {
            CameraOption? first = null;
            foreach (var match in matches)
            {
                first ??= match;
                if (usedCameras.Contains(match.Id)) continue;
                first = match;
                break;
            }
            if (first == null) return;
            cameraChoices.Add(id, first.Id);
            usedCameras.Add(first.Id);
        }

        var firstNames = FirstItemNames();
        foreach (var camera in Cameras)
        {
            if (firstNames.TryGetValue(camera.Id, out string? name))
                SuggestCamera(camera.Id, cameras.Where(device => SameName(device.SavedName, name)));
        }
        foreach (var camera in Cameras.Where(camera => !cameraChoices.ContainsKey(camera.Id)))
        {
            string name = SlotConfig.WithoutOwner(camera.Name);
            SuggestCamera(camera.Id, cameras.Where(device => SameName(SlotConfig.WithoutOwner(device.Name), name)));
        }
        return new Suggestions(phoneChoices, windowChoices, cameraChoices);
    }

    public sealed record ResolvedSource(string Key, string Label, string? CameraName = null);

    public static bool IsUnassigned(string key) => key.StartsWith(UnassignedPrefix, StringComparison.Ordinal);

    public IReadOnlyList<SavedStageLayout> BuildScenes(IReadOnlyDictionary<string, int> phoneSlots, IReadOnlyDictionary<int, string> slotNames,
        IReadOnlyDictionary<string, ResolvedSource> windowChoices, IReadOnlyDictionary<string, ResolvedSource> cameraChoices,
        IReadOnlyDictionary<string, string> imageNames, bool hostHasDefaultBackground)
    {
        var sources = new Dictionary<string, (StageSourceKind Kind, string Key, string Label, string? Name)>();
        foreach (var phone in Phones)
        {
            if (phoneSlots.TryGetValue(phone.Id, out int slot) && slotNames.TryGetValue(slot, out string? label))
                sources.Add(phone.Id, (StageSourceKind.Phone, slot.ToString(CultureInfo.InvariantCulture), label, phone.Name));
        }

        void Add(string id, StageSourceKind kind, string name, ResolvedSource? choice) =>
            sources.Add(id, (kind, choice?.Key ?? UnassignedPrefix + Guid.NewGuid(), choice?.Label ?? name, choice?.CameraName));

        foreach (var window in Windows) Add(window.Id, StageSourceKind.Window, window.App, windowChoices.GetValueOrDefault(window.Id));
        foreach (var camera in Cameras) Add(camera.Id, StageSourceKind.Camera, camera.Name, cameraChoices.GetValueOrDefault(camera.Id));

        return Scenes.Select(scene =>
        {
            StageLayout? layout = scene.Layout switch
            {
                "sideBySide" => StageLayout.SideBySide,
                "stacked" => StageLayout.Stacked,
                "grid" => StageLayout.Grid,
                _ => null,
            };
            var usedSlots = new HashSet<string>();
            var items = new List<StageItem>();
            foreach (var entry in scene.Items)
            {
                if (!sources.TryGetValue(entry.Source, out var source) ||
                    (source.Kind == StageSourceKind.Phone && !usedSlots.Add(source.Key))) continue;
                var frame = entry.Frame?.Rect ?? (layout == null ? Stage.DefaultFrame(items.Count) : (StageRect?)null);
                string? name = source.Kind == StageSourceKind.Window || (source.Kind == StageSourceKind.Camera && IsUnassigned(source.Key))
                    ? entry.Name : source.Name;
                items.Add(new StageItem(Guid.NewGuid(), source.Kind, source.Key, source.Label, frame, entry.Turns, entry.Hidden, name));
            }
            string? image = scene.Background?.Image;
            if (image != null && !IsBuiltinImage(image)) image = imageNames.GetValueOrDefault(image);
            string? color = scene.Background?.Color ?? (image == null && hostHasDefaultBackground ? "#000000" : null);
            return new SavedStageLayout(Guid.NewGuid(), scene.Name, new StageArrangement
            {
                Automatic = layout,
                Items = items,
                Background = color != null || image != null ? new StageBackground(color, image) : null,
            }, scene.Locked);
        }).ToArray();
    }

    private static bool SameName(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
