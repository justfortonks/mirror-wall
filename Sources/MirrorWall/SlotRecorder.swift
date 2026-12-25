import AVFoundation
import CoreMedia
import MirrorCore
import VideoToolbox

/// Writes one slot's pictures to movie files, using the Mac's HEVC or H.264 encoder.
///
/// It records the pictures already decoded for the tile rather than copying the phone's video,
/// because a copied stream can only start on a keyframe, and an iPhone sends one only when
/// mirroring starts, the screen wakes or it rotates. Re-compressing lets a recording start the
/// moment it's asked for.
///
/// The video is a square, sized when the file starts to hold the phone's picture either way up,
/// so turning the phone doesn't start a new file: each picture is scaled to fit it, upright with
/// black bars at the sides, sideways with bars above and below. (Turning can change the picture's
/// longer side, not just swap its width and height: an iPhone sends 498×1080 upright but
/// 1920×884 sideways.) A new file starts when a new connection begins. Frames are timed from the stream's own timestamps where it has them
/// (`RecordingClock`), not their bursty arrival.
///
/// Files are written in fragments every couple of seconds, so a file cut short (the app quits
/// unexpectedly, or the encoder fails) still plays up to its last fragment. If the writer fails
/// or the encoder stops taking pictures, that file is closed and the next one starts a moment
/// later, rather than the slot showing it's recording while nothing gets written.
///
/// Not thread-safe: the slot calls it under its own lock.
final class SlotRecorder {
    private let folder: URL
    private let createFolder: Bool
    private let pendingWrites: DispatchGroup?
    private var writer: AVAssetWriter?
    private var input: AVAssetWriterInput?
    private var adaptor: AVAssetWriterInputPixelBufferAdaptor?
    /// The square video's side, in pixels.
    private var side: Int?
    /// Fits each picture into the square, with black bars.
    private var transfer: VTPixelTransferSession?
    private var canvasPool: CVPixelBufferPool?
    var source: RecordingSource
    private var parts = RecordingParts()
    private var codec = RecordingCodec()
    private var fileUsesHEVC = true
    private var pictures = 0
    /// Keep this name for the same source until a file actually takes a picture.
    private var pendingURL: URL?
    /// The recording's name without its part number, e.g. "iPhone 2026-10-11 21.05.33", picked
    /// when its first file starts so no other recording has it.
    private var stem = ""
    private var clock = RecordingClock()
    /// When the encoder began refusing pictures (`append`'s arrival), to notice one that has
    /// stopped; nil while it's taking them.
    private var refusingSince: Double?
    /// After a failure, no new file starts before this arrival time, so a failure that repeats
    /// doesn't make a file per picture.
    private var retryAfter = 0.0

    /// An encoder that has refused every picture for this long counts as stuck.
    static let stallLimit = 5.0
    static let retryDelay = 2.0

    /// Fine enough that frames a few milliseconds apart never share a time.
    static let timescale: CMTimeScale = 90_000

    /// The file being written, if any.
    private(set) var currentURL: URL?
    /// Called (on any thread) with a message when writing fails.
    var onError: ((String) -> Void)?
    /// Called (on the thread that appends pictures) when a picture is written again after a failure.
    var onRecovered: (() -> Void)?
    /// Whether something failed since the last picture that was written. Set from `finishWriting`'s
    /// handler as well as the appending thread, so behind a lock.
    private var failing = false
    private let failingLock = NSLock()

    init(folder: URL, source: RecordingSource, createFolder: Bool = true, pendingWrites: DispatchGroup? = nil) {
        self.folder = folder
        self.source = source
        self.createFolder = createFolder
        self.pendingWrites = pendingWrites
    }

    /// Adds a decoded picture stamped `rtpTimestamp` (nil if unknown) that arrived at `arrival`
    /// (seconds of `DispatchTime` uptime).
    func append(image: CVImageBuffer, rtpTimestamp: UInt32?, arrival: Double) {
        let width = CVPixelBufferGetWidth(image)
        let height = CVPixelBufferGetHeight(image)
        if writer != nil, parts.needsNewFile(for: source) { endFile(at: arrival) }
        if let writer, writer.status != .writing {
            // Failed between pictures (e.g. the encoder was lost while the Mac slept).
            abandonFile(writer, at: arrival)
        }
        if writer == nil {
            guard arrival >= retryAfter else { return }
            clock = RecordingClock()
            startFile(side: Self.side(width: width, height: height), format: CVPixelBufferGetPixelFormatType(image), at: arrival)
        }
        guard let writer, let input, let adaptor else { return }
        guard input.isReadyForMoreMediaData else {
            // Dropped; the encoder keeps up with a phone easily, so this is rare. One that has
            // refused every picture for seconds is stuck: close the file and start another.
            let since = refusingSince ?? arrival
            refusingSince = since
            if arrival - since > Self.stallLimit {
                abandonFile(writer, at: arrival, message: "the encoder stopped taking pictures; starting a new file")
            }
            return
        }
        refusingSince = nil
        guard let squared = fitted(image) else {
            report("couldn't fit a \(width)×\(height) picture into the recording")
            transfer = nil
            canvasPool = nil
            endFile(at: arrival)
            retryAfter = arrival + Self.retryDelay
            return
        }
        let time = CMTime(seconds: clock.time(rtp: rtpTimestamp, arrival: arrival), preferredTimescale: Self.timescale)
        if !adaptor.append(squared, withPresentationTime: time) {
            abandonFile(writer, at: arrival)
            return
        }
        pictures += 1
        pendingURL = nil
        let recovered = failingLock.withLock {
            defer { failing = false }
            return failing
        }
        if recovered { onRecovered?() }
    }

