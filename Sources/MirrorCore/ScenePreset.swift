import Foundation

public struct ScenePreset: Codable, Equatable {
    public static let fileExtension = "mirrorwallscenes"
    public static let maximumFileSize = 200 * 1024 * 1024
    public static let formatIdentifier = "mirror-wall-scenes"
    public static let currentVersion = 1
    public static let unassignedSourcePrefix = "unassigned-"
    private static let entryLimit = 100
    private static let nameLimit = 100
    private static let builtinImagePrefix = "builtin:"

    public enum ReadError: Error, Equatable {
        case newerVersion
        case damaged
    }

    public struct NamedSource: Codable, Equatable {
        public var id: String
        public var name: String

        public init(id: String, name: String) {
            self.id = id
            self.name = name
        }
    }

    public struct Window: Codable, Equatable {
        public var id: String
        public var app: String
        public var program: String?

        public init(id: String, app: String, program: String? = nil) {
            self.id = id
            self.app = app
            self.program = program
        }
    }

    public struct Image: Codable, Equatable {
        public var id: String
        public var data: Data

        public init(id: String, data: Data) {
            self.id = id
            self.data = data
        }

        public var fileExtension: String? {
            if data.starts(with: [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]) { return "png" }
            if data.starts(with: [0xFF, 0xD8, 0xFF]) { return "jpg" }
            return nil
        }
    }

    public enum Layout: String, Codable {
        case sideBySide, stacked, grid, free

        init(automatic: StageLayout?) {
            self = automatic.flatMap { Self(rawValue: $0.rawValue) } ?? .free
        }

        var automatic: StageLayout? { StageLayout(rawValue: rawValue) }
    }

    public struct Background: Codable, Equatable {
        public var color: String?
        public var image: String?

        public init(color: String? = nil, image: String? = nil) {
            self.color = color
            self.image = image
        }
    }

    public struct Item: Codable, Equatable {
        public var source: String
        public var name: String?
        public var frame: StageRect?
        public var turns: Int?
        public var hidden: Bool?

        public init(source: String, name: String? = nil, frame: StageRect? = nil, turns: Int? = nil, hidden: Bool? = nil) {
            self.source = source
            self.name = name
            self.frame = frame
            self.turns = turns
            self.hidden = hidden
        }

        private enum CodingKeys: String, CodingKey {
            case source, name, frame, turns, hidden
        }

        public init(from decoder: Decoder) throws {
            let values = try decoder.container(keyedBy: CodingKeys.self)
            source = try values.decode(String.self, forKey: .source)
            name = try values.decodeIfPresent(String.self, forKey: .name)
            do {
                frame = try values.decodeIfPresent(StageRect.self, forKey: .frame)
            } catch let error as DecodingError {
                if case .dataCorrupted = error { frame = nil } else { throw error }
            } catch {
                // Foundation may throw its own error for a JSON number that overflows Double.
                frame = nil
            }
            turns = try values.decodeIfPresent(Int.self, forKey: .turns)
            hidden = try values.decodeIfPresent(Bool.self, forKey: .hidden)
        }
    }

    public struct Scene: Codable, Equatable {
        public var name: String
        public var locked: Bool?
        public var layout: Layout
        public var background: Background?
        public var items: [Item]

        public init(name: String, locked: Bool? = nil, layout: Layout, background: Background? = nil, items: [Item]) {
            self.name = name
            self.locked = locked
            self.layout = layout
            self.background = background
            self.items = items
        }
    }

    public private(set) var format: String
    public private(set) var version: Int
    public var phones: [NamedSource]
    public var windows: [Window]
    public var cameras: [NamedSource]
    public var images: [Image]
    public var scenes: [Scene]

    public init(phones: [NamedSource] = [], windows: [Window] = [], cameras: [NamedSource] = [], images: [Image] = [], scenes: [Scene]) {
        format = Self.formatIdentifier
        version = Self.currentVersion
        self.phones = phones
        self.windows = windows
        self.cameras = cameras
        self.images = images
        self.scenes = scenes
    }

    private struct Header: Decodable {
        let format: String
        let version: Int
    }

    public static func decode(_ data: Data) throws -> ScenePreset {
        try decode(data, validateImage: { _ in true })
    }

