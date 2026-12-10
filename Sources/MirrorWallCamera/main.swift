// Mirror Wall's cameras for the Mac: a Core Media I/O camera extension that Teams, Zoom, FaceTime
// and the other apps list as "Mirror Wall Stage" (1280 x 720, 30 pictures a second) and "Mirror Wall
// Stage (Small)" (640 x 360, 15 a second, for a poor connection). Mirror Wall (the app) draws the
// Stage and pushes each picture into the camera's sink stream; this hands each one on to whichever
// apps are watching. With nothing coming in (Mirror Wall isn't running, or Stage as Camera is off) it
// shows a plain picture saying so, so a camera never looks broken.
//
// Built by scripts/build-app.sh into MirrorWall.app/Contents/Library/SystemExtensions, signed
// with the Developer ID certificate. Mirror Wall asks macOS to activate it (StageCamera.swift).
import CoreMedia
import CoreMediaIO
import CoreText
import CoreVideo
import Foundation
import IOKit.audio
import os

private let log = Logger(subsystem: "com.justfortonks.mirrorwall.camera", category: "camera")

/// One camera: its name, size and speed, the same as on Windows (windows/MirrorCamera). The ids are
/// fixed, so apps that remember "the camera I picked" find it again after an update.
struct CameraSpec {
    let name: String
    let deviceUUID: UUID
    let sourceStreamUUID: UUID
    let sinkStreamUUID: UUID
    let width: Int32
    let height: Int32
    let framesPerSecond: Int32
}

private let standardCamera = CameraSpec(
    name: "Mirror Wall Stage",
    deviceUUID: UUID(uuidString: "6B1B1F8C-3D4E-4B7A-9C55-1D2F0A7E3B91")!,
    sourceStreamUUID: UUID(uuidString: "0C57A6E2-85F1-4B0B-8E9A-5B6F7D1A2C34")!,
    sinkStreamUUID: UUID(uuidString: "D3F4A1B7-2E6C-49A8-B1D5-7C8E9F0A1B25")!,
    width: 1280, height: 720, framesPerSecond: 30
)

private let smallCamera = CameraSpec(
    name: "Mirror Wall Stage (Small)",
    deviceUUID: UUID(uuidString: "A41D7E60-93C2-4B58-8F1A-2E6C0B7D5F13")!,
    sourceStreamUUID: UUID(uuidString: "5B8E2C94-1F07-4D3A-A6C1-90E4D7B3A268")!,
    sinkStreamUUID: UUID(uuidString: "E92A6F18-C405-47B1-9D3E-7A1B5C08F4D6")!,
    width: 640, height: 360, framesPerSecond: 15
)

private func nanoseconds(of time: CMTime) -> UInt64 {
    UInt64(max(0, time.seconds) * Double(NSEC_PER_SEC))
}

// MARK: - The device

final class DeviceSource: NSObject, CMIOExtensionDeviceSource {
    private(set) var device: CMIOExtensionDevice!
    private let spec: CameraSpec

    private var sourceStream: SourceStream!
    private var sinkStream: SinkStream!
    private let queue = DispatchQueue(label: "Mirror Wall camera", qos: .userInteractive)
    private let format: CMFormatDescription
    private let pool: CVPixelBufferPool
    private var waitingPicture: CVPixelBuffer?
    private var timer: DispatchSourceTimer?

    /// How many apps have the camera open, and whether Mirror Wall is feeding it. Only touched on `queue`.
    private var watchers = 0
    private var sinkRunning = false
    private var consuming = false
    private var lastFed = DispatchTime(uptimeNanoseconds: 0)
    private var lastPicture: CVImageBuffer?
    private var fedPictures = 0

    init(spec: CameraSpec) {
        self.spec = spec
        var description: CMFormatDescription?
        CMVideoFormatDescriptionCreate(
            allocator: kCFAllocatorDefault,
            codecType: kCVPixelFormatType_32BGRA,
            width: spec.width,
            height: spec.height,
            extensions: nil,
            formatDescriptionOut: &description
        )
        format = description!
        let attributes: [CFString: Any] = [
            kCVPixelBufferWidthKey: Int(spec.width),
            kCVPixelBufferHeightKey: Int(spec.height),
            kCVPixelBufferPixelFormatTypeKey: kCVPixelFormatType_32BGRA,
            kCVPixelBufferIOSurfacePropertiesKey: [CFString: Any](),
        ]
        var created: CVPixelBufferPool?
        CVPixelBufferPoolCreate(kCFAllocatorDefault, nil, attributes as CFDictionary, &created)
        pool = created!
        super.init()

        device = CMIOExtensionDevice(localizedName: spec.name, deviceID: spec.deviceUUID, legacyDeviceID: spec.deviceUUID.uuidString, source: self)
        let streamFormat = CMIOExtensionStreamFormat(
            formatDescription: format,
            maxFrameDuration: CMTime(value: 1, timescale: spec.framesPerSecond),
            minFrameDuration: CMTime(value: 1, timescale: spec.framesPerSecond),
            validFrameDurations: nil
        )
        sourceStream = SourceStream(device: device, format: streamFormat, spec: spec)
        sinkStream = SinkStream(device: device, format: streamFormat, spec: spec)
        do {
            try device.addStream(sourceStream.stream)
            try device.addStream(sinkStream.stream)
        } catch {
            log.error("Couldn't add the streams of \(spec.name, privacy: .public): \(error.localizedDescription, privacy: .public)")
        }
        queue.async { self.waitingPicture = self.makeWaitingPicture() }
    }