    /// Reports a failure, which the slot shows until a picture is written again.
    private func report(_ message: String) {
        failingLock.withLock { failing = true }
        onError?(message)
    }

    /// Close the file after an encoder failure and give the next one a moment before it starts.
    private func abandonFile(_ writer: AVAssetWriter, at arrival: Double, message: String? = nil) {
        codec.fileFailed(hevc: fileUsesHEVC, pictures: pictures)
        if let message { report(message) } else { fail(writer) }
        endFile(at: arrival, failureReported: true)
        retryAfter = arrival + Self.retryDelay
    }

    /// The square's side for a recording whose first picture is this size: long enough for the
    /// phone turned the other way too. The stream fits a 16:9 box, so an upright picture's height
    /// is the box's height and a sideways one may be up to 16/9 of that wide (1080 → 1920). Capped
    /// at 2560, within what H.264 encoders take too, so Sharper Picture's 3840-wide landscape is
    /// scaled down a little. Even, as the encoders need.
    static func side(width: Int, height: Int) -> Int {
        let long = max(width, height)
        let roomy = height > width ? max(long, long * 16 / 9) : long
        return min(roomy, 2560) & ~1
    }

    /// The picture centred in a square buffer, scaled to fit if needed, with black around it.
    private func fitted(_ image: CVImageBuffer) -> CVPixelBuffer? {
        guard let transfer, let canvasPool else { return nil }
        var output: CVPixelBuffer?
        CVPixelBufferPoolCreatePixelBuffer(kCFAllocatorDefault, canvasPool, &output)
        guard let output, VTPixelTransferSessionTransferImage(transfer, from: image, to: output) == noErr else { return nil }
        return output
    }

    /// A file can still be finishing after its recorder or slot has gone away.
    private static let finishing = DispatchGroup()

    static func waitForFinishes() {
        // Longer than any one recorder needs to close its file.
        _ = finishing.wait(timeout: .now() + 16)
    }

    /// Finishes the current file but keeps recording: the next picture starts a new one.
    func endFile() {
        endFile(at: Double(DispatchTime.now().uptimeNanoseconds) / 1e9)
    }

    private func endFile(at arrival: Double, failureReported: Bool = false) {
        guard let writer, let input else { return }
        self.writer = nil
        self.input = nil
        adaptor = nil
        side = nil
        currentURL = nil
        if pendingWrites != nil, !failureReported, writer.status == .failed { fail(writer) }
        if pictures == 0 {
            discardEmptyFile(writer)
            return
        }
        guard writer.status == .writing else { return }
        input.markAsFinished()
        // Keep the last picture on screen until now, e.g. through a still screen that sent no frames.
        writer.endSession(atSourceTime: CMTime(seconds: clock.time(atArrival: arrival), preferredTimescale: Self.timescale))
        Self.finishing.enter()
        pendingWrites?.enter()
        // Keep Lite's error callback alive until its last file has finished.
        let reportingRecorder = pendingWrites == nil ? nil : self
        writer.finishWriting { [weak self, pendingWrites, reportingRecorder] in
            defer {
                pendingWrites?.leave()
                Self.finishing.leave()
            }
            if writer.status == .failed { (reportingRecorder ?? self)?.fail(writer) }
        }
    }

    private func discardEmptyFile(_ writer: AVAssetWriter) {
        if writer.status == .writing { writer.cancelWriting() }
        try? FileManager.default.removeItem(at: writer.outputURL)
    }