    public static func decode(_ data: Data, validateImage: (Image) -> Bool) throws -> ScenePreset {
        let decoder = JSONDecoder()
        decoder.nonConformingFloatDecodingStrategy = .convertFromString(
            positiveInfinity: "Infinity", negativeInfinity: "-Infinity", nan: "NaN"
        )
        do {
            let header = try decoder.decode(Header.self, from: data)
            guard header.format == formatIdentifier else { throw ReadError.damaged }
            if header.version > currentVersion { throw ReadError.newerVersion }
            guard header.version == currentVersion else { throw ReadError.damaged }
            let preset = try decoder.decode(Self.self, from: data)
            return try preset.validated(validateImage: validateImage)
        } catch let error as ReadError {
            throw error
        } catch {
            throw ReadError.damaged
        }
    }

    public func encode() throws -> Data {
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        return try encoder.encode(validated())
    }

    private func validated(validateImage: (Image) -> Bool = { _ in true }) throws -> ScenePreset {
        guard format == Self.formatIdentifier, version == Self.currentVersion, !scenes.isEmpty,
              [scenes.count, phones.count, windows.count, cameras.count, images.count].allSatisfy({ $0 <= Self.entryLimit }) else {
            throw ReadError.damaged
        }
        let sourceIDs = phones.map(\.id) + windows.map(\.id) + cameras.map(\.id)
        let imageIDs = images.map(\.id)
        let ids = sourceIDs + imageIDs
        let sources = Set(sourceIDs)
        let phoneIDs = Set(phones.map(\.id))
        let pictures = Set(imageIDs)
        guard Set(ids).count == ids.count, ids.allSatisfy({ !$0.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }),
              images.allSatisfy({ $0.fileExtension != nil && !$0.id.utf8.starts(with: Self.builtinImagePrefix.utf8) }) else {
            throw ReadError.damaged
        }

        var clean = self
        for index in clean.phones.indices {
            clean.phones[index].name = Self.tidy(phones[index].name) ?? "Phone \(index + 1)"
        }
        for index in clean.windows.indices {
            clean.windows[index].app = Self.tidy(windows[index].app) ?? "Window"
            clean.windows[index].program = Self.programComponent(windows[index].program)
        }
        for index in clean.cameras.indices {
            clean.cameras[index].name = Self.tidy(cameras[index].name) ?? "Camera"
        }
        clean.scenes = try scenes.enumerated().map { index, scene in
            guard scene.items.count <= Self.entryLimit else { throw ReadError.damaged }
            var checked = scene
            checked.name = Self.tidy(scene.name) ?? "Scene \(index + 1)"
            checked.locked = scene.locked == true ? true : nil
            if let background = scene.background {
                if let image = background.image, !pictures.contains(image), !Self.isBuiltinImage(image) { throw ReadError.damaged }
                checked.background = Self.background(color: background.color, image: background.image)
            }
            var seenPhones = Set<String>()
            checked.items = try scene.items.map { item in
                guard sources.contains(item.source),
                      !phoneIDs.contains(item.source) || seenPhones.insert(item.source).inserted else { throw ReadError.damaged }
                return Self.tidyItem(item)
            }
            return checked
        }
        guard images.allSatisfy(validateImage) else { throw ReadError.damaged }
        let referencedPictures = Set(clean.scenes.compactMap { $0.background?.image })
        clean.images = images.filter { referencedPictures.contains($0.id) }
        return clean
    }

    private static func tidy(_ text: String?) -> String? {
        guard let text else { return nil }
        let separators = CharacterSet.controlCharacters.union(.newlines)
        let words = text.components(separatedBy: separators).map {
            $0.trimmingCharacters(in: .whitespaces)
        }.filter { !$0.isEmpty }
        let name = String(words.joined(separator: " ").prefix(nameLimit)).trimmingCharacters(in: .whitespaces)
        return name.isEmpty ? nil : name
    }

    private static func programComponent(_ program: String?) -> String? {
        tidy(program?.split(whereSeparator: { $0 == "/" || $0 == "\\" }).last.map(String.init))
    }

