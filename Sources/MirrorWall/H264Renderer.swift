import AVFoundation
import CoreMedia
import MirrorCore
import VideoToolbox

/// Decodes H.264 or H.265 frames once with VideoToolbox and shows each picture in any number of
/// AVSampleBufferDisplayLayers, so a slot can appear in its tile and in its own window at once.
///
/// Frames are shown the moment they arrive (no timestamp sync), which is what keeps the
/// picture alive after a phone sleeps and wakes. With `smoothMotion`, each picture instead waits
/// a moment and is shown at the pace the phone captured it (see `PlayoutClock`).
///
/// `render` and `reset` run on the slot's UDP thread or after it has stopped; layers are added
/// and removed on the main thread.
final class H264Renderer {
    private var codec: VideoCodec = .h264
    /// H.265 only.
    private var vps: [UInt8]?
    private var sps: [UInt8]?
    private var pps: [UInt8]?
    private var formatDescription: CMVideoFormatDescription?
    private var session: VTDecompressionSession?
    private let useHardwareDecoding: () -> Bool
    /// The choice at the last keyframe, also used when recovering between keyframes.
    private var hardwareDecoding = true
    private var waitingForKeyframe = true

    // Recovering a decoder that rejects every frame. UDP thread only:
    /// Frames handed to the decoder since the last keyframe or quiet spell, while that's few enough.
    private var recent: [RecentFrame] = []
    private var recentBytes = 0
    /// False once `recent` overflowed: it no longer goes back to a restart point.
    private var recentComplete = true
    private var lastFrameArrival: Double?
    /// How many more frames to describe in the log after a quiet spell.
    private var framesToDescribe = 0
    /// True from the decoder rejecting frame after frame until pictures decode again.
    private var pictureStuck = false
    /// Whether this stuck spell has already tried playing `recent` to a new decoder.
    private var replayTried = false
    // Guarded by `lock` (decoder results arrive on VideoToolbox's threads):
    /// Bumped with each new decoder, so late results from an old one are ignored.
    private var decoderEpoch = 0
    private var failureStreak = 0
    private var successStreak = 0
    private var lastFailure: OSStatus = noErr
    private var recoveryRequested = false

    private struct RecentFrame {
        let frame: H264Frame
        let videoNALs: [[UInt8]]
        let arrival: Double
    }

    /// Rejected frames in a row before the decoder is started again (a fraction of a second).
    static let failureLimit = 8
    /// Decoded frames in a row that end a stuck spell.
    static let successesToRecover = 5
    /// A pause in the video this long, seconds, marks where a phone resumed its stream.
    static let restartGap = 2.0
    static let recentFrameLimit = 300
    static let recentByteLimit = 12_000_000
    /// Frames described in the log after each quiet spell, to show what a phone sends on resuming.
    static let framesDescribedAfterGap = 5

    /// A line for the slot's log. Called on the UDP thread.
    var onLog: ((String) -> Void)?
    /// Called on the UDP thread with true when frames keep arriving but none can be decoded (the
    /// picture is stuck on the last one), and false once they decode again.
    var onPictureStuck: ((Bool) -> Void)?

    private let lock = NSLock()
    // Guarded by `lock`.
    private var sessionDecoderDescription: String?
    private var layers: [AVSampleBufferDisplayLayer] = []
    private var lastPicture: CMSampleBuffer?
    private var pictureFormat: CMVideoFormatDescription?
    private var smoothing = false
    private var playout = PlayoutClock()
    /// Counts pictures, so one held back can't replace a later one already shown.
    private var pictureNumber = 0
    private var shownNumber = 0
    /// Since the last `takeCounts()`, for the once-a-second log line.
    private var counts = Counts()
    private let playoutQueue = DispatchQueue(label: "Mirror Wall playout", qos: .userInteractive)

    init(useHardwareDecoding: @escaping () -> Bool = { true }) {
        self.useHardwareDecoding = useHardwareDecoding
    }

    /// Shows pictures at the pace the phone captured them, about a tenth of a second later,
    /// rather than as Wi-Fi delivers them.
    var smoothMotion: Bool {
        get { lock.withLock { smoothing } }
        set {
            lock.withLock {
                smoothing = newValue
                playout.reset()
            }
        }
    }

