import AppKit
import AVFoundation
import Combine
import CoreMedia
import CoreVideo
import IOKit
import IOSurface
import MirrorCore
import ScreenCaptureKit
import SwiftUI

/// The pictures the Stage shows besides phones: a Mac window (captured with ScreenCaptureKit, the
/// same way File › Send a Window to OBS does, but drawn on the Stage instead of sent to OBS) and
/// a camera (an AVCaptureSession). A phone's picture comes from its slot (Slot.swift).

/// Seconds on a steady clock.
private func uptimeSeconds() -> Double {
    Double(DispatchTime.now().uptimeNanoseconds) / 1e9
}

// MARK: - A window's pictures, to layers

/// Hands the newest picture of a captured window to the layers showing it, on the main thread, a
/// picture at a time: if the screen is slower than the capture, older pictures are skipped.
final class StagePictureRelay {
    private let lock = NSLock()
    // Guarded by `lock`.
    private var observers: [UUID: (IOSurface) -> Void] = [:]
    private var newest: IOSurface?
    private var delivering = false

    /// The newest picture, if any has arrived.
    var latest: IOSurface? {
        lock.lock()
        defer { lock.unlock() }
        return newest
    }

    /// Calls `observer`, on the main thread, with each new picture. Returns what to give `remove`.
    func add(_ observer: @escaping (IOSurface) -> Void) -> UUID {
        let token = UUID()
        lock.lock()
        observers[token] = observer
        lock.unlock()
        return token
    }

    func remove(_ token: UUID) {
        lock.lock()
        observers[token] = nil
        lock.unlock()
    }

    /// Forgets the picture, so a window that's started again doesn't show its old one.
    func clear() {
        lock.lock()
        newest = nil
        lock.unlock()
    }

    /// Called on the capture queue with each new picture.
    func publish(_ surface: IOSurface) {
        lock.lock()
        newest = surface
        let needsDelivery = !delivering
        delivering = true
        lock.unlock()
        if needsDelivery {
            DispatchQueue.main.async { [self] in deliver() }
        }
    }

    private func deliver() {
        lock.lock()
        delivering = false
        let surface = newest
        let all = Array(observers.values)
        lock.unlock()
        guard let surface else { return }
        for observer in all { observer(surface) }
    }
}

/// Shows a captured window's pictures, straight from the capture's memory, with no copying.
struct StageSurfaceView: NSViewRepresentable {
    let relay: StagePictureRelay
    /// Quarter turns clockwise.
    var turns = 0

    func makeNSView(context: Context) -> SurfaceHostView {
        let view = SurfaceHostView(relay: relay)
        view.turns = turns
        return view
    }

    func updateNSView(_ view: SurfaceHostView, context: Context) {
        view.turns = turns
    }

    static func dismantleNSView(_ view: SurfaceHostView, coordinator: ()) {
        view.detach()
    }

    final class SurfaceHostView: NSView {
        private let relay: StagePictureRelay
        private var token: UUID?
        private let picture = CALayer()

        var turns = 0 {
            didSet { if turns != oldValue { needsLayout = true } }
        }

        init(relay: StagePictureRelay) {
            self.relay = relay
            super.init(frame: .zero)
            let host = CALayer()
            host.backgroundColor = NSColor.black.cgColor
            picture.contentsGravity = .resizeAspect
            host.addSublayer(picture)
            layer = host
            wantsLayer = true
            token = relay.add { [weak self] surface in self?.show(surface) }
            if let surface = relay.latest { show(surface) }
        }

        @available(*, unavailable)
        required init?(coder: NSCoder) { fatalError("not used") }

        private func show(_ surface: IOSurface) {
            CATransaction.begin()
            CATransaction.setDisableActions(true)
            picture.contents = surface
            CATransaction.commit()
        }

        override func layout() {
            super.layout()
            layOutTurned(picture, in: bounds, turns: turns)
        }

        func detach() {
            if let token { relay.remove(token) }
            token = nil
        }

        // Let SwiftUI handle clicks.
        override func hitTest(_ point: NSPoint) -> NSView? { nil }
    }
}

// MARK: - Receiving a window's pictures