    private static func isBuiltinImage(_ image: String) -> Bool {
        image.range(of: #"\A\#(builtinImagePrefix)[a-z0-9-]{1,64}\z"#, options: .regularExpression) != nil
    }

    private static func background(color: String?, image: String?) -> Background? {
        let color = color.flatMap { value -> String? in
            let trimmed = value.trimmingCharacters(in: .whitespaces)
            let digits = trimmed.hasPrefix("#") ? trimmed.dropFirst() : trimmed[...]
            guard digits.count == 6, digits.utf8.allSatisfy({
                (48...57).contains($0) || (65...70).contains($0) || (97...102).contains($0)
            }) else { return nil }
            return "#" + digits.uppercased()
        }
        guard color != nil || image != nil else { return nil }
        return Background(color: color, image: image)
    }

    private static func tidyItem(_ item: Item) -> Item {
        var clean = item
        clean.name = tidy(item.name)
        let turns = ((item.turns ?? 0) % 4 + 4) % 4
        clean.turns = turns == 0 ? nil : turns
        clean.hidden = item.hidden == true ? true : nil
        clean.frame = item.frame.flatMap { frame in
            guard [frame.x, frame.y, frame.width, frame.height].allSatisfy(\.isFinite),
                  frame.width > 0, frame.height > 0 else { return nil }
            return StageRect(x: frame.x, y: frame.y,
                             width: min(max(frame.width, 0.02), 1), height: min(max(frame.height, 0.02), 1))
                .clamped(inside: StageRect(x: 0, y: 0, width: 1, height: 1))
        }
        return clean
    }
}

// MARK: - Export

public extension ScenePreset {
    static func export(scenes: [SavedStageLayout], defaultBackground: StageBackground?, slots: [SlotConfig],
                       windowMemory: [String: RememberedWindow], imageData: (String) -> Data?) -> ScenePreset {
        var preset = ScenePreset(scenes: [])
        var sourceIDs: [StageSourceKind: [String: String]] = [:]
        var phoneNames = Set<String>()
        var imageIDs: [String: String] = [:]
        var missingImages = Set<String>()

        func sourceID(for item: StageItem) -> String {
            if let id = sourceIDs[item.kind]?[item.key] { return id }
            let index = (sourceIDs[item.kind]?.count ?? 0) + 1
            let id = "\(item.kind.rawValue)-\(index)"
            sourceIDs[item.kind, default: [:]][item.key] = id
            switch item.kind {
            case .phone:
                let number = Int(item.key).flatMap { (1...99).contains($0) ? $0 : nil }
                let slot = slots.first { $0.id == number }
                let custom = slot.flatMap { $0.hasCustomName ? $0.name : nil }
                let base = tidy(custom) ?? tidy(item.name) ?? "Phone \(number ?? index)"
                var name = base
                var suffix = 2
                while !phoneNames.insert(name.lowercased()).inserted {
                    let ending = " \(suffix)"
                    name = String(base.prefix(nameLimit - ending.count)) + ending
                    suffix += 1
                }
                preset.phones.append(NamedSource(id: id, name: name))
            case .window:
                let memory = windowMemory[item.key]
                let unassignedApp = memory == nil && item.key.hasPrefix(unassignedSourcePrefix) ? tidy(item.label) : nil
                let app = tidy(memory?.programName) ?? displayProgram(memory?.program) ?? unassignedApp ?? "Window"
                preset.windows.append(Window(id: id, app: app, program: programComponent(memory?.program)))
            case .camera:
                let name = tidy(SlotConfig.withoutOwner(item.label)) ?? "Camera"
                preset.cameras.append(NamedSource(id: id, name: name))
            }
            return id
        }

        func imageID(for name: String) -> String? {
            if name.utf8.starts(with: builtinImagePrefix.utf8) { return isBuiltinImage(name) ? name : nil }
            if let id = imageIDs[name] { return id }
            guard !missingImages.contains(name) else { return nil }
            let id = "image-\(preset.images.count + 1)"
            if let data = imageData(name) {
                let image = Image(id: id, data: data)
                if image.fileExtension != nil {
                    preset.images.append(image)
                    imageIDs[name] = id
                    return id
                }
            }
            missingImages.insert(name)
            return nil
        }

        for (index, saved) in scenes.enumerated() {
            let arrangement = saved.arrangement
            let background = (arrangement.background ?? defaultBackground).flatMap {
                Self.background(color: $0.color, image: $0.image.flatMap(imageID(for:)))
            }
            var seenPhones = Set<String>()
            let items = arrangement.items.compactMap { item -> Item? in
                guard item.kind != .phone || seenPhones.insert(item.key).inserted else { return nil }
                return tidyItem(Item(source: sourceID(for: item), name: item.kind == .phone ? nil : item.name,
                                     frame: item.frame, turns: item.quarterTurns == 0 ? nil : item.quarterTurns,
                                     hidden: item.isHidden ? true : nil))
            }
            preset.scenes.append(Scene(name: tidy(saved.name) ?? "Scene \(index + 1)", locked: saved.isLocked ? true : nil,
                                       layout: Layout(automatic: arrangement.automatic), background: background, items: items))
        }
        return preset
    }