    /// Current picture size in pixels, once known.
    var dimensions: CMVideoDimensions? {
        formatDescription.map(CMVideoFormatDescriptionGetDimensions)
    }

    /// Where this session decodes pictures, for Stats for Nerds. Read from any thread.
    var decoderDescription: String? {
        lock.withLock { sessionDecoderDescription }
    }

    /// Called with each decoded picture and its frame's RTP timestamp, for recording. Runs on
    /// the decoder's thread.
    var onPicture: ((_ image: CVImageBuffer, _ rtpTimestamp: UInt32) -> Void)?

    /// Called with each picture as it goes on screen (after Smoother Motion's wait), e.g. to send
    /// it to OBS. Called with the renderer's lock held, so it must return quickly. Can be set from
    /// any thread, including while pictures are being shown.
    var onShow: ((CVImageBuffer) -> Void)? {
        get { lock.withLock { showHandler } }
        set { lock.withLock { showHandler = newValue } }
    }
    /// Guarded by `lock`.
    private var showHandler: ((CVImageBuffer) -> Void)?

    /// The picture on screen now, if any, e.g. to start a recording with.
    var currentImage: CVImageBuffer? {
        lock.lock()
        defer { lock.unlock() }
        return lastPicture.flatMap(CMSampleBufferGetImageBuffer)
    }

    /// The stream's codec, profile and level, e.g. "H.264 High 4.2". Read on the UDP thread.
    var codecDescription: String? {
        switch codec {
        case .h264: return sps.map(h264Description(sps:))
        case .hevc: return sps.map(hevcDescription(sps:))
        }
    }

    /// A new layer showing this slot's picture, starting with the latest one.
    func makeLayer() -> AVSampleBufferDisplayLayer {
        let layer = AVSampleBufferDisplayLayer()
        layer.videoGravity = .resizeAspect
        layer.backgroundColor = CGColor(gray: 0, alpha: 1)
        lock.lock()
        layers.append(layer)
        let picture = lastPicture
        lock.unlock()
        if let picture { layer.sampleBufferRenderer.enqueue(picture) }
        return layer
    }

    /// Puts the latest picture into a layer again, e.g. when its view is shown after being hidden.
    func refresh(_ layer: AVSampleBufferDisplayLayer) {
        lock.lock()
        let picture = lastPicture
        lock.unlock()
        guard let picture else { return }
        layer.sampleBufferRenderer.flush()
        layer.sampleBufferRenderer.enqueue(picture)
    }

    func removeLayer(_ layer: AVSampleBufferDisplayLayer) {
        lock.lock()
        layers.removeAll { $0 === layer }
        lock.unlock()
        layer.sampleBufferRenderer.flush(removingDisplayedImage: true, completionHandler: nil)
    }

