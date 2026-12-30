import Foundation
import MirrorCore
import XCTest

final class ScenePresetTests: XCTestCase {
    private func fixtureData() throws -> Data {
        let url = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("Fixtures/demo.mirrorwallscenes")
        return try Data(contentsOf: url)
    }

    private func fixtureObject() throws -> [String: Any] {
        try XCTUnwrap(JSONSerialization.jsonObject(with: fixtureData()) as? [String: Any])
    }

    private func assertDamaged(_ preset: ScenePreset, file: StaticString = #filePath, line: UInt = #line) throws {
        let data = try JSONEncoder().encode(preset)
        XCTAssertThrowsError(try ScenePreset.decode(data), file: file, line: line) {
            XCTAssertEqual($0 as? ScenePreset.ReadError, .damaged, file: file, line: line)
        }
    }

    func testSharedFixtureAndCodingRoundTrip() throws {
        let preset = try ScenePreset.decode(fixtureData())
        XCTAssertEqual(preset.scenes.map(\.name), ["Opening", "Démo – free", "Grid"])
        XCTAssertEqual(preset.scenes.map(\.layout), [.sideBySide, .free, .grid])
        XCTAssertEqual(preset.scenes[1].locked, true)
        XCTAssertEqual(preset.scenes[1].background?.image, preset.images.first?.id)
        XCTAssertEqual(preset.images.first?.fileExtension, "png")
        XCTAssertEqual(preset.scenes[1].items[0].name, "Slides")
        XCTAssertEqual(try ScenePreset.decode(preset.encode()), preset)

        let json = try XCTUnwrap(JSONSerialization.jsonObject(with: preset.encode()) as? [String: Any])
        let scenes = try XCTUnwrap(json["scenes"] as? [[String: Any]])
        XCTAssertNil(scenes[0]["locked"])
        XCTAssertNil(scenes[0]["background"])
        let items = try XCTUnwrap(scenes[0]["items"] as? [[String: Any]])
        XCTAssertEqual(Set(items[0].keys), ["source"])
    }

    func testExplicitDefaultsAreAbsentInBuiltScenesAndEncodedFiles() throws {
        let data = Data("""
            {"format":"mirror-wall-scenes","version":1,"phones":[],"windows":[],"images":[],
             "cameras":[{"id":"c","name":"Camera"}],
             "scenes":[{"name":"Demo","layout":"grid","locked":false,"items":[
               {"source":"c","turns":0,"hidden":false}, {"source":"c","turns":4,"hidden":false},
               {"source":"c","turns":-4,"hidden":false}
             ]}]}
            """.utf8)
        let preset = try ScenePreset.decode(data)
        let built = preset.buildScenes(phones: [:], slotNames: [:], windows: [:], cameras: [:],
                                       images: [:], hostHasDefaultBackground: false)
        let scene = try XCTUnwrap(built.first)
        XCTAssertNil(scene.locked)
        XCTAssertEqual(scene.arrangement.items.count, 3)
        for item in scene.arrangement.items {
            XCTAssertNil(item.turns)
            XCTAssertNil(item.hidden)
        }

        let json = try XCTUnwrap(JSONSerialization.jsonObject(with: preset.encode()) as? [String: Any])
        let scenes = try XCTUnwrap(json["scenes"] as? [[String: Any]])
        XCTAssertNil(scenes[0]["locked"])
        let items = try XCTUnwrap(scenes[0]["items"] as? [[String: Any]])
        XCTAssertEqual(items.map { Set($0.keys) }, Array(repeating: ["source"], count: 3))
    }

    func testDropsUnreferencedImagesAfterValidation() throws {
        var preset = try ScenePreset.decode(fixtureData())
        let referenced = try XCTUnwrap(preset.images.first)
        preset.images.append(.init(id: "unused", data: referenced.data))

        let data = try JSONEncoder().encode(preset)
        XCTAssertEqual(try ScenePreset.decode(data).images, [referenced])
        let json = try XCTUnwrap(JSONSerialization.jsonObject(with: preset.encode()) as? [String: Any])
        let images = try XCTUnwrap(json["images"] as? [[String: Any]])
        XCTAssertEqual(images.compactMap { $0["id"] as? String }, [referenced.id])
        XCTAssertThrowsError(try ScenePreset.decode(data, validateImage: { $0.id != "unused" })) {
            XCTAssertEqual($0 as? ScenePreset.ReadError, .damaged)
        }

        preset.images[1].data = Data("not a PNG or JPEG".utf8)
        try assertDamaged(preset)
    }