    var availableProperties: Set<CMIOExtensionProperty> { [.deviceTransportType, .deviceModel] }

    func deviceProperties(forProperties properties: Set<CMIOExtensionProperty>) throws -> CMIOExtensionDeviceProperties {
        let state = CMIOExtensionDeviceProperties(dictionary: [:])
        if properties.contains(.deviceTransportType) { state.transportType = kIOAudioDeviceTransportTypeVirtual }
        if properties.contains(.deviceModel) { state.model = spec.name }
        return state
    }

    func setDeviceProperties(_ deviceProperties: CMIOExtensionDeviceProperties) throws {}

    // MARK: Apps watching

    func startWatching() {
        queue.async {
            self.watchers += 1
            log.info("An app opened \(self.spec.name, privacy: .public) (\(self.watchers, privacy: .public) watching)")
            self.updateTimer()
            self.consumeIfNeeded()
        }
    }

    func stopWatching() {
        queue.async {
            self.watchers = max(0, self.watchers - 1)
            log.info("An app closed \(self.spec.name, privacy: .public) (\(self.watchers, privacy: .public) watching)")
            self.updateTimer()
        }
    }

    // MARK: Mirror Wall feeding the sink

    var sinkClient: CMIOExtensionClient?

    func startSink(client: CMIOExtensionClient) {
        queue.async {
            self.sinkClient = client
            self.sinkRunning = true
            self.fedPictures = 0
            log.info("Mirror Wall connected to the sink of \(self.spec.name, privacy: .public)")
            self.consumeIfNeeded()
        }
    }

    func stopSink() {
        queue.async {
            self.sinkRunning = false
            self.consuming = false
            self.sinkClient = nil
            log.info("Mirror Wall left the sink of \(self.spec.name, privacy: .public) after \(self.fedPictures, privacy: .public) pictures")
        }
    }

    /// Takes pictures from Mirror Wall only while an app is watching. When nobody is, Mirror Wall's
    /// queue fills up, which is how it knows to stop drawing the Stage until someone looks.
    private func consumeIfNeeded() {
        guard sinkRunning, watchers > 0, !consuming, let client = sinkClient else { return }
        consuming = true
        sinkStream.stream.consumeSampleBuffer(from: client) { [weak self] buffer, sequence, _, _, error in
            guard let self else { return }
            self.queue.async {
                self.consuming = false
                if let buffer {
                    self.fedPictures += 1
                    self.lastFed = .now()
                    self.lastPicture = CMSampleBufferGetImageBuffer(buffer)
                    if self.watchers > 0 {
                        self.sourceStream.stream.send(buffer, discontinuity: [], hostTimeInNanoseconds: nanoseconds(of: buffer.presentationTimeStamp))
                    }
                    let output = CMIOExtensionScheduledOutput(
                        sequenceNumber: sequence,
                        hostTimeInNanoseconds: nanoseconds(of: CMClockGetTime(CMClockGetHostTimeClock()))
                    )
                    self.sinkStream.stream.notifyScheduledOutputChanged(output)
                } else if let error {
                    log.error("The sink couldn't deliver a picture: \(error.localizedDescription, privacy: .public)")
                }
                self.consumeIfNeeded()
            }
        }
    }

    // MARK: The waiting picture

    /// While apps are watching and Mirror Wall isn't feeding the camera, a picture says why.
    private func updateTimer() {
        if watchers > 0, timer == nil {
            let timer = DispatchSource.makeTimerSource(flags: .strict, queue: queue)
            timer.schedule(deadline: .now(), repeating: 1.0 / Double(spec.framesPerSecond), leeway: .milliseconds(2))
            timer.setEventHandler { [weak self] in self?.tick() }
            timer.resume()
            self.timer = timer
        } else if watchers == 0, let timer {
            timer.cancel()
            self.timer = nil
        }
    }