/// Receives one window's pictures from ScreenCaptureKit on its own queue and passes each to the
/// relay, keeping tallies for the source's status.
private final class StageFrameSink: NSObject, SCStreamOutput, SCStreamDelegate {
    struct Tally {
        var frames = 0
        /// The size of the last picture, in pixels.
        var width = 0
        var height = 0
        /// Set when the capture ended: why.
        var stopped: String?
    }

    let queue = DispatchQueue(label: "Mirror Wall stage window capture", qos: .userInteractive)
    let relay: StagePictureRelay
    private let lock = NSLock()
    // Guarded by `lock`.
    private var tally = Tally()

    init(relay: StagePictureRelay) {
        self.relay = relay
    }

    /// What arrived since the last call, and the counts start again.
    func takeTally() -> Tally {
        lock.lock()
        defer { lock.unlock() }
        let taken = tally
        tally.frames = 0
        return taken
    }

    func reset() {
        lock.lock()
        tally = Tally()
        lock.unlock()
    }

    func stream(_ stream: SCStream, didOutputSampleBuffer sampleBuffer: CMSampleBuffer, of type: SCStreamOutputType) {
        guard type == .screen, CMSampleBufferIsValid(sampleBuffer),
              let attachments = (CMSampleBufferGetSampleAttachmentsArray(sampleBuffer, createIfNecessary: false) as? [[SCStreamFrameInfo: Any]])?.first,
              let rawStatus = attachments[SCStreamFrameInfo.status] as? Int,
              let status = SCFrameStatus(rawValue: rawStatus),
              status == .complete,
              let image = CMSampleBufferGetImageBuffer(sampleBuffer),
              let surfaceRef = CVPixelBufferGetIOSurface(image)?.takeUnretainedValue() else { return }
        let surface = unsafeBitCast(surfaceRef, to: IOSurface.self)
        lock.lock()
        tally.frames += 1
        tally.width = CVPixelBufferGetWidth(image)
        tally.height = CVPixelBufferGetHeight(image)
        lock.unlock()
        relay.publish(surface)
    }

    func stream(_ stream: SCStream, didStopWithError error: Error) {
        let code = (error as NSError).code
        // -3817: the person chose Stop Sharing in the menu bar.
        let reason = code == -3817 ? "Stopped from the menu bar" : "macOS ended the capture (the window was probably closed)"
        lock.lock()
        tally.stopped = reason
        lock.unlock()
    }
}

// MARK: - A Mac window on the Stage

/// One Mac window being captured for the Stage. It runs while the Stage is open and is stopped
/// while it's closed (the window stays chosen, so opening the Stage brings it back). What it was
/// is remembered by the Stage controller (app and title), so the window can be found again at the
/// next launch.
@MainActor
final class StageWindowSource: ObservableObject {
    enum Status: Equatable {
        case starting
        case live
        /// The capture ended, with the reason.
        case stopped(String)
    }

    /// The name it goes by in layouts ("Safari – Docs").
    let key: String
    /// The app the window belongs to, if macOS said.
    let appName: String?
    let relay: StagePictureRelay
    @Published private(set) var status = Status.starting
    /// The picture's size in pixels, once one has arrived.
    @Published private(set) var pixelSize = CGSize.zero
    /// Whether macOS has the window on screen: not when it's minimized, hidden or on another
    /// desktop, when its picture stops moving. Nil when this macOS doesn't say which window it is.
    @Published private(set) var onScreen: Bool?
    /// Whether the mouse pointer is drawn in the picture, when it's over the window. Off by default
    /// (the pointer ends up in the picture whenever it passes the window's place), and never while
    /// macOS isn't drawing the window: macOS still puts the pointer where a minimized or hidden
    /// window was.
    @Published var showsPointer = false {
        didSet { if showsPointer != oldValue { applyPointer() } }
    }

    /// The window's ID, when macOS said which window it is.
    let windowID: CGWindowID?
    /// The window's title changed, as macOS reports it (which needs Screen Recording access): a
    /// browser's changes with its tab, a document's with its name.
    var onTitleChange: ((String) -> Void)?
    /// The window is gone (closed, or its app quit), and the capture ended with it.
    var onWindowGone: (() -> Void)?

