import AppKit
import CoreImage
import MirrorCore

/// Serializes the movie writer with the decoder and tracks outstanding file finalizations.
final class LiteCapture {
    private static let screenshotContext = CIContext()
    private let lock = NSLock()
    private let pendingMovies = DispatchGroup()
    private let screenshots = DispatchQueue(label: "Mirror Wall Lite screenshots", qos: .userInitiated)
    private var recorder: SlotRecorder?

    func saveScreenshot(_ picture: CVImageBuffer, phoneName: String?, takenAt: Date, in folder: URL,
                        completion: @escaping (Result<Void, Error>) -> Void) {
        screenshots.async {
            let stem = SlotRecorder.stem(base: LiteSaveFolders.fileBaseName(phoneName), startedAt: takenAt)
            let unique = UniqueFileNames.claim(stem, in: folder, fileExtension: "png")
            let file = folder.appendingPathComponent(unique + ".png")
            let image = CIImage(cvImageBuffer: picture)
            let colorSpace = CGColorSpace(name: CGColorSpace.sRGB)!
            let result = Result {
                guard let data = Self.screenshotContext.pngRepresentation(of: image, format: .RGBA8, colorSpace: colorSpace) else {
                    throw CocoaError(.fileWriteUnknown)
                }
                try data.write(to: file, options: .withoutOverwriting)
            }
            DispatchQueue.main.async { completion(result) }
        }
    }

    func startMovie(in folder: URL, phoneName: String?, renderer: H264Renderer,
                    onError: @escaping (String) -> Void, onRecovered: @escaping () -> Void) {
        lock.withLock {
            let recorder = SlotRecorder(folder: folder, source: movieSource(for: phoneName),
                                        createFolder: false, pendingWrites: pendingMovies)
            recorder.onError = onError
            recorder.onRecovered = onRecovered
            self.recorder = recorder
            // A still screen may send no more frames, so include the picture on screen now.
            if let image = renderer.currentImage {
                recorder.append(image: image, rtpTimestamp: nil, arrival: ProcessInfo.processInfo.systemUptime)
            }
        }
    }

    func renameMovie(for phone: String?) {
        lock.withLock { recorder?.source = movieSource(for: phone) }
    }

    private func movieSource(for phone: String?) -> RecordingSource {
        // Lite creates a new recorder for each connection.
        RecordingSource(name: LiteSaveFolders.fileBaseName(phone), deviceID: "", session: 0)
    }

    func append(_ image: CVImageBuffer, timestamp: UInt32, at arrival: TimeInterval) {
        lock.withLock { recorder?.append(image: image, rtpTimestamp: timestamp, arrival: arrival) }
    }

    func finishMovie() {
        lock.withLock {
            recorder?.endFile()
            recorder = nil
        }
    }

    func finishSaving() {
        finishMovie()
        pendingMovies.wait()
        screenshots.sync {}
    }
}

/// Lets the display layer show every frame, while telling the main queue when state may change.
final class LitePictureUpdates {
    private let lock = NSLock()
    private var lastUpdate: TimeInterval?

    func isDue(at now: TimeInterval) -> Bool {
        lock.withLock {
            if let lastUpdate, now - lastUpdate < 0.25 { return false }
            lastUpdate = now
            return true
        }
    }
}