    private func tick() {
        // Mirror Wall draws a picture whenever someone is watching, so the camera goes quiet only for a
        // moment (it notices a new viewer within half a second). Repeat the last picture through that
        // gap rather than flash the message, and show the message once it's clear nothing is coming.
        let quiet = DispatchTime.now().uptimeNanoseconds - lastFed.uptimeNanoseconds
        // A little over two pictures' time (100 ms at 30 a second).
        let gap = max(100_000_000, 2_000_000_000 / UInt64(spec.framesPerSecond))
        if sinkRunning, quiet < gap { return }
        let picture: CVImageBuffer
        if sinkRunning, quiet < 3_000_000_000, let last = lastPicture {
            picture = last
        } else if let waiting = waitingPicture {
            picture = waiting
        } else {
            return
        }
        var timing = CMSampleTimingInfo(
            duration: CMTime(value: 1, timescale: spec.framesPerSecond),
            presentationTimeStamp: CMClockGetTime(CMClockGetHostTimeClock()),
            decodeTimeStamp: .invalid
        )
        var buffer: CMSampleBuffer?
        CMSampleBufferCreateForImageBuffer(
            allocator: kCFAllocatorDefault,
            imageBuffer: picture,
            dataReady: true,
            makeDataReadyCallback: nil,
            refcon: nil,
            formatDescription: format,
            sampleTiming: &timing,
            sampleBufferOut: &buffer
        )
        if let buffer {
            sourceStream.stream.send(buffer, discontinuity: [], hostTimeInNanoseconds: nanoseconds(of: timing.presentationTimeStamp))
        }
    }

    private func makeWaitingPicture() -> CVPixelBuffer? {
        var created: CVPixelBuffer?
        CVPixelBufferCreate(kCFAllocatorDefault, Int(spec.width), Int(spec.height), kCVPixelFormatType_32BGRA, [kCVPixelBufferIOSurfacePropertiesKey: [CFString: Any]()] as CFDictionary, &created)
        guard let picture = created else { return nil }
        CVPixelBufferLockBaseAddress(picture, [])
        defer { CVPixelBufferUnlockBaseAddress(picture, []) }
        guard let context = CGContext(
            data: CVPixelBufferGetBaseAddress(picture),
            width: Int(spec.width),
            height: Int(spec.height),
            bitsPerComponent: 8,
            bytesPerRow: CVPixelBufferGetBytesPerRow(picture),
            space: CGColorSpace(name: CGColorSpace.sRGB)!,
            bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue
        ) else { return nil }
        context.setFillColor(CGColor(srgbRed: 0.07, green: 0.07, blue: 0.08, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: Int(spec.width), height: Int(spec.height)))
        // Drawn for 1280 x 720 and scaled for the smaller camera.
        let scale = CGFloat(spec.width) / 1280
        draw(spec.name, size: 54 * scale, alpha: 0.95, centerY: 390 * scale, in: context)
        draw("Open Mirror Wall and choose View › Stage as Camera.", size: 28 * scale, alpha: 0.6, centerY: 320 * scale, in: context)
        return picture
    }

    private func draw(_ text: String, size: CGFloat, alpha: CGFloat, centerY: CGFloat, in context: CGContext) {
        let font = CTFontCreateUIFontForLanguage(.system, size, nil) ?? CTFontCreateWithName("Helvetica" as CFString, size, nil)
        let attributes: [NSAttributedString.Key: Any] = [
            NSAttributedString.Key(kCTFontAttributeName as String): font,
            NSAttributedString.Key(kCTForegroundColorAttributeName as String): CGColor(srgbRed: 1, green: 1, blue: 1, alpha: alpha),
        ]
        let line = CTLineCreateWithAttributedString(NSAttributedString(string: text, attributes: attributes))
        let width = CTLineGetTypographicBounds(line, nil, nil, nil)
        context.textPosition = CGPoint(x: (CGFloat(spec.width) - CGFloat(width)) / 2, y: centerY - size / 3)
        CTLineDraw(line, context)
    }
}

// MARK: - The stream apps watch

final class SourceStream: NSObject, CMIOExtensionStreamSource {
    private(set) var stream: CMIOExtensionStream!
    private let device: CMIOExtensionDevice
    private let streamFormat: CMIOExtensionStreamFormat
    private let spec: CameraSpec

    init(device: CMIOExtensionDevice, format: CMIOExtensionStreamFormat, spec: CameraSpec) {
        self.device = device
        streamFormat = format
        self.spec = spec
        super.init()
        stream = CMIOExtensionStream(localizedName: spec.name, streamID: spec.sourceStreamUUID, direction: .source, clockType: .hostTime, source: self)
    }

    var formats: [CMIOExtensionStreamFormat] { [streamFormat] }
    var activeFormatIndex = 0