    private let filter: SCContentFilter
    private let sink: StageFrameSink
    private var stream: SCStream?
    private var configuration: SCStreamConfiguration?
    private var timer: Timer?
    private var currentTitle: String?

    init(filter: SCContentFilter, key: String, appName: String?, windowID: CGWindowID?, title: String? = nil) {
        self.currentTitle = title
        self.filter = filter
        self.key = key
        self.appName = appName
        self.windowID = windowID
        let relay = StagePictureRelay()
        self.relay = relay
        self.sink = StageFrameSink(relay: relay)
    }

    var isRunning: Bool { stream != nil }

    /// When the picker gave no window ID, keep treating the capture as occupied.
    var windowExists: Bool { windowID.map(Self.exists) ?? true }

    func start() {
        guard stream == nil else { return }
        let configuration = makeConfiguration()
        let stream = SCStream(filter: filter, configuration: configuration, delegate: sink)
        do {
            try stream.addStreamOutput(sink, type: .screen, sampleHandlerQueue: sink.queue)
        } catch {
            status = .stopped("Couldn't start: \(error.localizedDescription)")
            return
        }
        self.configuration = configuration
        self.stream = stream
        status = .starting
        sink.reset()
        WindowFeedLog.shared.write("stage: capturing \"\(key)\" (window \(windowID.map { String($0) } ?? "?")), \(configuration.width)×\(configuration.height)")
        Task {
            do {
                try await stream.startCapture()
                // A stop while starting may have run before there was anything to stop.
                if self.stream !== stream { try? await stream.stopCapture() }
            } catch {
                guard self.stream === stream else { return }
                finish("Couldn't start: \(error.localizedDescription)")
            }
        }
        timer = Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.tick() }
        }
    }

    /// Stops capturing, keeping the window chosen so `start` can bring it back.
    func stop() {
        guard stream != nil else { return }
        timer?.invalidate()
        timer = nil
        let stream = stream
        self.stream = nil
        configuration = nil
        Task { try? await stream?.stopCapture() }
        if status == .live { status = .starting }
        relay.clear()
    }

    /// The capture ended on its own, or couldn't start.
    private func finish(_ reason: String) {
        WindowFeedLog.shared.write("stage: \"\(key)\": \(reason)")
        stop()
        status = .stopped(reason)
        // Stopped from the menu bar, or failing to start, leaves the window there; closing it doesn't.
        if let windowID, !Self.exists(windowID) { onWindowGone?() }
    }

    // MARK: Configuration

    /// The window's size in pixels, from macOS. Zero if it can't say.
    private func windowPixelSize() -> CGSize {
        let info = SCShareableContent.info(for: filter)
        let scale = CGFloat(info.pointPixelScale)
        return CGSize(width: info.contentRect.width * scale, height: info.contentRect.height * scale)
    }

    private func makeConfiguration() -> SCStreamConfiguration {
        let configuration = SCStreamConfiguration()
        let size = windowPixelSize()
        configuration.width = size.width >= 16 ? Int(size.width.rounded()) : 1280
        configuration.height = size.height >= 16 ? Int(size.height.rounded()) : 720
        configuration.minimumFrameInterval = CMTime(value: 1, timescale: 60)
        configuration.pixelFormat = kCVPixelFormatType_32BGRA
        configuration.queueDepth = 4
        configuration.showsCursor = wantsPointer
        configuration.ignoreShadowsSingleWindow = true
        configuration.colorSpaceName = CGColorSpace.sRGB
        return configuration
    }

    private var wantsPointer: Bool { showsPointer && onScreen != false }

    /// Draws or hides the pointer as the setting and the window's state say.
    private func applyPointer() {
        guard let stream, let configuration, configuration.showsCursor != wantsPointer else { return }
        configuration.showsCursor = wantsPointer
        Task { try? await stream.updateConfiguration(configuration) }
    }

    /// Follows the window as it's resized, so the picture keeps the window's own pixels.
    private func followWindowSize() {
        guard let stream, let configuration else { return }
        let size = windowPixelSize()
        guard size.width >= 16, size.height >= 16,
              abs(size.width - CGFloat(configuration.width)) >= 2 || abs(size.height - CGFloat(configuration.height)) >= 2 else { return }
        configuration.width = Int(size.width.rounded())
        configuration.height = Int(size.height.rounded())
        Task { try? await stream.updateConfiguration(configuration) }
    }

    // MARK: Once a second

    private func tick() {
        let tally = sink.takeTally()
        if let reason = tally.stopped {
            finish(reason)
            return
        }
        if tally.frames > 0, status != .live { status = .live }
        if tally.width > 0 {
            let size = CGSize(width: tally.width, height: tally.height)
            if size != pixelSize { pixelSize = size }
        }
        let onScreenNow = windowID.flatMap(Self.isOnScreen)
        if onScreenNow != onScreen {
            onScreen = onScreenNow
            applyPointer()
        }
        if let windowID, let title = Self.title(of: windowID), title != currentTitle {
            currentTitle = title
            onTitleChange?(title)
        }
        followWindowSize()
    }

    /// Whether macOS still has the window. Needs no permission.
    private static func exists(_ windowID: CGWindowID) -> Bool {
        guard let list = CGWindowListCopyWindowInfo([.optionIncludingWindow], windowID) as? [[String: Any]] else { return true }
        return !list.isEmpty
    }

    /// The window's title, which macOS gives only with Screen Recording access.
    private static func title(of windowID: CGWindowID) -> String? {
        guard let list = CGWindowListCopyWindowInfo([.optionIncludingWindow], windowID) as? [[String: Any]],
              let name = list.first?[kCGWindowName as String] as? String else { return nil }
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        return trimmed.isEmpty ? nil : trimmed
    }

    /// Whether macOS has the window on screen. Needs no permission: only the window's own
    /// listing, which leaves the key out for a window that isn't.
    nonisolated fileprivate static func isOnScreen(_ windowID: CGWindowID) -> Bool? {
        guard let list = CGWindowListCopyWindowInfo([.optionIncludingWindow], windowID) as? [[String: Any]],
              let entry = list.first else { return nil }
        return (entry[kCGWindowIsOnscreen as String] as? Bool) ?? false
    }
}