    /// Decodes a frame that arrived at `arrival` (seconds of `DispatchTime` uptime). Returns true
    /// if it was handed to the decoder.
    @discardableResult
    func render(_ frame: H264Frame, arrival: Double) -> Bool {
        if frame.codec != codec {
            // The receiver restarted in the other mode: forget the old stream entirely.
            codec = frame.codec
            vps = nil
            sps = nil
            pps = nil
            formatDescription = nil
            invalidateSession()
        }
        var videoNALs: [[UInt8]] = []
        var parametersChanged = false
        for nal in frame.nalUnits {
            switch ParameterSet(nal, codec: codec) {
            case .vps:
                if nal != vps { vps = nal; parametersChanged = true }
            case .sps:
                if nal != sps { sps = nal; parametersChanged = true }
            case .pps:
                if nal != pps { pps = nal; parametersChanged = true }
            case .skip:
                continue
            case .none:
                videoNALs.append(nal)
            }
        }

        if parametersChanged || formatDescription == nil {
            // New stream or rotation: a fresh decoder that starts at the next keyframe.
            if let description = makeFormatDescription() {
                formatDescription = description
                invalidateSession()
                clearRecent()
            }
        }

        guard let formatDescription, !videoNALs.isEmpty else { return false }
        let isKeyframe = frame.isKeyframe

        // Frames after a quiet spell (a phone resuming its stream) or from a keyframe on are kept
        // for a while, so a decoder that loses its way can start again from there.
        let gap = lastFrameArrival.map { arrival - $0 } ?? 0
        lastFrameArrival = arrival
        if gap >= Self.restartGap || isKeyframe { clearRecent() }
        if gap >= Self.restartGap {
            // Each resume is a new chance to play the decoder a restart, even mid stuck spell.
            replayTried = false
            framesToDescribe = Self.framesDescribedAfterGap
        }
        if framesToDescribe > 0 {
            framesToDescribe -= 1
            onLog?("Mirror Wall app: frame \(Self.framesDescribedAfterGap - framesToDescribe) after the gap: "
                   + describe(frame) + (waitingForKeyframe ? ", decoder waiting for a keyframe" : ""))
        }

        checkPictureBack()
        if lock.withLock({ recoveryRequested }) {
            recoverDecoder(format: formatDescription)
        }

        // Keep the current decoder going until this slot has a keyframe for the new one.
        if isKeyframe {
            let useGpu = useHardwareDecoding()
            if useGpu != hardwareDecoding, session != nil {
                invalidateSession()
            }
            hardwareDecoding = useGpu
        }

        if waitingForKeyframe {
            guard isKeyframe else { return false }
            waitingForKeyframe = false
        }
        remember(frame, videoNALs: videoNALs, arrival: arrival)
        return decode(frame, videoNALs: videoNALs, arrival: arrival, format: formatDescription)
    }

    /// Hands one frame to the decoder. Returns true if the decoder took it.
    private func decode(_ frame: H264Frame, videoNALs: [[UInt8]], arrival: Double,
                        format: CMVideoFormatDescription, replaying: Bool = false) -> Bool {
        guard let session = session ?? makeSession(format: format),
              let sample = Self.makeSampleBuffer(avcc: avccData(for: videoNALs), format: format) else {
            return false
        }
        let epoch = lock.withLock { decoderEpoch }
        let status = VTDecompressionSessionDecodeFrame(
            session, sampleBuffer: sample, flags: [._1xRealTimePlayback], infoFlagsOut: nil
        ) { [weak self] status, _, imageBuffer, _, _ in
            guard let self else { return }
            guard status == noErr, let imageBuffer else {
                self.decodeFailed(status, epoch: epoch)
                return
            }
            self.lock.withLock {
                self.counts.decoded += 1
                if epoch == self.decoderEpoch {
                    self.failureStreak = 0
                    self.successStreak += 1
                }
            }
            // Replayed frames rebuild the decoder without showing or recording them again.
            guard !replaying else { return }
            self.present(imageBuffer, rtpTimestamp: frame.timestamp, arrival: arrival)
            self.onPicture?(imageBuffer, frame.timestamp)
        }
        if status != noErr {
            decodeFailed(status, epoch: epoch)
        }
        if status == kVTInvalidSessionErr {
            // The Mac slept or the GPU changed: start over at the next keyframe.
            invalidateSession()
        }
        return status == noErr
    }

    /// Any thread: counts a frame the decoder rejected. After several in a row, asks for the
    /// decoder to be started again with the next frame.
    private func decodeFailed(_ status: OSStatus, epoch: Int) {
        lock.withLock {
            counts.decodeErrors += 1
            counts.lastDecodeError = status
            // A frame sent to a decoder that has since been replaced says nothing about the new one.
            guard epoch == decoderEpoch else { return }
            successStreak = 0
            failureStreak += 1
            lastFailure = status
            if failureStreak >= Self.failureLimit { recoveryRequested = true }
        }
    }