    private static func displayProgram(_ program: String?) -> String? {
        guard let program = tidy(program), !program.contains("/"), !program.contains("\\"),
              program.caseInsensitiveCompare("<screen>") != .orderedSame else { return nil }
        let bundleID = #"^[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+$"#
        return program.range(of: bundleID, options: .regularExpression) == nil ? program : nil
    }
}

// MARK: - Import

public extension ScenePreset {
    struct RemapRowName: Equatable {
        public let id: String
        public let title: String
        public let toolTip: String
    }

    func remapRowNames() -> (windows: [RemapRowName], cameras: [RemapRowName]) {
        let firstNames = firstItemNames()
        func rows(for sources: [(id: String, name: String)]) -> [RemapRowName] {
            let titles = Self.numberedNames(sources.map { firstNames[$0.id] ?? $0.name })
            return zip(sources, titles).map { source, title in
                return RemapRowName(id: source.id, title: title, toolTip: source.name)
            }
        }

        return (rows(for: windows.map { ($0.id, $0.app) }), rows(for: cameras.map { ($0.id, $0.name) }))
    }

    private func firstItemNames() -> [String: String] {
        var names: [String: String] = [:]
        for item in scenes.lazy.flatMap(\.items) where names[item.source] == nil {
            names[item.source] = Self.tidy(item.name)
        }
        return names
    }

    struct CameraOption {
        public let id: String
        public let name: String
        public let savedName: String?

        public init(id: String, name: String, savedName: String? = nil) {
            self.id = id
            self.name = name
            self.savedName = savedName
        }
    }

    static func cameraChoiceNames(_ cameras: [CameraOption]) -> [String] {
        numberedNames(cameras.map { $0.savedName ?? $0.name })
    }

    private static func numberedNames(_ names: [String]) -> [String] {
        var taken: [String] = []
        return names.map { name in
            let title = WindowFeedName.unique(name, among: taken)
            taken.append(title)
            return title
        }
    }

    enum PhoneChoice: Equatable {
        case slot(Int)
        case newSlot
        case skip
    }

    struct Suggestions {
        public let phones: [String: PhoneChoice]
        public let windows: [String: String]
        public let cameras: [String: String]
    }

    func suggestions(slots: [SlotConfig], newSlotCapacity: Int, windows open: [(candidate: WindowCandidate, app: String)],
                     cameras devices: [CameraOption]) -> Suggestions {
        var free = slots.sorted { $0.id < $1.id }
        var phoneChoices: [String: PhoneChoice] = [:]
        for phone in phones {
            if let index = free.firstIndex(where: { $0.hasCustomName && Self.sameName($0.name, phone.name) }) {
                phoneChoices[phone.id] = .slot(free.remove(at: index).id)
            }
        }
        var capacity = newSlotCapacity
        for phone in phones where phoneChoices[phone.id] == nil {
            if !free.isEmpty {
                phoneChoices[phone.id] = .slot(free.removeFirst().id)
            } else if capacity > 0 {
                phoneChoices[phone.id] = .newSlot
                capacity -= 1
            } else {
                phoneChoices[phone.id] = .skip
            }
        }

        let candidates = open.filter { !Self.sameName($0.candidate.program, "<screen>") }
        var taken = Set<String>()
        var windowChoices: [String: String] = [:]
        var byApp: [Window] = []
        for window in windows {
            guard !Self.sameName(window.program ?? "", "<screen>") else { continue }
            let matches = window.program.map { program in
                candidates.filter { Self.sameName($0.candidate.program, program) }
            } ?? []
            if matches.isEmpty {
                byApp.append(window)
            } else if matches.count == 1, taken.insert(matches[0].candidate.id).inserted {
                windowChoices[window.id] = matches[0].candidate.id
            }
        }
        for window in byApp {
            let matches = candidates.filter { Self.sameName($0.app, window.app) }
            if matches.count == 1, taken.insert(matches[0].candidate.id).inserted {
                windowChoices[window.id] = matches[0].candidate.id
            }
        }

        var cameraChoices: [String: String] = [:]
        var usedCameras = Set<String>()
        func suggestCamera(_ id: String, matching matches: [CameraOption]) {
            guard let device = matches.first(where: { !usedCameras.contains($0.id) }) ?? matches.first else { return }
            cameraChoices[id] = device.id
            usedCameras.insert(device.id)
        }

        let firstNames = firstItemNames()
        for camera in cameras {
            guard let name = firstNames[camera.id] else { continue }
            suggestCamera(camera.id, matching: devices.filter { device in
                device.savedName.map { Self.sameName($0, name) } ?? false
            })
        }
        for camera in cameras where cameraChoices[camera.id] == nil {
            let name = SlotConfig.withoutOwner(camera.name)
            suggestCamera(camera.id, matching: devices.filter { Self.sameName(SlotConfig.withoutOwner($0.name), name) })
        }
        return Suggestions(phones: phoneChoices, windows: windowChoices, cameras: cameraChoices)
    }