/// Checks saved scenes without choosing or starting captures.
struct StagePresenterWindows {
    struct Snapshot: Equatable {
        let hasAccess: Bool
        let scenes: [UUID: [String: StageReadiness.Window]]
    }

    let scenes: [UUID: [String]]
    let attached: [String: CGWindowID]
    let memory: [String: RememberedWindow]

    func read() async -> Snapshot {
        guard MacWindowCatalog.hasAccess else { return Snapshot(hasAccess: false, scenes: [:]) }
        let keys = Set(scenes.values.joined())
        let direct: [String: StageReadiness.Window] = attached.filter { keys.contains($0.key) }.compactMapValues { id in
            StageWindowSource.isOnScreen(id).map { $0 ? .drawn : .minimized }
        }
        let needsMatch = keys.contains { direct[$0] == nil && memory[$0] != nil }
        let taken = Set(attached.values)
        let free = needsMatch ? await MacWindowCatalog.windows().filter { !taken.contains($0.id) } : []
        guard !Task.isCancelled else { return Snapshot(hasAccess: true, scenes: [:]) }
        let candidates = free.map(\.candidate)
        let drawn = Dictionary(free.map { (String($0.id), $0.isOnScreen) }, uniquingKeysWith: { first, _ in first })
        var result: [UUID: [String: StageReadiness.Window]] = [:]
        for (scene, keys) in scenes where !keys.isEmpty {
            var statuses: [String: StageReadiness.Window] = [:]
            for key in keys {
                statuses[key] = direct[key] ?? (memory[key] != nil || attached[key] != nil ? .notOpen : .notChosen)
            }
            let pending = keys.filter { direct[$0] == nil && memory[$0] != nil }
            for (key, candidate) in WindowMatcher.matches(for: pending, memory: memory, candidates: candidates) {
                statuses[key] = drawn[candidate.id] == true ? .drawn : .minimized
            }
            result[scene] = statuses
        }
        return Snapshot(hasAccess: true, scenes: result)
    }
}

// MARK: - A camera on the Stage