    var availableProperties: Set<CMIOExtensionProperty> { [.streamActiveFormatIndex, .streamFrameDuration] }

    func streamProperties(forProperties properties: Set<CMIOExtensionProperty>) throws -> CMIOExtensionStreamProperties {
        let state = CMIOExtensionStreamProperties(dictionary: [:])
        if properties.contains(.streamActiveFormatIndex) { state.activeFormatIndex = 0 }
        if properties.contains(.streamFrameDuration) { state.frameDuration = CMTime(value: 1, timescale: spec.framesPerSecond) }
        return state
    }

    func setStreamProperties(_ streamProperties: CMIOExtensionStreamProperties) throws {
        if let index = streamProperties.activeFormatIndex { activeFormatIndex = index }
    }

    func authorizedToStartStream(for client: CMIOExtensionClient) -> Bool { true }

    func startStream() throws { (device.source as? DeviceSource)?.startWatching() }

    func stopStream() throws { (device.source as? DeviceSource)?.stopWatching() }
}

// MARK: - The stream Mirror Wall feeds

final class SinkStream: NSObject, CMIOExtensionStreamSource {
    private(set) var stream: CMIOExtensionStream!
    private let device: CMIOExtensionDevice
    private let streamFormat: CMIOExtensionStreamFormat
    private let spec: CameraSpec
    private var client: CMIOExtensionClient?

    init(device: CMIOExtensionDevice, format: CMIOExtensionStreamFormat, spec: CameraSpec) {
        self.device = device
        streamFormat = format
        self.spec = spec
        super.init()
        stream = CMIOExtensionStream(localizedName: spec.name + " (from Mirror Wall)", streamID: spec.sinkStreamUUID, direction: .sink, clockType: .hostTime, source: self)
    }

    var formats: [CMIOExtensionStreamFormat] { [streamFormat] }
    var activeFormatIndex = 0

    var availableProperties: Set<CMIOExtensionProperty> {
        [.streamActiveFormatIndex, .streamFrameDuration, .streamSinkBufferQueueSize, .streamSinkBuffersRequiredForStartup]
    }

    func streamProperties(forProperties properties: Set<CMIOExtensionProperty>) throws -> CMIOExtensionStreamProperties {
        let state = CMIOExtensionStreamProperties(dictionary: [:])
        if properties.contains(.streamActiveFormatIndex) { state.activeFormatIndex = 0 }
        if properties.contains(.streamFrameDuration) { state.frameDuration = CMTime(value: 1, timescale: spec.framesPerSecond) }
        if properties.contains(.streamSinkBufferQueueSize) { state.sinkBufferQueueSize = 3 }
        if properties.contains(.streamSinkBuffersRequiredForStartup) { state.sinkBuffersRequiredForStartup = 1 }
        return state
    }

    func setStreamProperties(_ streamProperties: CMIOExtensionStreamProperties) throws {
        if let index = streamProperties.activeFormatIndex { activeFormatIndex = index }
    }

    func authorizedToStartStream(for client: CMIOExtensionClient) -> Bool {
        self.client = client
        return true
    }

    func startStream() throws {
        guard let client, let source = device.source as? DeviceSource else { return }
        source.startSink(client: client)
    }

    func stopStream() throws { (device.source as? DeviceSource)?.stopSink() }
}

// MARK: - The provider

final class ProviderSource: NSObject, CMIOExtensionProviderSource {
    private(set) var provider: CMIOExtensionProvider!
    private let deviceSources = [DeviceSource(spec: standardCamera), DeviceSource(spec: smallCamera)]

    init(clientQueue: DispatchQueue?) {
        super.init()
        provider = CMIOExtensionProvider(source: self, clientQueue: clientQueue)
        for source in deviceSources {
            do {
                try provider.addDevice(source.device)
            } catch {
                log.error("Couldn't add a camera: \(error.localizedDescription, privacy: .public)")
            }
        }
    }

    func connect(to client: CMIOExtensionClient) throws {}

    func disconnect(from client: CMIOExtensionClient) {}

    var availableProperties: Set<CMIOExtensionProperty> { [.providerManufacturer] }

    func providerProperties(forProperties properties: Set<CMIOExtensionProperty>) throws -> CMIOExtensionProviderProperties {
        let state = CMIOExtensionProviderProperties(dictionary: [:])
        if properties.contains(.providerManufacturer) { state.manufacturer = "Mirror Wall" }
        return state
    }

    func setProviderProperties(_ providerProperties: CMIOExtensionProviderProperties) throws {}
}

log.info("Mirror Wall camera starting")
private let providerSource = ProviderSource(clientQueue: nil)
CMIOExtensionProvider.startService(provider: providerSource.provider)
CFRunLoopRun()