    private func startFile(side: Int, format: OSType, at arrival: Double) {
        // If this one can't start either, wait before trying again.
        retryAfter = arrival + Self.retryDelay
        if transfer == nil {
            let status = VTPixelTransferSessionCreate(allocator: kCFAllocatorDefault, pixelTransferSessionOut: &transfer)
            guard status == noErr, let transfer else {
                transfer = nil
                report("couldn't set up the recording picture resizer (error \(status))")
                return
            }
            VTSessionSetProperty(transfer, key: kVTPixelTransferPropertyKey_ScalingMode, value: kVTScalingMode_Letterbox)
        }
        let attributes: [CFString: Any] = [
            kCVPixelBufferPixelFormatTypeKey: format,
            kCVPixelBufferWidthKey: side,
            kCVPixelBufferHeightKey: side,
            kCVPixelBufferIOSurfacePropertiesKey: [CFString: Any](),
        ]
        canvasPool = nil
        let status = CVPixelBufferPoolCreate(kCFAllocatorDefault, nil, attributes as CFDictionary, &canvasPool)
        guard status == kCVReturnSuccess, canvasPool != nil else {
            report("couldn't create the recording picture buffers (error \(status))")
            return
        }

        let url: URL
        if let pendingURL, !parts.needsNewFile(for: source) {
            url = pendingURL
        } else {
            let part = parts.beginFile(for: source)
            if part == 1 {
                stem = UniqueFileNames.claim(Self.stem(base: source.name, startedAt: Date()), in: folder, fileExtension: "mov")
            }
            url = folder.appendingPathComponent(Self.fileName(stem: stem, part: part))
            pendingURL = url
        }
        if createFolder {
            try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        }
        do {
            let writer = try AVAssetWriter(outputURL: url, fileType: .mov)
            writer.movieTimeScale = Self.timescale
            writer.movieFragmentInterval = CMTime(seconds: 2, preferredTimescale: 600)
            let hevc = codec.useHEVC && writer.canApply(outputSettings: Self.videoSettings(side: side), forMediaType: .video)
            let input = AVAssetWriterInput(mediaType: .video, outputSettings: Self.videoSettings(side: side, hevc: hevc))
            input.mediaTimeScale = Self.timescale
            input.expectsMediaDataInRealTime = true
            guard writer.canAdd(input) else {
                report("couldn't record a \(side)×\(side) video")
                discardEmptyFile(writer)
                return
            }
            writer.add(input)
            let adaptor = AVAssetWriterInputPixelBufferAdaptor(assetWriterInput: input, sourcePixelBufferAttributes: nil)
            guard writer.startWriting() else {
                codec.fileFailed(hevc: hevc, pictures: 0)
                fail(writer)
                discardEmptyFile(writer)
                return
            }
            writer.startSession(atSourceTime: .zero)
            self.writer = writer
            self.input = input
            self.adaptor = adaptor
            self.side = side
            fileUsesHEVC = hevc
            pictures = 0
            currentURL = url
            refusingSince = nil
            // Started: the next file (e.g. after the phone rotates) may start at once.
            retryAfter = 0
        } catch {
            report("couldn't create \(url.lastPathComponent): \(error.localizedDescription)")
        }
    }

    /// HEVC (H.265) in a `side`-pixel square: QuickTime, Photos and editors on Macs and iPhones
    /// play it, and it needs about half H.264's bitrate for the same picture. A phone's screen is
    /// mostly still, so about 5 Mbps for a 1920 square (a 16:9 picture that wide; the black bars
    /// cost almost nothing) looks like what the phone sent, a third of H.264's 15 Mbps before.
    /// `hevc` false gives H.264 at that 15 Mbps if HEVC is unavailable or fails to start.
    static func videoSettings(side: Int, hevc: Bool = true) -> [String: Any] {
        let pixels = Double(side * side * 9 / 16) * 60
        let bitsPerSecond = hevc ? max(2_500_000, pixels * 0.04) : max(4_000_000, pixels * 0.12)
        return [
            AVVideoCodecKey: hevc ? AVVideoCodecType.hevc : AVVideoCodecType.h264,
            AVVideoWidthKey: side,
            AVVideoHeightKey: side,
            AVVideoCompressionPropertiesKey: [
                AVVideoAverageBitRateKey: bitsPerSecond,
                AVVideoProfileLevelKey: hevc ? kVTProfileLevel_HEVC_Main_AutoLevel as String : AVVideoProfileLevelH264HighAutoLevel,
                AVVideoExpectedSourceFrameRateKey: 60,
                // A keyframe every 2 seconds so players can jump around the file.
                AVVideoMaxKeyFrameIntervalDurationKey: 2,
                AVVideoAllowFrameReorderingKey: false,
            ] as [String: Any],
        ]
    }

    private func fail(_ writer: AVAssetWriter) {
        report("recording failed: \(writer.error?.localizedDescription ?? "unknown error")")
    }

    /// "iPhone 2026-10-11 21.05.33": the phone's name and when the recording started.
    static func stem(base: String, startedAt: Date) -> String {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyy-MM-dd HH.mm.ss"
        let safe = base.replacingOccurrences(of: "/", with: "-").replacingOccurrences(of: ":", with: "-")
        return "\(safe) \(formatter.string(from: startedAt))"
    }

    /// "iPhone 2026-10-11 21.05.33.mov", then "… part 2.mov" and so on.
    static func fileName(stem: String, part: Int) -> String {
        stem + (part > 1 ? " part \(part)" : "") + ".mov"
    }
}