/// One camera, running while the Stage is open (so its light is off while it isn't). Asks macOS
/// for permission the first time.
@MainActor
final class StageCameraSource: ObservableObject {
    enum Status: Equatable {
        case starting
        case live
        /// Camera access is off for Mirror Wall in System Settings › Privacy & Security › Camera.
        case noPermission
        /// The camera isn't plugged in, or something else has taken it.
        case notFound
    }

    let deviceID: String
    @Published private(set) var status = Status.starting
    /// The picture's size in pixels, once the camera is running.
    @Published private(set) var pixelSize = CGSize.zero
    let session = AVCaptureSession()

    private let queue = DispatchQueue(label: "Mirror Wall camera")
    private var wantsRunning = false
    private var startingID: UUID?
    private var failureWatcher: AnyCancellable?

    init(deviceID: String) {
        self.deviceID = deviceID
        failureWatcher = NotificationCenter.default.publisher(for: AVCaptureSession.runtimeErrorNotification, object: session)
            .receive(on: DispatchQueue.main)
            .sink { [weak self] _ in
                MainActor.assumeIsolated {
                    guard let self, self.status == .live, !self.session.isRunning else { return }
                    self.status = .notFound
                }
            }
    }

    /// The cameras on this Mac: built in, plugged in, a phone or a desk camera.
    static func devices() -> [AVCaptureDevice] {
        AVCaptureDevice.DiscoverySession(
            deviceTypes: [.builtInWideAngleCamera, .external, .continuityCamera, .deskViewCamera],
            mediaType: .video,
            position: .unspecified
        ).devices
    }

    static func connectedIdentities() -> [CameraNames.ConnectedCamera] {
        // AVFoundation's USB ID packs the location (port), vendor and product in that order.
        let ids = devices().map { device in
            let id = device.uniqueID
            return (id: id, usbID: id.hasPrefix("0x") ? UInt64(id.dropFirst(2), radix: 16) : nil)
        }
        let usbIDs = Set(ids.compactMap(\.usbID))
        var identities: [UInt64: String] = [:]
        var iterator: io_iterator_t = 0
        if !usbIDs.isEmpty,
           IOServiceGetMatchingServices(kIOMainPortDefault, IOServiceMatching("IOUSBHostDevice"), &iterator) == KERN_SUCCESS {
            defer { IOObjectRelease(iterator) }
            while case let service = IOIteratorNext(iterator), service != 0 {
                defer { IOObjectRelease(service) }
                func property(_ key: String) -> Any? {
                    IORegistryEntryCreateCFProperty(service, key as CFString, kCFAllocatorDefault, 0)?.takeRetainedValue()
                }
                guard let location = (property("locationID") as? NSNumber)?.uint32Value,
                      let vendor = (property("idVendor") as? NSNumber)?.uint16Value,
                      let product = (property("idProduct") as? NSNumber)?.uint16Value else { continue }
                let usbID = UInt64(location) << 32 | UInt64(vendor) << 16 | UInt64(product)
                guard usbIDs.contains(usbID) else { continue }
                for key in ["USB Serial Number", "kUSBSerialNumberString"] {
                    if let serial = (property(key) as? String)?.trimmingCharacters(in: .whitespacesAndNewlines), !serial.isEmpty {
                        identities[usbID] = String(format: "%04x:%04x:", UInt32(vendor), UInt32(product)) + serial.lowercased()
                        break
                    }
                }
            }
        }
        return ids.map { device in
            (id: device.id, identity: device.usbID.flatMap { identities[$0] })
        }
    }

    func start() {
        if wantsRunning, status == .live || startingID != nil { return }
        wantsRunning = true
        if deviceID.hasPrefix(CameraNames.missingIDPrefix) {
            status = .notFound
            return
        }
        switch AVCaptureDevice.authorizationStatus(for: .video) {
        case .authorized:
            run()
        case .notDetermined:
            // Awaited rather than given a completion handler: macOS calls that on a background
            // queue, and a closure written here belongs to the main thread, so Swift stopped the
            // app the moment Allow was clicked.
            Task { @MainActor [weak self] in
                let granted = await AVCaptureDevice.requestAccess(for: .video)
                guard let self else { return }
                if granted { self.run() } else { self.status = .noPermission }
            }
        default:
            status = .noPermission
        }
    }

