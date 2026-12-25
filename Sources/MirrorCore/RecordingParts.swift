/// The connection a picture came from. A phone can reconnect to the same slot, and
/// two different phones can share a display name.
public struct RecordingSource: Sendable {
    public let name: String
    public let deviceID: String
    public let session: Int

    public init(name: String, deviceID: String, session: Int) {
        self.name = name
        self.deviceID = deviceID
        self.session = session
    }
}

/// A connection gets its own movie. Only the same phone continues a numbered series.
public struct RecordingParts {
    private var previous: RecordingSource?
    private var part = 0

    public init() {}

    public func needsNewFile(for source: RecordingSource) -> Bool {
        previous?.session != source.session
    }

    public mutating func beginFile(for source: RecordingSource) -> Int {
        if let previous, previous.name == source.name, previous.deviceID == source.deviceID,
           !source.deviceID.isEmpty || previous.session == source.session {
            part += 1
        } else {
            part = 1
        }
        previous = source
        return part
    }
}