    func testExportUsesPortableSourcesAndBakesInTheDefaultPicture() throws {
        let phone = StageItem(kind: .phone, key: "1", label: "SECRET_PHONE_LABEL")
        let missingSlot = StageItem(kind: .phone, key: "SECRET_SLOT_KEY", label: "SECRET_PHONE_NAME")
        let window = StageItem(kind: .window, key: "SECRET_WINDOW_KEY", label: "SECRET_WINDOW_LABEL", name: "Slides")
        let camera = StageItem(kind: .camera, key: "SECRET_CAMERA_DEVICE_ID", label: "SECRET_OWNER’s iPhone Camera", name: "Overhead")
        let parkedCamera = StageItem(kind: .camera, key: "missing-camera:046d:085e:SERIAL123", label: "Logitech Brio", name: "Desk")
        let slots = [SlotConfig(id: 1, name: "Mirror Wall 1 · SECRET_COMPUTER", lastPhoneName: "SECRET_LAST_PHONE")]
        let memory = ["SECRET_WINDOW_KEY": RememberedWindow(program: #"C:\SECRET_PATH\slides.exe"#,
                                                            programName: "Slides App", titles: ["SECRET_WINDOW_TITLE"])]
        let image = try XCTUnwrap(ScenePreset.decode(fixtureData()).images.first)
        let defaultBackground = StageBackground(color: "#0B1F3A", image: "SECRET_IMAGE_FILE")
        let scenes = [
            SavedStageLayout(name: "Intro", arrangement: StageArrangement(items: [phone, window, camera, missingSlot])),
            SavedStageLayout(name: "Demo", arrangement: StageArrangement(items: [camera, phone, window, parkedCamera], background: defaultBackground)),
            SavedStageLayout(name: "Close", arrangement: StageArrangement(background: StageBackground(color: "#334455", image: "unreadable")))
        ]
        var requestedPictures: [String] = []
        let preset = ScenePreset.export(scenes: scenes, defaultBackground: defaultBackground, slots: slots, windowMemory: memory) {
            requestedPictures.append($0)
            return $0 == "SECRET_IMAGE_FILE" ? image.data : nil
        }
        let data = try preset.encode()
        let json = String(decoding: data, as: UTF8.self)
        XCTAssertFalse(json.contains("SECRET_"))
        XCTAssertFalse(json.contains("SERIAL123"))
        XCTAssertEqual(preset.phones.map(\.name), ["Phone 1", "Phone 2"])
        XCTAssertEqual(preset.windows, [.init(id: "window-1", app: "Slides App", program: "slides.exe")])
        XCTAssertEqual(preset.cameras.map(\.name), ["iPhone Camera", "Logitech Brio"])
        XCTAssertEqual(preset.scenes[0].items.map(\.name), [nil, "Slides", "Overhead", nil])
        XCTAssertEqual(preset.scenes[1].items.last?.name, "Desk")
        XCTAssertEqual(Array(preset.scenes[1].items.map(\.source)), ["camera-1", "phone-1", "window-1", "camera-2"])
        XCTAssertEqual(Array(preset.scenes[0].items.prefix(3).map(\.source)), ["phone-1", "window-1", "camera-1"])
        XCTAssertEqual(requestedPictures, ["SECRET_IMAGE_FILE", "unreadable"])
        XCTAssertEqual(preset.images.count, 1)
        XCTAssertEqual(preset.scenes[0].background, .init(color: "#0B1F3A", image: "image-1"))
        XCTAssertEqual(preset.scenes[1].background, preset.scenes[0].background)
        XCTAssertEqual(preset.scenes[2].background, .init(color: "#334455"))
    }