    /// UDP thread: the decoder has rejected frame after frame (seen with an iPhone resuming its
    /// stream, until the phone reconnected). Says so, then starts a new decoder: first by playing
    /// it the frames since the stream last restarted, and if that fails too, from the next keyframe.
    private func recoverDecoder(format: CMVideoFormatDescription) {
        let (streak, status) = lock.withLock { () -> (Int, OSStatus) in
            let taken = (failureStreak, lastFailure)
            recoveryRequested = false
            failureStreak = 0
            successStreak = 0
            return taken
        }
        if !pictureStuck {
            pictureStuck = true
            replayTried = false
            onPictureStuck?(true)
        }
        invalidateSession()
        if !replayTried, recentComplete, !recent.isEmpty {
            replayTried = true
            waitingForKeyframe = false
            onLog?("Mirror Wall app: the decoder rejected \(streak) frames in a row (error \(status)); "
                   + "starting a new decoder and playing it the last \(recent.count) frames again")
            for item in recent {
                _ = decode(item.frame, videoNALs: item.videoNALs, arrival: item.arrival, format: format, replaying: true)
            }
        } else {
            onLog?("Mirror Wall app: the decoder rejected \(streak) frames in a row (error \(status)); "
                   + "starting a new decoder at the phone's next keyframe")
        }
    }

    /// UDP thread: ends a stuck spell once pictures decode again.
    private func checkPictureBack() {
        guard pictureStuck, lock.withLock({ successStreak }) >= Self.successesToRecover else { return }
        pictureStuck = false
        onLog?("Mirror Wall app: pictures are decoding again")
        onPictureStuck?(false)
    }

    /// UDP thread: keeps a frame handed to the decoder, for starting again from.
    private func remember(_ frame: H264Frame, videoNALs: [[UInt8]], arrival: Double) {
        guard recentComplete else { return }
        let bytes = videoNALs.reduce(0) { $0 + $1.count }
        guard recent.count < Self.recentFrameLimit, recentBytes + bytes <= Self.recentByteLimit else {
            // Too long since a restart point to play it all again.
            recent = []
            recentBytes = 0
            recentComplete = false
            return
        }
        recent.append(RecentFrame(frame: frame, videoNALs: videoNALs, arrival: arrival))
        recentBytes += bytes
    }

    private func clearRecent() {
        recent = []
        recentBytes = 0
        recentComplete = true
    }

    /// "NAL types 32,33,34,19, 98.2 KB, keyframe", for the log.
    private func describe(_ frame: H264Frame) -> String {
        let types = frame.nalUnits.map { nal -> String in
            switch frame.codec {
            case .hevc: return HEVCNALType.of(nal).map { String($0) } ?? "?"
            case .h264: return nal.first.map { String($0 & 0x1F) } ?? "?"
            }
        }
        let bytes = frame.nalUnits.reduce(0) { $0 + $1.count }
        return "NAL types \(types.joined(separator: ",")), " + String(format: "%.1f KB", Double(bytes) / 1000)
            + (frame.isKeyframe ? ", keyframe" : "")
    }

    /// What happened to frames since the last call: decoded, failed to decode, put on screen.
    struct Counts {
        var decoded = 0
        var decodeErrors = 0
        var lastDecodeError: OSStatus = noErr
        var shown = 0
        /// Times a display layer had failed or stalled and had to be flushed.
        var layerResets = 0
    }

    /// Returns the counts since the last call and starts new ones. Call on the UDP thread.
    func takeCounts() -> (counts: Counts, waitingForKeyframe: Bool) {
        lock.lock()
        let taken = counts
        counts = Counts()
        lock.unlock()
        return (taken, waitingForKeyframe)
    }

    /// Clears the picture, e.g. when the slot stops. Only call it once rendering has stopped.
    func reset() {
        invalidateSession()
        vps = nil
        sps = nil
        pps = nil
        formatDescription = nil
        clearRecent()
        lastFrameArrival = nil
        framesToDescribe = 0
        pictureStuck = false
        replayTried = false
        lock.lock()
        let current = layers
        lastPicture = nil
        pictureFormat = nil
        playout.reset()
        shownNumber = pictureNumber
        lock.unlock()
        for layer in current {
            layer.sampleBufferRenderer.flush(removingDisplayedImage: true, completionHandler: nil)
        }
    }