    enum ResolvedSource {
        case chosen(key: String, label: String, cameraName: String? = nil)
        case later(key: String)
    }

    func buildScenes(phones phoneSlots: [String: Int], slotNames: [Int: String],
                     windows windowChoices: [String: ResolvedSource], cameras cameraChoices: [String: ResolvedSource],
                     images imageNames: [String: String], hostHasDefaultBackground: Bool) -> [SavedStageLayout] {
        var sources: [String: StageItem] = [:]
        for phone in phones {
            guard let slot = phoneSlots[phone.id], let label = slotNames[slot] else { continue }
            sources[phone.id] = StageItem(kind: .phone, key: String(slot), label: label, name: phone.name)
        }

        func add(_ id: String, kind: StageSourceKind, name: String, choice: ResolvedSource?) {
            let resolved = choice ?? .later(key: Self.unassignedSourcePrefix + UUID().uuidString)
            switch resolved {
            case let .chosen(key, label, cameraName):
                sources[id] = StageItem(kind: kind, key: key, label: label, name: cameraName)
            case let .later(key):
                sources[id] = StageItem(kind: kind, key: key, label: name)
            }
        }

        for window in windows { add(window.id, kind: .window, name: window.app, choice: windowChoices[window.id]) }
        for camera in cameras { add(camera.id, kind: .camera, name: camera.name, choice: cameraChoices[camera.id]) }

        return scenes.map { scene in
            var items: [StageItem] = []
            var usedSlots = Set<String>()
            for entry in scene.items {
                guard var item = sources[entry.source],
                      item.kind != .phone || usedSlots.insert(item.key).inserted else { continue }
                item.id = UUID()
                if item.kind == .window || (item.kind == .camera && item.key.hasPrefix(Self.unassignedSourcePrefix)) {
                    item.name = entry.name
                }
                item.frame = entry.frame ?? (scene.layout == .free ? stageDefaultFrame(index: items.count) : nil)
                item.turns = entry.turns
                item.hidden = entry.hidden
                items.append(item)
            }
            let image = scene.background?.image.flatMap { Self.isBuiltinImage($0) ? $0 : imageNames[$0] }
            let color = scene.background?.color ?? (image == nil && hostHasDefaultBackground ? "#000000" : nil)
            let background = Self.background(color: color, image: image).map {
                StageBackground(color: $0.color, image: $0.image)
            }
            return SavedStageLayout(name: scene.name,
                                    arrangement: StageArrangement(automatic: scene.layout.automatic, items: items, background: background),
                                    locked: scene.locked)
        }
    }

    static func fillUnassignedSource(kind: StageSourceKind, oldKey: String, key: String, label: String, cameraName: String? = nil,
                                     arrangement: StageArrangement, scenes: [SavedStageLayout])
        -> (arrangement: StageArrangement, scenes: [SavedStageLayout])? {
        guard kind != .phone, oldKey.hasPrefix(unassignedSourcePrefix) else { return nil }

        func fill(_ arrangement: StageArrangement) -> StageArrangement {
            if kind == .window, arrangement.items.contains(where: { $0.kind == kind && $0.key == key }) {
                return arrangement
            }
            var updated = arrangement
            for index in updated.items.indices where updated.items[index].kind == kind && updated.items[index].key == oldKey {
                updated.items[index].key = key
                updated.items[index].label = label
                if kind == .camera { updated.items[index].name = cameraName }
            }
            return updated
        }

        return (fill(arrangement), scenes.map { scene in
            var updated = scene
            updated.arrangement = fill(scene.arrangement)
            return updated
        })
    }

    private static func sameName(_ lhs: String, _ rhs: String) -> Bool {
        lhs.caseInsensitiveCompare(rhs) == .orderedSame
    }
}