    func testBuiltInBackgroundsRoundTripByName() throws {
        let own = StageBackground(color: "#112233", image: "builtin:deep-slate-2")
        let shared = StageBackground(image: "builtin:" + String(repeating: "a", count: 64))
        let preset = ScenePreset.export(scenes: [
            .init(name: "Own", arrangement: .init(background: own)),
            .init(name: "Shared", arrangement: .init())
        ], defaultBackground: shared, slots: [], windowMemory: [:]) {
            XCTFail("Unexpected image lookup: \($0)")
            return nil
        }

        XCTAssertTrue(preset.images.isEmpty)
        XCTAssertEqual(preset.scenes.map(\.background), [.init(color: own.color, image: own.image), .init(image: shared.image)])
        let decoded = try ScenePreset.decode(preset.encode())
        XCTAssertEqual(decoded, preset)
        let scenes = decoded.buildScenes(phones: [:], slotNames: [:], windows: [:], cameras: [:],
                                         images: [:], hostHasDefaultBackground: true)
        XCTAssertEqual(scenes.map(\.arrangement.background), [own, shared])
    }

    func testEveryBuiltInBackgroundSurvivesExportAndImport() throws {
        let images = StageBuiltInBackgrounds.choices.map(\.image)
        let preset = ScenePreset.export(scenes: images.map { .init(name: $0, arrangement: .init(background: .init(image: $0))) },
                                        defaultBackground: nil, slots: [], windowMemory: [:]) { _ in nil }
        let scenes = try ScenePreset.decode(preset.encode()).buildScenes(phones: [:], slotNames: [:], windows: [:], cameras: [:],
                                                                       images: [:], hostHasDefaultBackground: false)
        XCTAssertEqual(scenes.map { $0.arrangement.background?.image }, images)
        XCTAssertTrue(images.allSatisfy { StageBuiltInBackgrounds.slug(for: $0) != nil })
    }

    func testMalformedBuiltInBackgroundsAreOmittedOnExportAndRejectedOnRead() throws {
        let names = ["builtin:", "builtin:../x", "builtin:Slate", "builtin:é", "builtin:\u{0301}", "builtin:slate\n",
                     "builtin:" + String(repeating: "a", count: 65)]
        for name in names {
            let own = StageBackground(color: "#112233", image: name)
            let preset = ScenePreset.export(scenes: [
                .init(name: "Own", arrangement: .init(background: own)),
                .init(name: "Shared", arrangement: .init())
            ], defaultBackground: .init(image: name), slots: [], windowMemory: [:]) {
                XCTFail("Unexpected image lookup: \($0)")
                return nil
            }
            XCTAssertTrue(preset.images.isEmpty)
            XCTAssertEqual(preset.scenes.map(\.background), [.init(color: own.color), nil])
            try assertDamaged(.init(scenes: [.init(name: "Scene", layout: .free, background: .init(image: name), items: [])]))
        }
    }

    func testExportFallbackWindowNamesAndUniquePhoneRoles() throws {
        let items: [StageItem] = [
            .init(kind: .window, key: "bundle", label: "SECRET"),
            .init(kind: .window, key: "app", label: "SECRET"),
            .init(kind: .window, key: "path", label: "SECRET"),
            .init(kind: .window, key: "missing", label: "SECRET"),
            .init(kind: .phone, key: "1", label: "SECRET", name: "Host"),
            .init(kind: .phone, key: "2", label: "SECRET"),
            .init(kind: .phone, key: "3", label: "SECRET", name: String(repeating: "X", count: 100)),
            .init(kind: .phone, key: "4", label: "SECRET", name: String(repeating: "x", count: 100)),
            .init(kind: .phone, key: "5", label: "SECRET", name: "Old role")
        ]
        let memory: [String: RememberedWindow] = [
            "bundle": .init(program: "com.example.Podcast"),
            "app": .init(program: "Podcast Studio"),
            "path": .init(program: "/SECRET/studio")
        ]
        let preset = ScenePreset.export(scenes: [.init(name: "Stage", arrangement: .init(items: items))],
                                       defaultBackground: nil, slots: [.init(id: 1, name: "Mirror Wall 1"), .init(id: 2, name: "host"),
                                                                        .init(id: 5, name: "Renamed Slot")],
                                       windowMemory: memory) { _ in nil }
        XCTAssertEqual(preset.windows.map(\.app), ["Window", "Podcast Studio", "Window", "Window"])
        XCTAssertEqual(preset.windows.map(\.program), ["com.example.Podcast", "Podcast Studio", "studio", nil])
        XCTAssertEqual(preset.phones.map(\.name), ["Host", "host 2", String(repeating: "X", count: 100),
                                                  String(repeating: "x", count: 98) + " 2", "Renamed Slot"])
        XCTAssertFalse(String(decoding: try preset.encode(), as: UTF8.self).contains("SECRET"))
    }