    private func makeSession(format: CMVideoFormatDescription) -> VTDecompressionSession? {
        let attributes: [CFString: Any] = [kCVPixelBufferIOSurfacePropertiesKey: [CFString: Any]()]
        let specification = hardwareDecoding ? nil :
            [kVTVideoDecoderSpecification_EnableHardwareAcceleratedVideoDecoder: false] as CFDictionary
        var newSession: VTDecompressionSession?
        let status = VTDecompressionSessionCreate(
            allocator: kCFAllocatorDefault,
            formatDescription: format,
            decoderSpecification: specification,
            imageBufferAttributes: attributes as CFDictionary,
            outputCallback: nil,
            decompressionSessionOut: &newSession
        )
        guard status == noErr, let newSession else { return nil }
        VTSessionSetProperty(newSession, key: kVTDecompressionPropertyKey_RealTime, value: kCFBooleanTrue)
        var value: Unmanaged<CFTypeRef>?
        let propertyStatus = VTSessionCopyProperty(
            newSession, key: kVTDecompressionPropertyKey_UsingHardwareAcceleratedVideoDecoder,
            allocator: kCFAllocatorDefault, valueOut: &value
        )
        let usesGpu = propertyStatus == noErr && (value?.takeRetainedValue() as? Bool) == true
        session = newSession
        lock.withLock { sessionDecoderDescription = usesGpu ? "GPU (VideoToolbox)" : "CPU" }
        if !hardwareDecoding {
            onLog?("Mirror Wall app: Decoding on the CPU because GPU decoding is off.")
        }
        return newSession
    }

    private func invalidateSession() {
        if let session { VTDecompressionSessionInvalidate(session) }
        session = nil
        waitingForKeyframe = true
        lock.withLock {
            sessionDecoderDescription = nil
            decoderEpoch += 1
            failureStreak = 0
            successStreak = 0
            recoveryRequested = false
        }
    }

    /// Shows a decoded picture now or, with Smoother Motion, when it's due.
    private func present(_ imageBuffer: CVImageBuffer, rtpTimestamp: UInt32, arrival: Double) {
        lock.lock()
        pictureNumber += 1
        let number = pictureNumber
        guard smoothing else {
            show(imageBuffer, number: number)
            lock.unlock()
            return
        }
        let due = playout.due(rtp: rtpTimestamp, arrival: arrival)
        lock.unlock()
        playoutQueue.asyncAfter(deadline: DispatchTime(uptimeNanoseconds: UInt64(max(due, 0) * 1e9))) { [weak self] in
            guard let self else { return }
            self.lock.withLock { self.show(imageBuffer, number: number) }
        }
    }

    /// Hands a decoded picture to every layer. Call with `lock` held.
    private func show(_ imageBuffer: CVImageBuffer, number: Int) {
        guard number > shownNumber else { return }
        shownNumber = number
        showHandler?(imageBuffer)
        if pictureFormat.map({ !CMVideoFormatDescriptionMatchesImageBuffer($0, imageBuffer: imageBuffer) }) ?? true {
            var format: CMVideoFormatDescription?
            CMVideoFormatDescriptionCreateForImageBuffer(allocator: kCFAllocatorDefault, imageBuffer: imageBuffer, formatDescriptionOut: &format)
            pictureFormat = format
        }
        guard let pictureFormat else { return }
        var timing = CMSampleTimingInfo(duration: .invalid, presentationTimeStamp: .invalid, decodeTimeStamp: .invalid)
        var picture: CMSampleBuffer?
        CMSampleBufferCreateReadyWithImageBuffer(
            allocator: kCFAllocatorDefault,
            imageBuffer: imageBuffer,
            formatDescription: pictureFormat,
            sampleTiming: &timing,
            sampleBufferOut: &picture
        )
        guard let picture else { return }
        Self.markDisplayImmediately(picture)
        lastPicture = picture
        counts.shown += 1
        for layer in layers {
            let renderer = layer.sampleBufferRenderer
            if renderer.status == .failed || renderer.requiresFlushToResumeDecoding {
                counts.layerResets += 1
                renderer.flush()
            }
            renderer.enqueue(picture)
        }
    }

    /// What a NAL unit is to the decoder setup: a parameter set, something to leave out, or
    /// (nil) picture data to decode.
    private enum ParameterSet {
        case vps, sps, pps, skip

