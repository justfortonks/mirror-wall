import Foundation

/// Names belong to devices. A unique USB serial lets a name follow a camera to another port.
public struct CameraNames: Codable, Equatable {
    public typealias ConnectedCamera = (id: String, identity: String?)

    private struct Record: Codable, Equatable {
        var id: String
        var name: String
        var identity: String?
    }

    private var records: [Record] = []

    public init() {}

    public var hasIdentities: Bool { records.contains { $0.identity != nil } }

    public func name(for id: String) -> String? {
        guard let name = records.first(where: { $0.id == id })?.name, !name.isEmpty else { return nil }
        return name
    }

    /// Returns the name to put on the Stage items. An unassigned source keeps its name on those items only.
    @discardableResult
    public mutating func rename(_ id: String, to name: String?, connected: [ConnectedCamera] = []) -> String? {
        let name = Self.cleaned(name)
        guard !id.hasPrefix(ScenePreset.unassignedSourcePrefix) else { return name }
        let previous = records.first { $0.id == id }
        records.removeAll { $0.id == id }
        let parked = id.hasPrefix(Self.missingIDPrefix)
        var identity = previous?.identity
        // Keep a parked camera's identity until its items can return to a real device ID.
        guard name != nil || (parked && identity != nil) else { return nil }
        if !parked, let device = connected.first(where: { $0.id == id }) {
            identity = device.identity.flatMap { serial in
                connected.filter { $0.identity == serial }.count == 1 ? serial : nil
            }
        }
        records.append(Record(id: id, name: name ?? "", identity: identity))
        return name
    }

    /// An older item can supply a name. The Stage has first choice, then the scenes in their order.
    public mutating func migrate(arrangement: inout StageArrangement, scenes: inout [SavedStageLayout]) {
        for item in arrangement.items + scenes.flatMap(\.arrangement.items) where item.kind == .camera {
            if !item.key.hasPrefix(ScenePreset.unassignedSourcePrefix),
               !records.contains(where: { $0.id == item.key }), let name = Self.cleaned(item.name) {
                records.append(Record(id: item.key, name: name, identity: nil))
            }
        }
        func fill(_ arrangement: inout StageArrangement) {
            for index in arrangement.items.indices where arrangement.items[index].kind == .camera && arrangement.items[index].name == nil {
                arrangement.items[index].name = name(for: arrangement.items[index].key)
            }
        }
        fill(&arrangement)
        for index in scenes.indices { fill(&scenes[index].arrangement) }
    }

    public static let missingIDPrefix = "missing-camera:"

    /// Works from the old keys so two cameras can trade ports without either taking the other's name.
    public mutating func follow(connected: [ConnectedCamera]) -> [String: String] {
        var idsByIdentity: [String: [String]] = [:]
        var identityByID: [String: String] = [:]
        for device in connected {
            guard let identity = device.identity else { continue }
            idsByIdentity[identity, default: []].append(device.id)
            identityByID[device.id] = identity
        }

        var moves: [String: String] = [:]
        for index in records.indices {
            let record = records[index]
            guard let identity = record.identity else { continue }
            let destination: String
            if let ids = idsByIdentity[identity] {
                guard ids.count == 1 else {
                    if !record.id.hasPrefix(Self.missingIDPrefix) { records[index].identity = nil }
                    continue
                }
                destination = ids[0]
            } else if let occupant = identityByID[record.id], occupant != identity {
                destination = Self.missingIDPrefix + identity
            } else {
                continue
            }
            if destination != record.id { moves[record.id] = destination }
        }
        guard !moves.isEmpty else { return moves }

        // A camera following its serial takes precedence over a name left at its new port.
        let destinations = Set(moves.values)
        var used = Set<String>()
        records = records.compactMap { record in
            var updated = record
            if let destination = moves[record.id] {
                if record.name.isEmpty && !destination.hasPrefix(Self.missingIDPrefix) { return nil }
                updated.id = destination
            } else if destinations.contains(record.id) {
                return nil
            }
            return used.insert(updated.id).inserted ? updated : nil
        }
        return moves
    }

    public func apply(_ moves: [String: String], to arrangement: inout StageArrangement) {
        let destinations = Set(moves.values)
        for index in arrangement.items.indices where arrangement.items[index].kind == .camera {
            let key = arrangement.items[index].key
            if let destination = moves[key] {
                arrangement.items[index].key = destination
            } else if destinations.contains(key) {
                // An item kept at this port now shows the camera that moved here.
                arrangement.items[index].name = name(for: key)
            }
        }
    }

    public init(from decoder: Decoder) throws {
        let saved = try decoder.singleValueContainer().decode([Record].self)
        var used = Set<String>()
        records = saved.compactMap { record in
            let name = Self.cleaned(record.name)
            let identity = Self.cleaned(record.identity)?.lowercased()
            guard !record.id.isEmpty, !record.id.hasPrefix(ScenePreset.unassignedSourcePrefix),
                  name != nil || (record.id.hasPrefix(Self.missingIDPrefix) && identity != nil),
                  used.insert(record.id).inserted else { return nil }
            return Record(id: record.id, name: name ?? "", identity: identity)
        }
    }

    public func encode(to encoder: Encoder) throws {
        var container = encoder.singleValueContainer()
        try container.encode(records)
    }

    private static func cleaned(_ name: String?) -> String? {
        guard let name = name?.trimmingCharacters(in: .whitespacesAndNewlines), !name.isEmpty else { return nil }
        return name
    }
}

extension StageArrangement {
    public mutating func nameCamera(_ key: String, to name: String?) {
        for index in items.indices where items[index].kind == .camera && items[index].key == key {
            items[index].name = name
        }
    }

    public func matchesIgnoringCameraNames(_ other: StageArrangement) -> Bool {
        automatic == other.automatic && background == other.background && items.elementsEqual(other.items) { item, otherItem in
            var item = item
            if item.kind == .camera { item.name = otherItem.name }
            return item == otherItem
        }
    }
}
