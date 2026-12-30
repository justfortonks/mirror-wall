using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MirrorWall.Core;

namespace MirrorCore.Tests;

public sealed class ScenePresetTests
{
    private static byte[] FixtureData() =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "demo.mirrorwallscenes"));

    private static ScenePreset Fixture() => ScenePreset.Decode(FixtureData());

    private static SavedStageLayout Layout(string name, IReadOnlyList<StageItem> items,
        StageBackground? background = null, StageLayout? layout = StageLayout.SideBySide, bool? locked = null) =>
        new(Guid.NewGuid(), name, new StageArrangement { Items = items, Background = background, Automatic = layout }, locked);

    private static StageItem Item(StageSourceKind kind, string key, string label, string? name = null) =>
        new(Guid.NewGuid(), kind, key, label, Name: name);

    private static void AssertDamaged(JsonNode preset) =>
        Assert.False(Assert.Throws<ScenePreset.ReadException>(() => ScenePreset.Decode(Encoding.UTF8.GetBytes(preset.ToJsonString()))).NewerVersion);

    [Fact]
    public void SharedFixtureAndCodingRoundTrip()
    {
        var preset = Fixture();
        Assert.Equal(["Opening", "Démo – free", "Grid"], preset.Scenes.Select(scene => scene.Name));
        Assert.Equal(["sideBySide", "free", "grid"], preset.Scenes.Select(scene => scene.Layout));
        Assert.True(preset.Scenes[1].Locked);
        Assert.Equal(preset.Images[0].Id, preset.Scenes[1].Background?.Image);
        Assert.Equal("png", preset.Images[0].Extension);
        Assert.Equal("Slides", preset.Scenes[1].Items[0].Name);
        byte[] encoded = preset.Encode();
        Assert.Equivalent(preset, ScenePreset.Decode(encoded), strict: true);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(FixtureData()), JsonNode.Parse(encoded)));
        Assert.Contains("Démo – free", Encoding.UTF8.GetString(encoded));

        var first = JsonNode.Parse(encoded)!["scenes"]![0]!.AsObject();
        Assert.False(first.ContainsKey("locked"));
        Assert.False(first.ContainsKey("background"));
        Assert.Equal(["source"], first["items"]![0]!.AsObject().Select(property => property.Key));
    }

    [Fact]
    public void ExplicitDefaultsAreAbsentInBuiltScenesAndEncodedFiles()
    {
        var preset = ScenePreset.Decode("""
            {"format":"mirror-wall-scenes","version":1,"phones":[],"windows":[],"images":[],
             "cameras":[{"id":"c","name":"Camera"}],
             "scenes":[{"name":"Demo","layout":"grid","locked":false,"items":[
               {"source":"c","turns":0,"hidden":false}, {"source":"c","turns":4,"hidden":false},
               {"source":"c","turns":-4,"hidden":false}
             ]}]}
            """u8);
        var scene = Assert.Single(preset.BuildScenes(new Dictionary<string, int>(), new Dictionary<int, string>(),
            new Dictionary<string, ScenePreset.ResolvedSource>(), new Dictionary<string, ScenePreset.ResolvedSource>(),
            new Dictionary<string, string>(), hostHasDefaultBackground: false));
        Assert.Null(scene.Locked);
        Assert.Equal(3, scene.Arrangement.Items.Count);
        Assert.All(scene.Arrangement.Items, item =>
        {
            Assert.Null(item.Turns);
            Assert.Null(item.Hidden);
        });

        var encoded = JsonNode.Parse(preset.Encode())!["scenes"]![0]!.AsObject();
        Assert.False(encoded.ContainsKey("locked"));
        Assert.All(encoded["items"]!.AsArray(), item => Assert.Equal(["source"], item!.AsObject().Select(property => property.Key)));
    }

    [Fact]
    public void DropsUnreferencedImagesAfterValidation()
    {
        var raw = JsonNode.Parse(FixtureData())!;
        var images = raw["images"]!.AsArray();
        var unused = images[0]!.DeepClone();
        unused["id"] = "unused";
        images.Add(unused);

        byte[] data = Encoding.UTF8.GetBytes(raw.ToJsonString());
        Assert.Equal("image-1", Assert.Single(ScenePreset.Decode(data).Images).Id);
        var preset = Fixture();
        var withUnused = preset with { Images = [.. preset.Images, new("unused", preset.Images[0].Data)] };
        var encoded = JsonNode.Parse(withUnused.Encode())!["images"]!.AsArray();
        Assert.Equal("image-1", Assert.Single(encoded)!["id"]!.GetValue<string>());
        Assert.False(Assert.Throws<ScenePreset.ReadException>(() => ScenePreset.Decode(data, image =>
        {
            if (image.Id == "unused") throw new ScenePreset.ReadException();
        })).NewerVersion);

        unused["data"] = Convert.ToBase64String("not a PNG or JPEG"u8);
        AssertDamaged(raw);
    }

    [Fact]
    public void ExportUsesPortableSourcesAndBakesInTheDefaultPicture()
    {
        var phone = Item(StageSourceKind.Phone, "1", "SECRET_PHONE_LABEL");
        var missingSlot = Item(StageSourceKind.Phone, "SECRET_SLOT_KEY", "SECRET_PHONE_NAME");
        var window = Item(StageSourceKind.Window, "SECRET_WINDOW_KEY", "SECRET_WINDOW_LABEL", "Slides");
        var camera = Item(StageSourceKind.Camera, "SECRET_CAMERA_DEVICE_ID", "SECRET_OWNER’s iPhone Camera", "Overhead");
        var parkedCamera = Item(StageSourceKind.Camera, "missing-camera:046d:085e:SERIAL123", "Logitech Brio", "Desk");
        var screen = Item(StageSourceKind.Window, "screen", "SECRET_DISPLAY_TITLE");
        var memory = new Dictionary<string, RememberedWindow>
        {
            [window.Key] = new() { Program = @"C:\SECRET_PATH\slides.exe", ProgramName = "Slides App", Titles = ["SECRET_WINDOW_TITLE"] },
            [screen.Key] = new() { Program = RememberedWindow.ScreenProgram, ProgramName = "Screen", Titles = ["SECRET_DISPLAY_TITLE"] },
        };
        var picture = Fixture().Images[0];
        var background = new StageBackground("#0B1F3A", "SECRET_IMAGE_FILE");
        var requested = new List<string>();
        var preset = ScenePreset.Export([
            Layout("Intro", [phone, window, camera, missingSlot, phone]),
            Layout("Demo", [camera, phone, window, screen, parkedCamera], background),
            Layout("Close", [], new StageBackground("#334455", "unreadable")),
        ], background, [new SlotConfig(1, "Mirror Wall 1 · SECRET_COMPUTER", "SECRET_LAST_PHONE")], memory, name =>
        {
            requested.Add(name);
            return name == "SECRET_IMAGE_FILE" ? picture.Data : null;
        });

        string json = Encoding.UTF8.GetString(preset.Encode());
        Assert.DoesNotContain("SECRET_", json);
        Assert.DoesNotContain("SERIAL123", json);
        Assert.Equal(["Phone 1", "Phone 2"], preset.Phones.Select(source => source.Name));
        Assert.Equal([new ScenePreset.Window("window-1", "Slides App", "slides.exe"),
            new ScenePreset.Window("window-2", "Screen", "<screen>")], preset.Windows);
        Assert.Equal(["iPhone Camera", "Logitech Brio"], preset.Cameras.Select(camera => camera.Name));
        Assert.Equal([null, "Slides", "Overhead", null], preset.Scenes[0].Items.Select(item => item.Name));
        Assert.Equal("Desk", preset.Scenes[1].Items[^1].Name);
        Assert.Equal(["phone-1", "window-1", "camera-1", "phone-2"], preset.Scenes[0].Items.Select(item => item.Source));
        Assert.Equal(["camera-1", "phone-1", "window-1", "window-2", "camera-2"], preset.Scenes[1].Items.Select(item => item.Source));
        Assert.Equal(["SECRET_IMAGE_FILE", "unreadable"], requested);
        Assert.Single(preset.Images);
        Assert.Equal(new ScenePreset.Background("#0B1F3A", "image-1"), preset.Scenes[0].Background);
        Assert.Equal(preset.Scenes[0].Background, preset.Scenes[1].Background);
        Assert.Equal(new ScenePreset.Background("#334455"), preset.Scenes[2].Background);
    }

    [Fact]
    public void BuiltInBackgroundsRoundTripByName()
    {
        var own = new StageBackground("#112233", "builtin:deep-slate-2");
        var shared = new StageBackground(Image: "builtin:" + new string('a', 64));
        var preset = ScenePreset.Export([Layout("Own", [], own), Layout("Shared", [])], shared, [],
            new Dictionary<string, RememberedWindow>(), name =>
            {
                Assert.Fail($"Unexpected image lookup: {name}");
                return null;
            });

        Assert.Empty(preset.Images);
        Assert.Equal([new ScenePreset.Background(own.Color, own.Image), new ScenePreset.Background(Image: shared.Image)],
            preset.Scenes.Select(scene => scene.Background));
        var decoded = ScenePreset.Decode(preset.Encode());
        Assert.Empty(decoded.Images);
        var scenes = decoded.BuildScenes(new Dictionary<string, int>(), new Dictionary<int, string>(),
            new Dictionary<string, ScenePreset.ResolvedSource>(), new Dictionary<string, ScenePreset.ResolvedSource>(),
            new Dictionary<string, string>(), hostHasDefaultBackground: true);
        Assert.Equal([own, shared], scenes.Select(scene => scene.Arrangement.Background));
    }

    [Fact]
    public void EveryBuiltInBackgroundSurvivesExportAndImport()
    {
        var images = StageBuiltInBackgrounds.Choices.Select(choice => choice.Image).ToArray();
        var preset = ScenePreset.Export(images.Select(image => Layout(image, [], new StageBackground(Image: image))).ToArray(), null, [],
            new Dictionary<string, RememberedWindow>(), _ => null);
        var scenes = ScenePreset.Decode(preset.Encode()).BuildScenes(new Dictionary<string, int>(), new Dictionary<int, string>(),
            new Dictionary<string, ScenePreset.ResolvedSource>(), new Dictionary<string, ScenePreset.ResolvedSource>(),
            new Dictionary<string, string>(), hostHasDefaultBackground: false);
        Assert.Equal(images, scenes.Select(scene => scene.Arrangement.Background?.Image));
        Assert.All(images, image => Assert.NotNull(StageBuiltInBackgrounds.Slug(image)));
    }

    [Fact]
    public void MalformedBuiltInBackgroundsAreOmittedOnExportAndRejectedOnRead()
    {
        string[] names = ["builtin:", "builtin:../x", "builtin:Slate", "builtin:é", "builtin:\u0301", "builtin:slate\n",
            "builtin:" + new string('a', 65)];
        var fixture = JsonNode.Parse(FixtureData())!;
        foreach (string name in names)
        {
            var own = new StageBackground("#112233", name);
            var preset = ScenePreset.Export([Layout("Own", [], own), Layout("Shared", [])], new StageBackground(Image: name), [],
                new Dictionary<string, RememberedWindow>(), image =>
                {
                    Assert.Fail($"Unexpected image lookup: {image}");
                    return null;
                });
            Assert.Empty(preset.Images);
            Assert.Equal([new ScenePreset.Background(own.Color), null], preset.Scenes.Select(scene => scene.Background));

            fixture["scenes"]![0]!["background"] = new JsonObject { ["image"] = name };
            AssertDamaged(fixture);
        }
    }

    [Fact]
    public void ExportFallbackWindowNamesAndUniquePhoneRoles()
    {
        var items = new List<StageItem>
        {
            Item(StageSourceKind.Window, "bundle", "SECRET"),
            Item(StageSourceKind.Window, "app", "SECRET"),
            Item(StageSourceKind.Window, "path", "SECRET"),
            Item(StageSourceKind.Window, "missing", "SECRET"),
            Item(StageSourceKind.Phone, "1", "SECRET", "Host"),
            Item(StageSourceKind.Phone, "2", "SECRET"),
            Item(StageSourceKind.Phone, "3", "SECRET", new string('X', 100)),
            Item(StageSourceKind.Phone, "4", "SECRET", new string('x', 100)),
            Item(StageSourceKind.Phone, "5", "SECRET", "Old role"),
        };
        var memory = new Dictionary<string, RememberedWindow>
        {
            ["bundle"] = new() { Program = "com.example.Podcast" },
            ["app"] = new() { Program = "Podcast Studio" },
            ["path"] = new() { Program = "/SECRET/studio" },
        };
        var preset = ScenePreset.Export([Layout("Stage", items)], null,
            [new SlotConfig(1, "Mirror Wall 1"), new SlotConfig(2, "host"), new SlotConfig(5, "Renamed Slot")], memory, _ => null);
        Assert.Equal(["Window", "Podcast Studio", "Window", "Window"], preset.Windows.Select(window => window.App));
        Assert.Equal(["com.example.Podcast", "Podcast Studio", "studio", null], preset.Windows.Select(window => window.Program));
        Assert.Equal(["Host", "host 2", new string('X', 100), new string('x', 98) + " 2", "Renamed Slot"],
            preset.Phones.Select(phone => phone.Name));
        Assert.DoesNotContain("SECRET", Encoding.UTF8.GetString(preset.Encode()));
    }

    [Theory]
    [InlineData("""{"format":"mirror-wall-scenes","version":2,"scenes":"future schema"}""", true)]
    [InlineData("""{"format":"unrelated","version":2}""", false)]
    [InlineData("""{"format":"mirror-wall-scenes","version":1,"scenes":"bad schema"}""", false)]
    [InlineData("""{"format":"mirror-wall-scenes","version":0}""", false)]
    [InlineData("""{"format":"mirror-wall-scenes","version":"2"}""", false)]
    [InlineData("broken json", false)]
    public void HeaderIsCheckedBeforeTheRestOfTheFile(string json, bool newerVersion) =>
        Assert.Equal(newerVersion, Assert.Throws<ScenePreset.ReadException>(() => ScenePreset.Decode(Encoding.UTF8.GetBytes(json))).NewerVersion);

    [Fact]
    public void RejectsBadReferencesIdsAndImages()
    {
        var malformed = new Action<JsonNode>[]
        {
            preset => preset["scenes"]![0]!["items"]![0]!["source"] = "unknown",
            preset => preset["scenes"]![0]!["background"] = new JsonObject { ["image"] = "phone-1" },
            preset => preset["windows"]![0]!["id"] = "phone-1",
            preset => preset["images"]![0]!["id"] = "",
            preset => preset["scenes"]![0]!["items"]!.AsArray().Add(preset["scenes"]![0]!["items"]![0]!.DeepClone()),
            preset => preset["images"]![0]!["data"] = Convert.ToBase64String("not a PNG or JPEG"u8.ToArray()),
            preset => preset["images"]![0]!["data"] = "%%%%",
            preset => preset["scenes"]![0]!["layout"] = "diagonal",
            preset => preset["phones"]!.AsArray().Add((JsonNode?)null),
            preset => preset["images"]![0]!["data"] = null,
            preset => preset["scenes"]![0]!["items"] = null,
        };
        foreach (var change in malformed)
        {
            var fixture = JsonNode.Parse(FixtureData())!;
            change(fixture);
            AssertDamaged(fixture);
        }
        foreach (string id in new[] { "builtin:deep-slate", "builtin:" })
        {
            var fixture = JsonNode.Parse(FixtureData())!;
            fixture["images"]![0]!["id"] = id;
            fixture["scenes"]![1]!["background"]!["image"] = id;
            AssertDamaged(fixture);
        }
    }

    [Fact]
    public void Limits()
    {
        var fixture = Fixture();
        var empty = fixture with { Scenes = [] };
        Assert.Throws<ScenePreset.ReadException>(() => empty.Encode());
        var maximum = fixture with { Scenes = Enumerable.Repeat(fixture.Scenes[0], 100).ToArray() };
        Assert.Equal(100, ScenePreset.Decode(maximum.Encode()).Scenes.Count);

        var raw = JsonNode.Parse(FixtureData())!;
        var scene = raw["scenes"]![0]!;
        scene["items"] = new JsonArray(Enumerable.Range(0, 101).Select(_ => (JsonNode)new JsonObject { ["source"] = "camera-1" }).ToArray());
        AssertDamaged(raw);

        foreach (string field in new[] { "scenes", "phones", "windows", "cameras", "images" })
        {
            raw = JsonNode.Parse(FixtureData())!;
            var entries = raw[field]!.AsArray();
            var template = entries[0]!.DeepClone();
            entries.Clear();
            for (int index = 0; index < 101; index++)
            {
                var entry = template.DeepClone();
                if (field != "scenes") entry["id"] = field + index;
                entries.Add(entry);
            }
            AssertDamaged(raw);
        }
    }

    [Fact]
    public void TidiesNamesFramesTurnsAndColor()
    {
        string name = new('é', 110);
        var preset = ScenePreset.Decode(Encoding.UTF8.GetBytes($$$"""
            {"format":"mirror-wall-scenes","version":1,"unknown":true,
             "phones":[{"id":"p","name":"  "}],"windows":[{"id":"w","app":" "}],
             "cameras":[{"id":"c","name":"\t"}],"images":[],
             "scenes":[{"name":"  ","layout":"free","background":{"color":"blue"},"items":[
               {"source":"p","frame":{"x":-1e300,"y":1e300,"width":1e300,"height":0.001},"turns":-5},
               {"source":"w","name":"  Main\n\r\t  Slides\u0000  ","frame":{"x":0,"y":0,"width":"NaN","height":1},"turns":5},
               {"source":"c","name":"{{{name}}}","frame":{"x":0,"y":0,"width":1,"height":0}},
               {"source":"w","frame":{"x":1e999,"y":0,"width":1,"height":1}}
             ]}]}
            """));
        Assert.Equal("Phone 1", Assert.Single(preset.Phones).Name);
        Assert.Equal("Window", Assert.Single(preset.Windows).App);
        Assert.Equal("Camera", Assert.Single(preset.Cameras).Name);
        var scene = Assert.Single(preset.Scenes);
        Assert.Equal("Scene 1", scene.Name);
        Assert.Null(scene.Background);
        Assert.Equal(new ScenePreset.Frame(0, 0.98, 1, 0.02), scene.Items[0].Frame);
        Assert.Equal(3, scene.Items[0].Turns);
        Assert.Equal("Main Slides", scene.Items[1].Name);
        Assert.Null(scene.Items[1].Frame);
        Assert.Equal(1, scene.Items[1].Turns);
        Assert.Equal(100, scene.Items[2].Name?.Length);
        Assert.Null(scene.Items[2].Frame);
        Assert.Null(scene.Items[3].Frame);
    }

    [Fact]
    public void SuggestionsReserveCustomSlotsBeforeFillingInOrder()
    {
        var preset = new ScenePreset
        {
            Phones = [new("first", "First"), new("host", "hOsT"), new("second", "Second"), new("new", "New"), new("skip", "Skip")],
        };
        var suggestions = preset.Suggest([new(3, "Mirror Wall 3"), new(2, "Host"), new(4, "Mirror Wall 4 · Mac")], 1, [], []);
        Assert.Equal(new ScenePreset.PhoneChoice(3), suggestions.Phones["first"]);
        Assert.Equal(new ScenePreset.PhoneChoice(2), suggestions.Phones["host"]);
        Assert.Equal(new ScenePreset.PhoneChoice(4), suggestions.Phones["second"]);
        Assert.Equal(new ScenePreset.PhoneChoice(null, NewSlot: true), suggestions.Phones["new"]);
        Assert.Equal(ScenePreset.PhoneChoice.Skip, suggestions.Phones["skip"]);
    }

    [Fact]
    public void SuggestionsPreferProgramAndFallBackToUnambiguousAppNames()
    {
        var preset = new ScenePreset
        {
            Windows = [
                new("fallingBackToChrome", "Chrome", "chrome.exe"), new("byProgram", "Different App Name", "COM.GOOGLE.CHROME"),
                new("byApp", "slides", "Slides.exe"), new("ambiguous", "Notes", "com.apple.Notes"), new("ambiguousApp", "Notes"),
                new("screen", "Screen", "<screen>"), new("screenByApp", "Screen"), new("byExe", "Different name", "edge.exe"),
            ],
            Cameras = [new("camera", "iPhone Camera"), new("shared", "Pat's iPhone Camera")],
        };
        var suggestions = preset.Suggest([], 0, [
            (new WindowCandidate("c", "com.google.Chrome", "Docs"), "Chrome"), (new WindowCandidate("s", "com.example.Slides", "Deck"), "Slides"),
            (new WindowCandidate("n1", "com.apple.Notes", "One"), "Notes"), (new WindowCandidate("n2", "com.apple.Notes", "Two"), "Notes"),
            (new WindowCandidate("display", "<screen>", "Display"), "Screen"), (new WindowCandidate("e", "EDGE.EXE", "Inbox"), "Edge"),
        ], [new("device-id", "Alex’s IPHONE CAMERA")]);
        Assert.Equal(3, suggestions.Windows.Count);
        Assert.Equal("c", suggestions.Windows["byProgram"]);
        Assert.Equal("s", suggestions.Windows["byApp"]);
        Assert.Equal("e", suggestions.Windows["byExe"]);
        Assert.Equal(2, suggestions.Cameras.Count);
        Assert.Equal("device-id", suggestions.Cameras["camera"]);
        Assert.Equal("device-id", suggestions.Cameras["shared"]);
    }

    [Fact]
    public void CameraSuggestionsReserveSavedNamesThenUseUnusedOwnNameMatches()
    {
        var preset = new ScenePreset
        {
            Cameras = [
                new("first", "Logitech Brio"), new("second", "Logitech Brio"), new("named", "Other brand"),
                new("shared", "Logitech Brio"), new("unmatched", "Desk"),
            ],
            Scenes = [new("Demo", "grid", [new("named", "dEsK")])],
        };
        var devices = new ScenePreset.CameraOption[]
        {
            new("left", "Logitech Brio", "Desk"), new("right", "Logitech Brio"), new("extra", "Logitech Brio"),
        };

        var suggestions = preset.Suggest([], 0, [], devices);
        Assert.Equal(4, suggestions.Cameras.Count);
        Assert.Equal("right", suggestions.Cameras["first"]);
        Assert.Equal("extra", suggestions.Cameras["second"]);
        Assert.Equal("left", suggestions.Cameras["named"]);
        Assert.Equal("left", suggestions.Cameras["shared"]);
        Assert.Equal(["Desk", "Logitech Brio", "Logitech Brio 2"], ScenePreset.CameraChoiceNames(devices));
    }

    [Fact]
    public void ImportedMappedCamerasUseLocalNamesAndDeferredCamerasKeepFileNames()
    {
        var preset = new ScenePreset
        {
            Cameras = [new("named", "Brio"), new("unnamed", "Brio"), new("deferred", "Brio")],
            Scenes = [new("Demo", "grid", [new("named", "From file"), new("unnamed", "From file"), new("deferred", "From file")])],
        };
        var scenes = preset.BuildScenes(new Dictionary<string, int>(), new Dictionary<int, string>(),
            new Dictionary<string, ScenePreset.ResolvedSource>(), new Dictionary<string, ScenePreset.ResolvedSource>
            {
                ["named"] = new("device1", "Local Brio", "Local name"),
                ["unnamed"] = new("device2", "Another Brio"),
            }, new Dictionary<string, string>(), hostHasDefaultBackground: false);

        var items = Assert.Single(scenes).Arrangement.Items;
        Assert.Equal(["Local name", null, "From file"], items.Select(item => item.Name));
        Assert.Equal(["Local Brio", "Another Brio", "Brio"], items.Select(item => item.Label));
        Assert.StartsWith(ScenePreset.UnassignedPrefix, items[2].Key);
    }

    [Fact]
    public void BuildSkipsMissingPhonesDeduplicatesSlotsAndNamesDeferredSources()
    {
        var preset = new ScenePreset
        {
            Phones = [new("p1", "Lead"), new("p2", "Guest"), new("p3", "Skip")],
            Windows = [new("w1", "Slides"), new("w2", "Notes")],
            Cameras = [new("c1", "Brio")],
            Scenes = [
                new("Demo", "free", [new("p1"), new("p2"), new("p3"), new("w1"), new("w2", "Cue Notes"), new("c1")]),
                new("Again", "grid", [new("w1"), new("c1")]),
            ],
        };
        IReadOnlyList<SavedStageLayout> Build() => preset.BuildScenes(new Dictionary<string, int> { ["p1"] = 2, ["p2"] = 2 },
            new Dictionary<int, string> { [2] = "Slot Two" }, new Dictionary<string, ScenePreset.ResolvedSource>(),
            new Dictionary<string, ScenePreset.ResolvedSource>(), new Dictionary<string, string>(), hostHasDefaultBackground: true);

        var scenes = Build();
        var scene = scenes[0];
        var items = scene.Arrangement.Items;
        Assert.Equal("2", items[0].Key);
        foreach (var item in items.Skip(1))
        {
            Assert.StartsWith(ScenePreset.UnassignedPrefix, item.Key);
            Assert.True(Guid.TryParse(item.Key[ScenePreset.UnassignedPrefix.Length..], out _));
        }
        Assert.Equal(items.Count, items.Select(item => item.Key).Distinct().Count());
        Assert.Equal([items[1].Key, items[3].Key], scenes[1].Arrangement.Items.Select(item => item.Key));
        Assert.Equal(["Slot Two", "Slides", "Notes", "Brio"], items.Select(item => item.Label));
        Assert.Equal(["Lead", null, "Cue Notes", null], items.Select(item => item.Name));
        Assert.Equal(items.Select((_, index) => (StageRect?)Stage.DefaultFrame(index)), items.Select(item => item.Frame));
        Assert.Equal(new StageBackground("#000000"), scene.Arrangement.Background);
        var another = Build()[0];
        Assert.NotEqual(scene.Id, another.Id);
        Assert.Empty(items.Select(item => item.Id).Intersect(another.Arrangement.Items.Select(item => item.Id)));
    }

    [Fact]
    public void ExportPreservesTheAppOfAnUnassignedWindow()
    {
        var deferred = Item(StageSourceKind.Window, ScenePreset.UnassignedPrefix + Guid.NewGuid(), "Safari", "Slides");
        var ordinary = Item(StageSourceKind.Window, "ordinary", "PRIVATE_TITLE");
        var preset = ScenePreset.Export([Layout("Demo", [deferred, ordinary])], null, [], new Dictionary<string, RememberedWindow>(), _ => null);
        Assert.Equal(["Safari", "Window"], preset.Windows.Select(window => window.App));
        Assert.Equal(["Slides", null], preset.Scenes[0].Items.Select(item => item.Name));
        string json = Encoding.UTF8.GetString(preset.Encode());
        Assert.DoesNotContain(deferred.Key, json);
        Assert.DoesNotContain(ordinary.Label, json);
    }

    [Fact]
    public void FillingAWindowUpdatesLockedScenesAndSkipsScenesAlreadyUsingThatKey()
    {
        string key = ScenePreset.UnassignedPrefix + Guid.NewGuid();
        var item = Item(StageSourceKind.Window, key, "Safari", "Slides") with { Frame = Stage.DefaultFrame(0), Turns = 3, Hidden = true };
        var otherKind = Item(StageSourceKind.Camera, key, "Brio");
        var otherWindow = Item(StageSourceKind.Window, key + "-other", "Safari");
        var picked = Item(StageSourceKind.Window, "Safari – Deck", "Safari – Deck");
        var current = Layout("Current", [item, otherKind, otherWindow], new StageBackground("#112233"), layout: null, locked: true);
        var another = Layout("Another", [item]);
        var duplicate = Layout("Already has it", [item, picked], locked: true);
        var model = new StageModel(current.Arrangement, [current, another, duplicate], current.Id, null);

        Assert.Equal(key, model.ChangeSource(item.Id, picked.Key, picked.Label));

        var filled = item with { Key = picked.Key, Label = picked.Label };
        var expected = current.Arrangement with { Items = [filled, otherKind, otherWindow] };
        Assert.Equal(expected, model.Arrangement);
        Assert.Equal(current with { Arrangement = expected }, model.Scenes[0]);
        Assert.Equal(another with { Arrangement = another.Arrangement with { Items = [filled] } }, model.Scenes[1]);
        Assert.Equal(duplicate, model.Scenes[2]);
        Assert.False(model.DiffersFromLockedScene);

        model.ChangeSource(item.Id, "new", "Another Window");
        Assert.True(model.DiffersFromLockedScene);
        Assert.Equal(filled, model.Scenes[0].Arrangement.Items[0]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Local name")]
    public void FillingACameraAllowsAnotherItemToUseTheSameDevice(string? name)
    {
        var deferred = Item(StageSourceKind.Camera, ScenePreset.UnassignedPrefix + Guid.NewGuid(), "Brio", "Overhead");
        var live = Item(StageSourceKind.Camera, "device", "Logitech Brio", name);
        var current = Layout("Both views", [deferred, live], locked: true);
        var other = Layout("Other", [deferred], locked: true);
        var model = new StageModel(current.Arrangement, [current, other], current.Id, null);

        model.ChangeSource(deferred.Id, live.Key, live.Label);

        var filled = deferred with { Key = live.Key, Label = live.Label, Name = name };
        Assert.Equal([filled, live], model.Arrangement.Items);
        Assert.Equal(model.Arrangement, model.Scenes[0].Arrangement);
        Assert.Equal(filled, Assert.Single(model.Scenes[1].Arrangement.Items));
        Assert.All(model.Scenes, scene => Assert.True(scene.IsLocked));
        Assert.False(model.DiffersFromLockedScene);
    }

    [Fact]
    public void UnassignedCameraNamesStayOnItemsThroughMigrationAndRename()
    {
        var deferred = Item(StageSourceKind.Camera, ScenePreset.UnassignedPrefix + Guid.NewGuid(), "Brio", "From file");
        var current = Layout("Current", [deferred]);
        var other = Layout("Other", [deferred with { Id = Guid.NewGuid(), Name = null }], locked: true);
        var model = new StageModel(current.Arrangement, [current, other], current.Id, null);

        Assert.Empty(model.CameraNames);
        Assert.Equal("From file", Assert.Single(model.Arrangement.Items).Name);
        Assert.Null(Assert.Single(model.Scenes[1].Arrangement.Items).Name);

        model.RenameItem(deferred.Id, "  Later angle  ");

        Assert.Empty(model.CameraNames);
        Assert.Equal("Later angle", Assert.Single(model.Arrangement.Items).Name);
        Assert.All(model.Scenes, scene => Assert.Equal("Later angle", Assert.Single(scene.Arrangement.Items).Name));
    }

    [Fact]
    public void RemapRowNamesUseFirstGivenNamesAndNumberDuplicatesPerSection()
    {
        var preset = new ScenePreset
        {
            Windows = [new("w1", "Safari"), new("w2", "Safari"), new("w3", "Keynote"), new("w4", "Preview")],
            Cameras = [new("c1", "Brio"), new("c2", "Brio"), new("c3", "FaceTime")],
            Scenes = [
                new("First", "grid", [new("w3"), new("w3", "Slides"), new("w4", "Slides"), new("c3", "Slides")]),
                new("Second", "stacked", [new("w3", "Newer slide name"), new("c3", "Newer camera name")]),
            ],
        };
        var (windows, cameras) = preset.RemapRowNames();
        Assert.Equal(["w1", "w2", "w3", "w4"], windows.Select(row => row.Id));
        Assert.Equal(["Safari", "Safari 2", "Slides", "Slides 2"], windows.Select(row => row.Title));
        Assert.Equal(["Safari", "Safari", "Keynote", "Preview"], windows.Select(row => row.ToolTip));
        Assert.Equal(["c1", "c2", "c3"], cameras.Select(row => row.Id));
        Assert.Equal(["Brio", "Brio 2", "Slides"], cameras.Select(row => row.Title));
        Assert.Equal(["Brio", "Brio", "FaceTime"], cameras.Select(row => row.ToolTip));
    }

    [Fact]
    public void ExportAndIdentityImportPreserveStageDetails()
    {
        var frame = new StageRect(0.1, 0.2, 0.4, 0.7);
        var items = new StageItem[]
        {
            Item(StageSourceKind.Phone, "1", "Mirror Wall 1", "Presenter") with { Frame = frame, Turns = 2 },
            Item(StageSourceKind.Window, "Deck", "Deck", "Slides") with { Frame = frame, Turns = 1, Hidden = true },
            Item(StageSourceKind.Camera, "Camera ID", "Brio", "Overhead") with { Frame = frame, Turns = 3 },
        };
        var original = Layout("Live", items, new StageBackground("#112233"), layout: null, locked: true);
        var exported = ScenePreset.Export([original], null, [new SlotConfig(1, "Mirror Wall 1")],
            new Dictionary<string, RememberedWindow> { ["Deck"] = new() { Program = "com.example.Deck", ProgramName = "Deck" } }, _ => null);
        var preset = ScenePreset.Decode(exported.Encode());
        var imported = Assert.Single(preset.BuildScenes(new Dictionary<string, int> { ["phone-1"] = 1 },
            new Dictionary<int, string> { [1] = "Mirror Wall 1" },
            new Dictionary<string, ScenePreset.ResolvedSource> { ["window-1"] = new("Deck", "Deck") },
            new Dictionary<string, ScenePreset.ResolvedSource> { ["camera-1"] = new("Camera ID", "Brio", "Overhead") },
            new Dictionary<string, string>(), hostHasDefaultBackground: true));

        Assert.NotEqual(original.Id, imported.Id);
        Assert.Equal(original.Name, imported.Name);
        Assert.Equal(original.Locked, imported.Locked);
        Assert.Equal(original.Arrangement.Automatic, imported.Arrangement.Automatic);
        Assert.Equal(original.Arrangement.Background, imported.Arrangement.Background);
        Assert.Equal(items.Length, imported.Arrangement.Items.Count);
        foreach (var (before, after) in items.Zip(imported.Arrangement.Items))
        {
            Assert.NotEqual(before.Id, after.Id);
            Assert.Equal(before, after with { Id = before.Id });
        }
    }

    [Fact]
    public void AppendKeepsCurrentStageAndNotifiesOnceWithAllScenes()
    {
        var phone = Item(StageSourceKind.Phone, "1", "Phone");
        var current = Layout("Demo", [phone]);
        var model = new StageModel(current.Arrangement, [current], current.Id, null);
        model.ToggleEditing();
        model.Select(phone.Id);
        var arrangement = model.Arrangement;
        int changed = 0, saved = 0;
        model.Changed += () => changed++;
        model.StateChanged += () =>
        {
            saved++;
            var scenes = model.Scenes.Select(scene => new StreamDeckScene(scene.Id, scene.Name)).ToArray();
            using var message = JsonDocument.Parse(StreamDeckProtocol.State(new StreamDeckState(scenes, model.CurrentSceneId, true, [])));
            Assert.Equal(current.Id, message.RootElement.GetProperty("current").GetGuid());
            Assert.Equal(["Demo", "Demo 2", "Demo 3"],
                message.RootElement.GetProperty("scenes").EnumerateArray().Select(scene => scene.GetProperty("name").GetString()));
        };

        model.AppendScenes([Layout("Demo", [], locked: true), Layout("Demo", [])]);

        Assert.Equal(1, saved);
        Assert.Equal(1, changed);
        Assert.Same(arrangement, model.Arrangement);
        Assert.Equal(current.Id, model.CurrentSceneId);
        Assert.Equal(phone.Id, model.SelectedId);
        Assert.True(model.IsEditing);
        Assert.Equal(current, model.Scenes[0]);
        Assert.True(model.Scenes[1].IsLocked);
    }

    [Fact]
    public void SyncClearsTheImportedRoleWhenAnExistingOrParkedSlotIsRenamed()
    {
        var phone = Item(StageSourceKind.Phone, "1", "Original Slot", "Presenter");
        var host = new PhoneHost(new StagePhoneInfo("1", "Original Slot", true));
        var model = new StageModel(new StageArrangement { Items = [phone] }, [], null, null);
        model.Attach(host);
        Assert.Equal(phone, Assert.Single(model.Arrangement.Items));

        host.Phone = host.Phone with { Name = "New Slot" };
        model.Sync();
        Assert.Equal(phone with { Label = "New Slot", Name = null }, Assert.Single(model.Arrangement.Items));

        model.RenameItem(phone.Id, "New Role");
        host.Phone = host.Phone with { OnStage = false };
        model.Sync();
        host.Phone = host.Phone with { Name = "Mirror Wall 1", OnStage = true };
        model.Sync();
        Assert.Equal(phone with { Label = "Mirror Wall 1", Name = null }, Assert.Single(model.Arrangement.Items));
    }

    private sealed class PhoneHost(StagePhoneInfo phone) : IStageHost
    {
        public StagePhoneInfo Phone { get; set; } = phone;
        public IReadOnlyList<StagePhoneInfo> Phones => [Phone];
        public void SetPhoneOnStage(string key, bool on) => Phone = Phone with { OnStage = on };
        public StagePictureSize? PictureOf(StageItem item) => null;
    }
}