        init?(_ nal: [UInt8], codec: VideoCodec) {
            switch codec {
            case .h264:
                switch H264NALType(of: nal) {
                case .sps: self = .sps
                case .pps: self = .pps
                case .accessUnitDelimiter, .none: self = .skip
                default: return nil
                }
            case .hevc:
                guard let type = HEVCNALType.of(nal) else { self = .skip; return }
                switch type {
                case HEVCNALType.vps: self = .vps
                case HEVCNALType.sps: self = .sps
                case HEVCNALType.pps: self = .pps
                case HEVCNALType.accessUnitDelimiter: self = .skip
                default: return nil
                }
            }
        }
    }

    /// The decoder's format from the current parameter sets, once there are enough of them.
    private func makeFormatDescription() -> CMVideoFormatDescription? {
        guard let sps, let pps else { return nil }
        let sets: [[UInt8]]
        switch codec {
        case .h264: sets = [sps, pps]
        case .hevc:
            guard let vps else { return nil }
            sets = [vps, sps, pps]
        }
        // Copies the sets into one buffer, so their pointers stay valid for the call.
        let joined = sets.flatMap { $0 }
        var description: CMFormatDescription?
        let status = joined.withUnsafeBufferPointer { buffer -> OSStatus in
            var offset = 0
            var pointers: [UnsafePointer<UInt8>] = []
            for set in sets {
                pointers.append(buffer.baseAddress! + offset)
                offset += set.count
            }
            let sizes = sets.map(\.count)
            switch codec {
            case .h264:
                return CMVideoFormatDescriptionCreateFromH264ParameterSets(
                    allocator: kCFAllocatorDefault,
                    parameterSetCount: sets.count,
                    parameterSetPointers: pointers,
                    parameterSetSizes: sizes,
                    nalUnitHeaderLength: 4,
                    formatDescriptionOut: &description
                )
            case .hevc:
                return CMVideoFormatDescriptionCreateFromHEVCParameterSets(
                    allocator: kCFAllocatorDefault,
                    parameterSetCount: sets.count,
                    parameterSetPointers: pointers,
                    parameterSetSizes: sizes,
                    nalUnitHeaderLength: 4,
                    extensions: nil,
                    formatDescriptionOut: &description
                )
            }
        }
        return status == noErr ? description : nil
    }

    private static func makeSampleBuffer(avcc: [UInt8], format: CMVideoFormatDescription) -> CMSampleBuffer? {
        var blockBuffer: CMBlockBuffer?
        var status = CMBlockBufferCreateWithMemoryBlock(
            allocator: kCFAllocatorDefault,
            memoryBlock: nil,
            blockLength: avcc.count,
            blockAllocator: kCFAllocatorDefault,
            customBlockSource: nil,
            offsetToData: 0,
            dataLength: avcc.count,
            flags: 0,
            blockBufferOut: &blockBuffer
        )
        guard status == kCMBlockBufferNoErr, let blockBuffer else { return nil }
        status = avcc.withUnsafeBytes {
            CMBlockBufferReplaceDataBytes(with: $0.baseAddress!, blockBuffer: blockBuffer, offsetIntoDestination: 0, dataLength: avcc.count)
        }
        guard status == kCMBlockBufferNoErr else { return nil }

        var sampleBuffer: CMSampleBuffer?
        var sampleSize = avcc.count
        status = CMSampleBufferCreateReady(
            allocator: kCFAllocatorDefault,
            dataBuffer: blockBuffer,
            formatDescription: format,
            sampleCount: 1,
            sampleTimingEntryCount: 0,
            sampleTimingArray: nil,
            sampleSizeEntryCount: 1,
            sampleSizeArray: &sampleSize,
            sampleBufferOut: &sampleBuffer
        )
        guard status == noErr, let sampleBuffer else { return nil }
        return sampleBuffer
    }

    private static func markDisplayImmediately(_ sampleBuffer: CMSampleBuffer) {
        guard let attachments = CMSampleBufferGetSampleAttachmentsArray(sampleBuffer, createIfNecessary: true),
              CFArrayGetCount(attachments) > 0 else { return }
        let dictionary = unsafeBitCast(CFArrayGetValueAtIndex(attachments, 0), to: CFMutableDictionary.self)
        CFDictionarySetValue(
            dictionary,
            Unmanaged.passUnretained(kCMSampleAttachmentKey_DisplayImmediately).toOpaque(),
            Unmanaged.passUnretained(kCFBooleanTrue).toOpaque()
        )
    }
}
