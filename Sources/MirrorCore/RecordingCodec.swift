/// Try the other encoder if this one failed before it got going.
public struct RecordingCodec {
    public static let startedPictures = 30
    public private(set) var useHEVC = true

    public init() {}

    public mutating func fileFailed(hevc: Bool, pictures: Int) {
        if pictures < Self.startedPictures { useHEVC = !hevc }
    }
}