    func stop() {
        wantsRunning = false
        startingID = nil
        let session = session
        queue.async { if session.isRunning { session.stopRunning() } }
        if status == .live { status = .starting }
    }

    /// Cameras were plugged in or out: starts this one again if it's back, or notes it's gone.
    func devicesChanged() {
        guard wantsRunning else { return }
        if AVCaptureDevice(uniqueID: deviceID) == nil {
            startingID = nil
            status = .notFound
        } else if status == .notFound {
            run()
        }
    }

    private func run() {
        guard wantsRunning else { return }
        guard let device = AVCaptureDevice(uniqueID: deviceID) else {
            status = .notFound
            return
        }
        let input: AVCaptureDeviceInput
        do {
            input = try AVCaptureDeviceInput(device: device)
        } catch {
            status = .notFound
            return
        }
        let dimensions = CMVideoFormatDescriptionGetDimensions(device.activeFormat.formatDescription)
        pixelSize = CGSize(width: CGFloat(dimensions.width), height: CGFloat(dimensions.height))
        let startingID = UUID()
        self.startingID = startingID
        status = .starting
        let session = session
        // Configured on the camera's queue, where it's started and stopped: AVFoundation raises an
        // exception, which ends the app, if one thread starts a session while another configures it
        // (a camera plugged back in just as the Stage opens).
        queue.async { [weak self] in
            session.beginConfiguration()
            for existing in session.inputs { session.removeInput(existing) }
            let added = session.canAddInput(input)
            if added { session.addInput(input) }
            session.commitConfiguration()
            if added, !session.isRunning { session.startRunning() }
            let running = added && session.isRunning
            DispatchQueue.main.async { [weak self] in
                guard let self, self.startingID == startingID else { return }
                self.startingID = nil
                self.status = running && self.session.isRunning ? .live : .notFound
            }
        }
    }
}

/// Shows a camera's picture.
struct StageCameraPreview: NSViewRepresentable {
    let session: AVCaptureSession
    /// Quarter turns clockwise.
    var turns = 0

    func makeNSView(context: Context) -> CameraHostView {
        let view = CameraHostView(session: session)
        view.turns = turns
        return view
    }

    func updateNSView(_ view: CameraHostView, context: Context) {
        view.turns = turns
    }

    final class CameraHostView: NSView {
        private let preview: AVCaptureVideoPreviewLayer

        var turns = 0 {
            didSet { if turns != oldValue { needsLayout = true } }
        }

        init(session: AVCaptureSession) {
            preview = AVCaptureVideoPreviewLayer(session: session)
            super.init(frame: .zero)
            preview.videoGravity = .resizeAspect
            let host = CALayer()
            host.backgroundColor = NSColor.black.cgColor
            host.addSublayer(preview)
            layer = host
            wantsLayer = true
        }

        @available(*, unavailable)
        required init?(coder: NSCoder) { fatalError("not used") }

        // Let SwiftUI handle clicks.
        override func hitTest(_ point: NSPoint) -> NSView? { nil }

        override func layout() {
            super.layout()
            layOutTurned(preview, in: bounds, turns: turns)
        }
    }
}

/// Fills `bounds` with `layer` turned this many quarter turns clockwise: the layer is laid out
/// at the turned size and rotated about the middle, so the picture keeps its shape.
func layOutTurned(_ layer: CALayer, in bounds: CGRect, turns: Int) {
    let quarter = ((turns % 4) + 4) % 4
    CATransaction.begin()
    CATransaction.setDisableActions(true)
    layer.setAffineTransform(.identity)
    let size = quarter % 2 == 1 ? CGSize(width: bounds.height, height: bounds.width) : bounds.size
    layer.bounds = CGRect(origin: .zero, size: size)
    layer.position = CGPoint(x: bounds.midX, y: bounds.midY)
    // The view's layer has y pointing up, so a clockwise turn is a negative angle.
    layer.setAffineTransform(CGAffineTransform(rotationAngle: -CGFloat(quarter) * .pi / 2))
    CATransaction.commit()
}