    func testHeaderIsCheckedBeforeTheRestOfTheFile() {
        let cases: [(String, ScenePreset.ReadError)] = [
            (#"{"format":"mirror-wall-scenes","version":2,"scenes":"future schema"}"#, .newerVersion),
            (#"{"format":"unrelated","version":2}"#, .damaged),
            (#"{"format":"mirror-wall-scenes","version":1,"scenes":"bad schema"}"#, .damaged),
            (#"{"format":"mirror-wall-scenes","version":0}"#, .damaged),
            (#"{"format":"mirror-wall-scenes","version":"2"}"#, .damaged),
            ("broken json", .damaged)
        ]
        for (json, expected) in cases {
            XCTAssertThrowsError(try ScenePreset.decode(Data(json.utf8))) {
                XCTAssertEqual($0 as? ScenePreset.ReadError, expected)
            }
        }
    }

    func testRejectsBadReferencesIDsAndImages() throws {
        let fixture = try ScenePreset.decode(fixtureData())
        var preset = fixture
        preset.scenes[0].items[0].source = "unknown"
        try assertDamaged(preset)
        preset = fixture
        preset.scenes[0].background = .init(image: fixture.phones[0].id)
        try assertDamaged(preset)
        preset = fixture
        preset.windows[0].id = preset.phones[0].id
        try assertDamaged(preset)
        preset = fixture
        preset.images[0].id = ""
        try assertDamaged(preset)
        for id in ["builtin:deep-slate", "builtin:"] {
            preset = fixture
            preset.images[0].id = id
            preset.scenes[1].background?.image = id
            try assertDamaged(preset)
        }
        preset = fixture
        preset.scenes[0].items.append(preset.scenes[0].items[0])
        try assertDamaged(preset)
        preset = fixture
        preset.images[0].data = Data("not a PNG or JPEG".utf8)
        try assertDamaged(preset)
        var json = try fixtureObject()
        json["images"] = [["id": "image-1", "data": "%%%%"]]
        XCTAssertThrowsError(try ScenePreset.decode(JSONSerialization.data(withJSONObject: json))) {
            XCTAssertEqual($0 as? ScenePreset.ReadError, .damaged)
        }
        json = try fixtureObject()
        json["scenes"] = [["name": "Unknown layout", "layout": "diagonal", "items": []]]
        XCTAssertThrowsError(try ScenePreset.decode(JSONSerialization.data(withJSONObject: json))) {
            XCTAssertEqual($0 as? ScenePreset.ReadError, .damaged)
        }
    }

    func testLimits() throws {
        let fixture = try ScenePreset.decode(fixtureData())
        let scene = fixture.scenes[0]
        try assertDamaged(.init(scenes: []))
        var preset = fixture
        preset.scenes = Array(repeating: scene, count: 100)
        XCTAssertEqual(try ScenePreset.decode(preset.encode()).scenes.count, 100)
        preset.scenes.append(scene)
        try assertDamaged(preset)

        preset = fixture
        preset.scenes[0].items = Array(repeating: scene.items[1], count: 101)
        try assertDamaged(preset)
        preset = fixture
        preset.phones = (1...101).map { .init(id: "phone-\($0)", name: "Phone \($0)") }
        try assertDamaged(preset)
        preset = fixture
        preset.windows = (1...101).map { .init(id: "window-\($0)", app: "Window") }
        try assertDamaged(preset)
        preset = fixture
        preset.cameras = (1...101).map { .init(id: "camera-\($0)", name: "Camera") }
        try assertDamaged(preset)
        preset = fixture
        preset.images = (1...101).map { .init(id: "image-\($0)", data: fixture.images[0].data) }
        try assertDamaged(preset)
    }

    func testTidiesNamesFramesTurnsAndColor() throws {
        let name = String(repeating: "é", count: 110)
        let data = Data("""
            {"format":"mirror-wall-scenes","version":1,
             "phones":[{"id":"p","name":"  "}],"windows":[{"id":"w","app":" "}],
             "cameras":[{"id":"c","name":"\u{005C}t"}],"images":[],
             "scenes":[{"name":"  ","layout":"free","background":{"color":"blue"},"items":[
               {"source":"p","frame":{"x":-1e300,"y":1e300,"width":1e300,"height":0.001},"turns":-5},
               {"source":"w","name":"  Main\u{005C}n\u{005C}r\u{005C}t  Slides\u{005C}u0000  ","frame":{"x":0,"y":0,"width":"NaN","height":1},"turns":5},
               {"source":"c","name":"\(name)","frame":{"x":0,"y":0,"width":1,"height":0}},
               {"source":"w","frame":{"x":1e999,"y":0,"width":1,"height":1}}
             ]}]}
            """.utf8)
        let preset = try ScenePreset.decode(data)
        XCTAssertEqual(preset.phones[0].name, "Phone 1")
        XCTAssertEqual(preset.windows[0].app, "Window")
        XCTAssertEqual(preset.cameras[0].name, "Camera")
        let scene = preset.scenes[0]
        XCTAssertEqual(scene.name, "Scene 1")
        XCTAssertNil(scene.background)
        XCTAssertEqual(scene.items[0].frame, StageRect(x: 0, y: 0.98, width: 1, height: 0.02))
        XCTAssertEqual(scene.items[0].turns, 3)
        XCTAssertEqual(scene.items[1].name, "Main Slides")
        XCTAssertNil(scene.items[1].frame)
        XCTAssertEqual(scene.items[1].turns, 1)
        XCTAssertEqual(scene.items[2].name?.count, 100)
        XCTAssertNil(scene.items[2].frame)
        XCTAssertNil(scene.items[3].frame)
    }

    func testSuggestionsReserveCustomSlotsBeforeFillingInOrder() {
        let preset = ScenePreset(phones: [
            .init(id: "first", name: "First"), .init(id: "host", name: "hOsT"),
            .init(id: "second", name: "Second"), .init(id: "new", name: "New"), .init(id: "skip", name: "Skip")
        ], scenes: [])
        let suggestions = preset.suggestions(slots: [.init(id: 3, name: "Mirror Wall 3"), .init(id: 2, name: "Host"),
                                                     .init(id: 4, name: "Mirror Wall 4 · Mac")],
                                             newSlotCapacity: 1, windows: [], cameras: [])
        XCTAssertEqual(suggestions.phones, ["first": .slot(3), "host": .slot(2), "second": .slot(4),
                                           "new": .newSlot, "skip": .skip])
    }

    func testSuggestionsPreferProgramAndFallBackToUnambiguousAppNames() {
        let preset = ScenePreset(windows: [
            .init(id: "fallingBackToChrome", app: "Chrome", program: "chrome.exe"),
            .init(id: "byProgram", app: "Different App Name", program: "COM.GOOGLE.CHROME"),
            .init(id: "byApp", app: "slides", program: "Slides.exe"),
            .init(id: "ambiguous", app: "Notes", program: "com.apple.Notes"),
            .init(id: "ambiguousApp", app: "Notes"),
            .init(id: "screen", app: "Screen", program: "<screen>"),
            .init(id: "screenByApp", app: "Screen")
        ], cameras: [.init(id: "camera", name: "iPhone Camera"), .init(id: "shared", name: "Pat's iPhone Camera")], scenes: [])
        let open: [(WindowCandidate, String)] = [
            (.init(id: "c", program: "com.google.Chrome", title: "Docs"), "Chrome"),
            (.init(id: "s", program: "com.example.Slides", title: "Deck"), "Slides"),
            (.init(id: "n1", program: "com.apple.Notes", title: "One"), "Notes"),
            (.init(id: "n2", program: "com.apple.Notes", title: "Two"), "Notes"),
            (.init(id: "display", program: "<screen>", title: "Display"), "Screen")
        ]
        let suggestions = preset.suggestions(slots: [], newSlotCapacity: 0, windows: open,
                                             cameras: [.init(id: "device-id", name: "Alex’s IPHONE CAMERA")])
        XCTAssertEqual(suggestions.windows, ["byProgram": "c", "byApp": "s"])
        XCTAssertEqual(suggestions.cameras, ["camera": "device-id", "shared": "device-id"])
    }

    func testCameraSuggestionsReserveSavedNamesThenUseUnusedOwnNameMatches() {
        let preset = ScenePreset(cameras: [
            .init(id: "first", name: "Logitech Brio"), .init(id: "second", name: "Logitech Brio"),
            .init(id: "named", name: "Other brand"), .init(id: "shared", name: "Logitech Brio"),
            .init(id: "unmatched", name: "Desk")
        ], scenes: [.init(name: "Demo", layout: .grid, items: [.init(source: "named", name: "dEsK")])])
        let devices: [ScenePreset.CameraOption] = [
            .init(id: "left", name: "Logitech Brio", savedName: "Desk"),
            .init(id: "right", name: "Logitech Brio"), .init(id: "extra", name: "Logitech Brio")
        ]

        let suggestions = preset.suggestions(slots: [], newSlotCapacity: 0, windows: [], cameras: devices)
        XCTAssertEqual(suggestions.cameras, ["first": "right", "second": "extra", "named": "left", "shared": "left"])
        XCTAssertEqual(ScenePreset.cameraChoiceNames(devices), ["Desk", "Logitech Brio", "Logitech Brio 2"])
    }

    func testImportedMappedCamerasUseLocalNamesAndDeferredCamerasKeepFileNames() throws {
        let preset = ScenePreset(cameras: [
            .init(id: "named", name: "Brio"), .init(id: "unnamed", name: "Brio"), .init(id: "deferred", name: "Brio")
        ], scenes: [.init(name: "Demo", layout: .grid, items: [
            .init(source: "named", name: "From file"), .init(source: "unnamed", name: "From file"),
            .init(source: "deferred", name: "From file")
        ])])
        let scenes = preset.buildScenes(phones: [:], slotNames: [:], windows: [:], cameras: [
            "named": .chosen(key: "device1", label: "Local Brio", cameraName: "Local name"),
            "unnamed": .chosen(key: "device2", label: "Another Brio")
        ], images: [:], hostHasDefaultBackground: false)

        let items = try XCTUnwrap(scenes.first).arrangement.items
        XCTAssertEqual(items.map(\.name), ["Local name", nil, "From file"])
        XCTAssertEqual(items.map(\.label), ["Local Brio", "Another Brio", "Brio"])
        XCTAssertTrue(items[2].key.hasPrefix(ScenePreset.unassignedSourcePrefix))
    }

    func testBuildSkipsMissingPhonesDeduplicatesSlotsAndNamesDeferredSources() throws {
        let preset = ScenePreset(phones: [.init(id: "p1", name: "Lead"), .init(id: "p2", name: "Guest"), .init(id: "p3", name: "Skip")],
                                 windows: [.init(id: "w1", app: "Slides"), .init(id: "w2", app: "Notes")],
                                 cameras: [.init(id: "c1", name: "Brio")],
                                 scenes: [.init(name: "Demo", layout: .free, items: [
                                    .init(source: "p1"), .init(source: "p2"), .init(source: "p3"),
                                    .init(source: "w1"), .init(source: "w2", name: "Cue Notes"), .init(source: "c1")
                                 ]), .init(name: "Again", layout: .grid, items: [.init(source: "w1"), .init(source: "c1")])])
        func build() -> [SavedStageLayout] {
            preset.buildScenes(phones: ["p1": 2, "p2": 2], slotNames: [2: "Slot Two"], windows: [:],
                               cameras: [:], images: [:], hostHasDefaultBackground: true)
        }
        let layouts = build()
        let scene = try XCTUnwrap(layouts.first)
        let items = scene.arrangement.items
        XCTAssertEqual(items.first?.key, "2")
        let prefix = ScenePreset.unassignedSourcePrefix
        for item in items.dropFirst() {
            XCTAssertTrue(item.key.hasPrefix(prefix))
            XCTAssertNotNil(UUID(uuidString: String(item.key.dropFirst(prefix.count))))
        }
        XCTAssertEqual(Set(items.map(\.key)).count, items.count)
        XCTAssertEqual(layouts[1].arrangement.items.map(\.key), [items[1].key, items[3].key])
        XCTAssertEqual(items.map(\.label), ["Slot Two", "Slides", "Notes", "Brio"])
        XCTAssertEqual(items.map(\.name), ["Lead", nil, "Cue Notes", nil])
        XCTAssertEqual(items.map(\.frame), items.indices.map { stageDefaultFrame(index: $0) })
        XCTAssertEqual(scene.arrangement.background, StageBackground(color: "#000000"))
        XCTAssertNotEqual(scene.id, build().first?.id)
        XCTAssertNotEqual(items.map(\.id), build().first?.arrangement.items.map(\.id))
    }

    func testExportPreservesTheAppOfAnUnassignedWindow() throws {
        let deferred = StageItem(kind: .window, key: ScenePreset.unassignedSourcePrefix + UUID().uuidString,
                                 label: "Safari", name: "Slides")
        let ordinary = StageItem(kind: .window, key: "ordinary", label: "PRIVATE_TITLE")
        let layout = SavedStageLayout(name: "Demo", arrangement: .init(items: [deferred, ordinary]))
        let preset = ScenePreset.export(scenes: [layout], defaultBackground: nil, slots: [], windowMemory: [:]) { _ in nil }
        XCTAssertEqual(preset.windows.map(\.app), ["Safari", "Window"])
        XCTAssertEqual(preset.scenes[0].items.map(\.name), ["Slides", nil])
        let json = String(decoding: try preset.encode(), as: UTF8.self)
        XCTAssertFalse(json.contains(deferred.key))
        XCTAssertFalse(json.contains(ordinary.label))
    }

    func testFillingAWindowUpdatesLockedScenesAndSkipsScenesAlreadyUsingThatKey() throws {
        let key = ScenePreset.unassignedSourcePrefix + UUID().uuidString
        let item = StageItem(kind: .window, key: key, label: "Safari", frame: stageDefaultFrame(index: 0),
                             turns: 3, hidden: true, name: "Slides")
        let otherKind = StageItem(kind: .camera, key: key, label: "Brio")
        let otherWindow = StageItem(kind: .window, key: key + "-other", label: "Safari")
        let picked = StageItem(kind: .window, key: "Safari – Deck", label: "Safari – Deck")
        let arrangement = StageArrangement(automatic: nil, items: [item, otherKind, otherWindow], background: .init(color: "#112233"))
        let current = SavedStageLayout(name: "Current", arrangement: arrangement, locked: true)
        let another = SavedStageLayout(name: "Another", arrangement: .init(items: [item]))
        let duplicate = SavedStageLayout(name: "Already has it", arrangement: .init(items: [item, picked]), locked: true)
        let updated = try XCTUnwrap(ScenePreset.fillUnassignedSource(kind: .window, oldKey: key, key: picked.key, label: picked.label,
                                                                    arrangement: arrangement, scenes: [current, another, duplicate]))

        var expected = current
        expected.arrangement.items[0].key = picked.key
        expected.arrangement.items[0].label = picked.label
        XCTAssertEqual(updated.arrangement, expected.arrangement)
        XCTAssertEqual(updated.scenes[0], expected)
        var expectedAnother = another
        expectedAnother.arrangement.items[0] = expected.arrangement.items[0]
        XCTAssertEqual(updated.scenes[1], expectedAnother)
        XCTAssertEqual(updated.scenes[2], duplicate)
        XCTAssertNil(ScenePreset.fillUnassignedSource(kind: .window, oldKey: picked.key, key: "new", label: "Another Window",
                                                       arrangement: arrangement, scenes: [current]))
    }

    func testFillingACameraAllowsAnotherItemToUseTheSameDevice() throws {
        let key = ScenePreset.unassignedSourcePrefix + UUID().uuidString
        let deferred = StageItem(kind: .camera, key: key, label: "Brio", name: "Overhead")
        let other = SavedStageLayout(name: "Other view", arrangement: .init(items: [deferred]), locked: true)
        for name in [nil, "Local name"] as [String?] {
            let live = StageItem(kind: .camera, key: "device", label: "Logitech Brio", name: name)
            let arrangement = StageArrangement(items: [deferred, live])
            let locked = SavedStageLayout(name: "Both views", arrangement: arrangement, locked: true)
            let updated = try XCTUnwrap(ScenePreset.fillUnassignedSource(kind: .camera, oldKey: key, key: live.key, label: live.label,
                                                                        cameraName: name, arrangement: arrangement, scenes: [locked, other]))
            let filled = StageItem(id: deferred.id, kind: .camera, key: live.key, label: live.label, name: name)
            XCTAssertEqual(updated.arrangement.items, [filled, live])
            XCTAssertEqual(updated.arrangement, updated.scenes[0].arrangement)
            XCTAssertEqual(updated.scenes[1].arrangement.items, [filled])
            XCTAssertTrue(updated.scenes.allSatisfy(\.isLocked))
        }
    }

    func testRemapRowNamesUseFirstGivenNamesAndNumberDuplicatesPerSection() {
        let preset = ScenePreset(windows: [
            .init(id: "w1", app: "Safari"), .init(id: "w2", app: "Safari"),
            .init(id: "w3", app: "Keynote"), .init(id: "w4", app: "Preview")
        ], cameras: [
            .init(id: "c1", name: "Brio"), .init(id: "c2", name: "Brio"), .init(id: "c3", name: "FaceTime")
        ], scenes: [
            .init(name: "First", layout: .grid, items: [
                .init(source: "w3"), .init(source: "w3", name: "Slides"), .init(source: "w4", name: "Slides"),
                .init(source: "c3", name: "Slides")
            ]),
            .init(name: "Second", layout: .stacked, items: [
                .init(source: "w3", name: "Newer slide name"), .init(source: "c3", name: "Newer camera name")
            ])
        ])
        let rows = preset.remapRowNames()
        XCTAssertEqual(rows.windows.map(\.id), ["w1", "w2", "w3", "w4"])
        XCTAssertEqual(rows.windows.map(\.title), ["Safari", "Safari 2", "Slides", "Slides 2"])
        XCTAssertEqual(rows.windows.map(\.toolTip), ["Safari", "Safari", "Keynote", "Preview"])
        XCTAssertEqual(rows.cameras.map(\.id), ["c1", "c2", "c3"])
        XCTAssertEqual(rows.cameras.map(\.title), ["Brio", "Brio 2", "Slides"])
        XCTAssertEqual(rows.cameras.map(\.toolTip), ["Brio", "Brio", "FaceTime"])
    }

    func testExportAndIdentityImportPreserveStageDetails() throws {
        let frame = StageRect(x: 0.1, y: 0.2, width: 0.4, height: 0.7)
        let items: [StageItem] = [
            .init(kind: .phone, key: "1", label: "Mirror Wall 1", frame: frame, turns: 2, name: "Presenter"),
            .init(kind: .window, key: "Deck", label: "Deck", frame: frame, turns: 1, hidden: true, name: "Slides"),
            .init(kind: .camera, key: "Camera ID", label: "Brio", frame: frame, turns: 3, name: "Overhead")
        ]
        let original = SavedStageLayout(name: "Live", arrangement: .init(automatic: nil, items: items,
                                                                        background: .init(color: "#112233")), locked: true)
        let exported = ScenePreset.export(scenes: [original], defaultBackground: nil, slots: [.init(id: 1, name: "Mirror Wall 1")],
                                         windowMemory: ["Deck": .init(program: "com.example.Deck", programName: "Deck")]) { _ in nil }
        let preset = try ScenePreset.decode(exported.encode())
        let imported = try XCTUnwrap(preset.buildScenes(phones: ["phone-1": 1], slotNames: [1: "Mirror Wall 1"],
                                                       windows: ["window-1": .chosen(key: "Deck", label: "Deck")],
                                                       cameras: ["camera-1": .chosen(key: "Camera ID", label: "Brio", cameraName: "Overhead")],
                                                       images: [:], hostHasDefaultBackground: true).first)
        XCTAssertEqual(imported.name, original.name)
        XCTAssertEqual(imported.locked, original.locked)
        XCTAssertEqual(imported.arrangement.automatic, original.arrangement.automatic)
        XCTAssertEqual(imported.arrangement.background, original.arrangement.background)
        XCTAssertNotEqual(imported.id, original.id)
        XCTAssertEqual(imported.arrangement.items.count, items.count)
        for (var new, old) in zip(imported.arrangement.items, items) {
            XCTAssertNotEqual(new.id, old.id)
            new.id = old.id
            XCTAssertEqual(new, old)
        }
    }
}
