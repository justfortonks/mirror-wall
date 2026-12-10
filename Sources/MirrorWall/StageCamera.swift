import AppKit
import AVFoundation
import Combine
import CoreImage
import CoreMedia
import CoreMediaIO
import CoreVideo
import MirrorCore
import SwiftUI
import SystemExtensions

/// The Stage as a camera: Teams, Zoom, FaceTime and the other apps list "Mirror Wall Stage" among
/// the Mac's cameras and show the Stage, scenes and layouts included, as video. Handy on a poor
/// connection, where a camera picture holds up far better than a shared screen.
///
/// Mirror Wall draws the Stage again, 1280 × 720, 30 times a second while an app has the camera
/// open (StageCameraCompositor) and pushes each picture into the camera's sink stream
/// (StageCameraSink). The camera itself is a Core Media I/O camera extension that macOS runs on
/// its own (Sources/MirrorWallCamera), which this asks macOS to turn on. Only builds signed with
/// the Developer ID certificate carry the extension (scripts/build-app.sh); elsewhere the menu
/// item isn't there. The Windows app has the same item (windows/MirrorWall/StageCamera.cs).
@MainActor
final class StageCamera: ObservableObject {
    /// What apps list the camera as, on both computers.
    nonisolated static let cameraName = "Mirror Wall Stage"
    static let extensionIdentifier = "com.justfortonks.mirrorwall.camera-extension"
    private static let wantedKey = "stageAsCamera"
    /// Settings › Wall & Stage › Stage as Camera › Frame rate: 30 (the default) or 15 pictures a second.
    nonisolated static let frameRateKey = "stageCameraFrameRate"

    /// Seconds between pictures while an app has the camera.
    private static var pictureInterval: Double {
        UserDefaults.standard.integer(forKey: frameRateKey) == 15 ? 1.0 / 15 : 1.0 / 30
    }

    /// Whether this copy of Mirror Wall has the camera in it.
    static var isAvailable: Bool {
        let folder = Bundle.main.bundleURL.appendingPathComponent("Contents/Library/SystemExtensions")
        return FileManager.default.fileExists(atPath: folder.appendingPathComponent(extensionIdentifier + ".systemextension").path)
    }

    /// Whether the camera is on (the Stage as Camera menu item is ticked).
    @Published private(set) var isOn = false
    /// Whether some app has the camera open right now.
    @Published private(set) var inUse = false

    private let stage: StageController
    private let installer = StageCameraInstaller()
    private let sink = StageCameraSink()
    private let compositor = StageCameraCompositor()
    private let work = DispatchQueue(label: "Mirror Wall Stage camera", qos: .userInteractive)
    private var timer: Timer?
    private var activated = false
    private var rendering = false
    private var connected = false
    private var lastConnectAttempt = 0.0
    private var lastProbe = 0.0
    private var consecutiveSends = 0
    private var activatedAt = 0.0
    private var missingTries = 0
    private var restartAsked = false
    private var failedSends = 0
    private var drawn = 0
    private var drawSeconds = 0.0
    private var slowest = 0.0

    init(stage: StageController) {
        self.stage = stage
    }

    /// Called once the app has started: turns the camera on again if it was on last time.
    func startIfWanted() {
        guard Self.isAvailable, UserDefaults.standard.bool(forKey: Self.wantedKey) else { return }
        turnOn(quiet: true)
    }

    func toggle() {
        if isOn { turnOff() } else { turnOn(quiet: false) }
    }

    private func turnOn(quiet: Bool) {
        guard !isOn, Self.isAvailable else { return }
        isOn = true
        StageCameraLog.shared.write("turning on (\(quiet ? "at launch" : "from the menu"))")
        installer.activate(
            needsApproval: { [weak self] in
                guard !quiet else { return }
                self?.askForApproval()
            },
            finished: { [weak self] error in
                guard let self, self.isOn else { return }
                if let error {
                    StageCameraLog.shared.write("activation failed: \(error)")
                    self.failed(error, quiet: quiet)
                } else {
                    StageCameraLog.shared.write("the camera is activated")
                    self.activated = true
                    self.activatedAt = ProcessInfo.processInfo.systemUptime
                    self.missingTries = 0
                    UserDefaults.standard.set(true, forKey: Self.wantedKey)
                    self.startTimer()
                }
            }
        )
    }

    func turnOff() {
        guard isOn else { return }
        stopWork()
        UserDefaults.standard.set(false, forKey: Self.wantedKey)
        StageCameraLog.shared.write("stopped")
    }

    /// Leaves the camera as it is in the settings, for quitting: so it comes back next launch.
    func shutdown() {
        guard isOn else { return }
        stopWork()
    }

    private func stopWork() {
        timer?.invalidate()
        timer = nil
        isOn = false
        activated = false
        connected = false
        consecutiveSends = 0
        if inUse {
            inUse = false
            stage.setOutputRunning(false)
            stage.setFrameTapping(false)
        }
        let sink = sink
        work.async { sink.disconnect() }
    }

    // MARK: Messages

    private func askForApproval() {
        NSApp.activate(ignoringOtherApps: true)
        let alert = NSAlert()
        alert.messageText = "macOS needs your OK to add the camera."
        if #available(macOS 15, *) {
            alert.informativeText = "In System Settings, go to General › Login Items & Extensions, find Camera Extensions and turn on Mirror Wall. The camera turns on by itself afterwards."
        } else {
            alert.informativeText = "In System Settings, go to Privacy & Security, scroll to Security and click Allow next to the message about Mirror Wall. The camera turns on by itself afterwards."
        }
        alert.addButton(withTitle: "Open System Settings")
        alert.addButton(withTitle: "Not Now")
        if alert.runModal() == .alertFirstButtonReturn {
            let pane = "x-apple.systempreferences:com.apple.LoginItems-Settings.extension"
            if #available(macOS 15, *), let url = URL(string: pane) {
                NSWorkspace.shared.open(url)
            } else if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security") {
                NSWorkspace.shared.open(url)
            }
        }
    }

    private func failed(_ error: Error, quiet: Bool) {
        stopWork()
        UserDefaults.standard.set(false, forKey: Self.wantedKey)
        guard !quiet else { return }
        NSApp.activate(ignoringOtherApps: true)
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = "Stage as Camera"
        alert.informativeText = StageCameraInstaller.explain(error) + "\n\nFile › Collect Logs… saves what happened."
        alert.addButton(withTitle: "OK")
        alert.runModal()
    }

    // MARK: Drawing and sending

    private func startTimer() {
        guard timer == nil else { return }
        let timer = Timer(timeInterval: 1.0 / 30.0, repeats: true) { [weak self] _ in
            MainActor.assumeIsolated { self?.tick() }
        }
        RunLoop.main.add(timer, forMode: .common)
        self.timer = timer
    }

    private func tick() {
        guard isOn, activated, !rendering else { return }
        let now = ProcessInfo.processInfo.systemUptime
        if !connected {
            guard now - lastConnectAttempt >= 1 else { return }
            lastConnectAttempt = now
            rendering = true
            let sink = sink
            work.async {
                let result = sink.connect()
                DispatchQueue.main.async { MainActor.assumeIsolated { self.connectFinished(result) } }
            }
            return
        }
        // With no app watching, the camera's queue is full: one picture every half second finds out
        // when someone starts, and the Stage isn't redrawn in between.
        if !inUse, now - lastProbe < 0.5 { return }
        // The timer runs at 30 a second; at 15, every other tick draws nothing.
        if inUse, now - lastProbe < Self.pictureInterval * 0.9 { return }
        lastProbe = now
        let started = now
        let scene = compositor.scene(for: stage)
        rendering = true
        let compositor = compositor
        let sink = sink
        work.async {
            let result: StageCameraSink.SendResult
            if let picture = compositor.render(scene) {
                result = sink.send(picture)
            } else {
                result = .failed
            }
            DispatchQueue.main.async { MainActor.assumeIsolated { self.sendFinished(result, started: started) } }
        }
    }

    private func connectFinished(_ result: StageCameraSink.ConnectResult) {
        rendering = false
        guard isOn else { return }
        switch result {
        case .connected(let detail):
            connected = true
            consecutiveSends = 0
            missingTries = 0
            StageCameraLog.shared.write("connected to the camera (\(detail))")
        case .notListed:
            missingTries += 1
            if missingTries == 1 || missingTries % 30 == 0 {
                StageCameraLog.shared.write("the camera isn't in this app's list of cameras (\(missingTries) tries)")
            }
            offerRestartIfStuck()
        case .problem(let detail):
            missingTries += 1
            if missingTries == 1 || missingTries % 30 == 0 {
                StageCameraLog.shared.write("couldn't connect to the camera: \(detail) (\(missingTries) tries)")
            }
        }
    }

    /// macOS doesn't show a camera that was added while an app is running to that app until it starts
    /// again, so after the camera is first approved Mirror Wall may have to restart once.
    private func offerRestartIfStuck() {
        guard !restartAsked, ProcessInfo.processInfo.systemUptime - activatedAt >= 5 else { return }
        restartAsked = true
        let key = "stageCameraRestartAskedAt"
        let now = Date().timeIntervalSince1970
        // Not twice in a row: if the camera is still missing after a restart, it's something else.
        if now - UserDefaults.standard.double(forKey: key) < 300 {
            StageCameraLog.shared.write("the camera is still not listed after a restart; not asking again")
            return
        }
        UserDefaults.standard.set(now, forKey: key)
        StageCameraLog.shared.write("asking to restart so the camera shows up in this app")
        NSApp.activate(ignoringOtherApps: true)
        let alert = NSAlert()
        alert.messageText = "Mirror Wall has to restart to finish adding the camera."
        alert.informativeText = "macOS shows a new camera to an app only when the app starts. The camera turns on by itself afterwards."
        alert.addButton(withTitle: "Restart Mirror Wall")
        alert.addButton(withTitle: "Later")
        if alert.runModal() == .alertFirstButtonReturn {
            Self.restartApp()
        }
    }

    /// Quits (stopping receivers and recordings as usual) and opens Mirror Wall again from a small script.
    private static func restartApp() {
        let script = #"""
        pid=$1 app=$2
        while kill -0 "$pid" 2>/dev/null; do sleep 0.2; done
        open "$app"
        """#
        let helper = Process()
        helper.executableURL = URL(fileURLWithPath: "/bin/sh")
        helper.arguments = ["-c", script, "mirror-wall-restart", String(ProcessInfo.processInfo.processIdentifier), Bundle.main.bundlePath]
        do { try helper.run() } catch {
            StageCameraLog.shared.write("couldn't restart: \(error.localizedDescription)")
            return
        }
        NSApp.terminate(nil)
    }

    private func sendFinished(_ result: StageCameraSink.SendResult, started: Double) {
        rendering = false
        guard isOn else { return }
        switch result {
        case .sent:
            consecutiveSends += 1
            // A few pictures fit in the queue with nobody watching, so wait for more than that.
            if !inUse, consecutiveSends >= 8 {
                inUse = true
                stage.setOutputRunning(true)
                stage.setFrameTapping(true)
                StageCameraLog.shared.write("an app opened the camera")
            }
            let elapsed = ProcessInfo.processInfo.systemUptime - started
            drawn += 1
            drawSeconds += elapsed
            slowest = max(slowest, elapsed)
            if drawn % 300 == 0 {
                StageCameraLog.shared.write(String(format: "drew %d pictures, %.1f ms on average, slowest %.1f ms", drawn, drawSeconds / Double(drawn) * 1000, slowest * 1000))
                slowest = 0
            }
        case .full:
            consecutiveSends = 0
            if inUse {
                inUse = false
                stage.setOutputRunning(false)
                stage.setFrameTapping(false)
                StageCameraLog.shared.write("no app has the camera open now")
            }
        case .disconnected:
            StageCameraLog.shared.write("lost the camera; connecting again")
            connected = false
            consecutiveSends = 0
            if inUse {
                inUse = false
                stage.setOutputRunning(false)
                stage.setFrameTapping(false)
            }
        case .failed:
            consecutiveSends = 0
            failedSends += 1
            if failedSends == 1 || failedSends % 200 == 0 {
                StageCameraLog.shared.write("couldn't draw or send a picture (\(failedSends) so far)")
            }
        }
    }
}

// MARK: - Turning the extension on

/// Asks macOS to activate the camera extension inside this app. It stays installed after
/// Mirror Wall quits; asking again at each launch does nothing unless the extension changed.
@MainActor
final class StageCameraInstaller: NSObject, OSSystemExtensionRequestDelegate {
    private var needsApproval: (() -> Void)?
    private var finished: ((Error?) -> Void)?

    func activate(needsApproval: @escaping () -> Void, finished: @escaping (Error?) -> Void) {
        self.needsApproval = needsApproval
        self.finished = finished
        let request = OSSystemExtensionRequest.activationRequest(forExtensionWithIdentifier: StageCamera.extensionIdentifier, queue: .main)
        request.delegate = self
        OSSystemExtensionManager.shared.submitRequest(request)
    }

    nonisolated func request(_ request: OSSystemExtensionRequest, actionForReplacingExtension existing: OSSystemExtensionProperties, withExtension replacement: OSSystemExtensionProperties) -> OSSystemExtensionRequest.ReplacementAction {
        StageCameraLog.shared.write("replacing the camera \(existing.bundleShortVersion) (\(existing.bundleVersion)) with \(replacement.bundleShortVersion) (\(replacement.bundleVersion))")
        return .replace
    }

    nonisolated func requestNeedsUserApproval(_ request: OSSystemExtensionRequest) {
        StageCameraLog.shared.write("macOS needs the person's approval")
        MainActor.assumeIsolated { needsApproval?() }
    }

    nonisolated func request(_ request: OSSystemExtensionRequest, didFinishWithResult result: OSSystemExtensionRequest.Result) {
        StageCameraLog.shared.write("activation finished (\(result == .completed ? "completed" : "will complete after a restart"))")
        MainActor.assumeIsolated { complete(nil) }
    }

    nonisolated func request(_ request: OSSystemExtensionRequest, didFailWithError error: Error) {
        MainActor.assumeIsolated { complete(error) }
    }

    private func complete(_ error: Error?) {
        let done = finished
        finished = nil
        needsApproval = nil
        done?(error)
    }

    /// What went wrong, in words.
    static func explain(_ error: Error) -> String {
        let code = (error as? OSSystemExtensionError)?.code
        switch code {
        case .unsupportedParentBundleLocation:
            return "Mirror Wall has to be in the Applications folder to add its camera. Drag it there from the disk image, open it from there, and try again."
        case .missingEntitlement, .codeSignatureInvalid, .validationFailed:
            return "macOS didn't accept this copy of Mirror Wall's camera (\(error.localizedDescription))."
        case .authorizationRequired:
            return "macOS needs an administrator to allow the camera."
        case .forbiddenBySystemPolicy:
            return "This Mac's settings don't allow adding the camera."
        case .requestCanceled, .requestSuperseded:
            return "The request to add the camera was replaced by another one. Try again."
        default:
            return "Couldn't add the camera: \(error.localizedDescription)"
        }
    }
}

// MARK: - Sending pictures to the camera

/// The connection to the camera's sink stream, through Core Media I/O: pictures put into its queue
/// come out of the camera. Used from one queue only.
final class StageCameraSink: @unchecked Sendable {
    enum SendResult {
        case sent
        /// Nobody is taking pictures out: no app has the camera open.
        case full
        /// The camera went away (the extension restarted or was removed).
        case disconnected
        case failed
    }

    private var device = CMIODeviceID(kCMIOObjectUnknown)
    private var stream = CMIOStreamID(kCMIOObjectUnknown)
    private var queue: CMSimpleQueue?
    private var format: CMVideoFormatDescription?
    private var formatSize = (width: 0, height: 0)

    enum ConnectResult: Sendable {
        case connected(String)
        /// Core Media I/O doesn't list the camera (yet).
        case notListed
        case problem(String)
    }

    /// Finds the camera and starts its sink stream.
    func connect() -> ConnectResult {
        disconnect()
        guard let camera = Self.findCamera() else { return .notListed }
        let streams = Self.objects(of: camera, selector: Int(kCMIODevicePropertyStreams))
        let directions = streams.map { "\($0) direction \(Self.number(of: $0, selector: Int(kCMIOStreamPropertyDirection)).map(String.init) ?? "?")" }.joined(separator: ", ")
        guard let sink = Self.sinkStream(among: streams) else {
            return .problem("no stream takes pictures in; streams: \(directions)")
        }
        var queueRef: Unmanaged<CMSimpleQueue>?
        let copied = CMIOStreamCopyBufferQueue(sink, { _, _, _ in }, nil, &queueRef)
        guard copied == noErr, let queueRef else {
            return .problem("couldn't get the camera's queue (\(copied))")
        }
        let started = CMIODeviceStartStream(camera, sink)
        guard started == noErr else {
            _ = queueRef.takeRetainedValue()
            return .problem("couldn't start the camera's sink (\(started))")
        }
        device = camera
        stream = sink
        queue = queueRef.takeRetainedValue()
        return .connected("streams: \(directions); sending to \(sink)")
    }

    func disconnect() {
        if queue != nil, device != CMIODeviceID(kCMIOObjectUnknown), stream != CMIOStreamID(kCMIOObjectUnknown) {
            CMIODeviceStopStream(device, stream)
        }
        queue = nil
        device = CMIODeviceID(kCMIOObjectUnknown)
        stream = CMIOStreamID(kCMIOObjectUnknown)
    }

    func send(_ picture: CVPixelBuffer) -> SendResult {
        guard let queue else { return .disconnected }
        // A camera that's gone has no name any more.
        if Self.string(of: device, selector: Int(kCMIOObjectPropertyName)) == nil { return .disconnected }
        let width = CVPixelBufferGetWidth(picture)
        let height = CVPixelBufferGetHeight(picture)
        if format == nil || formatSize != (width, height) {
            var description: CMVideoFormatDescription?
            CMVideoFormatDescriptionCreateForImageBuffer(allocator: kCFAllocatorDefault, imageBuffer: picture, formatDescriptionOut: &description)
            format = description
            formatSize = (width, height)
        }
        guard let format else { return .failed }
        var timing = CMSampleTimingInfo(
            duration: CMTime(value: 1, timescale: 30),
            presentationTimeStamp: CMClockGetTime(CMClockGetHostTimeClock()),
            decodeTimeStamp: .invalid
        )
        var sample: CMSampleBuffer?
        let made = CMSampleBufferCreateForImageBuffer(
            allocator: kCFAllocatorDefault,
            imageBuffer: picture,
            dataReady: true,
            makeDataReadyCallback: nil,
            refcon: nil,
            formatDescription: format,
            sampleTiming: &timing,
            sampleBufferOut: &sample
        )
        guard made == noErr, let sample else { return .failed }
        if CMSimpleQueueGetCount(queue) >= CMSimpleQueueGetCapacity(queue) { return .full }
        let retained = Unmanaged.passRetained(sample)
        if CMSimpleQueueEnqueue(queue, element: retained.toOpaque()) != noErr {
            retained.release()
            return .full
        }
        return .sent
    }

    // MARK: Core Media I/O

    private static func address(_ selector: Int) -> CMIOObjectPropertyAddress {
        CMIOObjectPropertyAddress(
            mSelector: CMIOObjectPropertySelector(selector),
            mScope: CMIOObjectPropertyScope(kCMIOObjectPropertyScopeGlobal),
            mElement: CMIOObjectPropertyElement(kCMIOObjectPropertyElementMain)
        )
    }

    private static func objects(of object: CMIOObjectID, selector: Int) -> [CMIOObjectID] {
        var property = address(selector)
        var size: UInt32 = 0
        guard CMIOObjectGetPropertyDataSize(object, &property, 0, nil, &size) == noErr, size > 0 else { return [] }
        var ids = [CMIOObjectID](repeating: 0, count: Int(size) / MemoryLayout<CMIOObjectID>.size)
        var used: UInt32 = 0
        guard CMIOObjectGetPropertyData(object, &property, 0, nil, size, &used, &ids) == noErr else { return [] }
        return ids
    }

    private static func string(of object: CMIOObjectID, selector: Int) -> String? {
        var property = address(selector)
        var size: UInt32 = 0
        guard CMIOObjectGetPropertyDataSize(object, &property, 0, nil, &size) == noErr else { return nil }
        var value: Unmanaged<CFString>?
        var used: UInt32 = 0
        guard CMIOObjectGetPropertyData(object, &property, 0, nil, size, &used, &value) == noErr, let value else { return nil }
        return value.takeRetainedValue() as String
    }

    private static func number(of object: CMIOObjectID, selector: Int) -> UInt32? {
        var property = address(selector)
        var value: UInt32 = 0
        var used: UInt32 = 0
        guard CMIOObjectGetPropertyData(object, &property, 0, nil, UInt32(MemoryLayout<UInt32>.size), &used, &value) == noErr else { return nil }
        return value
    }

    private static func findCamera() -> CMIODeviceID? {
        objects(of: CMIOObjectID(kCMIOObjectSystemObject), selector: Int(kCMIOHardwarePropertyDevices)).first {
            string(of: $0, selector: Int(kCMIOObjectPropertyName)) == StageCamera.cameraName
        }
    }

    /// The camera's stream that takes pictures in, not the one apps watch. Core Media I/O gives
    /// directions from the Mac's side: the stream apps watch is an input (1), so the one Mirror Wall
    /// feeds is an output (0). (Checked on a Mac with the camera installed: first stream 1, second 0.)
    private static func sinkStream(among streams: [CMIOStreamID]) -> CMIOStreamID? {
        let outputs = streams.filter { number(of: $0, selector: Int(kCMIOStreamPropertyDirection)) == 0 }
        if outputs.count == 1 { return outputs[0] }
        // The camera adds the stream apps watch first and this one second.
        return streams.count == 2 ? streams[1] : nil
    }
}

// MARK: - Drawing the Stage again

/// What to draw for one picture: where it goes (in Core Image's coordinates, y pointing up), turned
/// this many quarter turns clockwise first.
struct StageCameraLayer {
    var image: CIImage
    var rect: CGRect
    var turns: Int
    /// Black behind the picture where its shape doesn't fill the box, as on the Stage. Not for a
    /// phone in its frame, whose corners are see-through.
    var letterbox: Bool
}

/// Everything one picture of the camera is drawn from, gathered on the main thread so the drawing
/// itself can run on another.
struct StageCameraScene {
    var backdrop: CIImage
    var layers: [StageCameraLayer]
    var caption: CIImage?
}

/// Draws the Stage's pictures into a 1280 × 720 picture: the background, each phone, window and
/// camera where the Stage puts it, and the caption bar. It does the same layout as the Stage window
/// (StageController.placedItems), so the camera shows what the Stage shows, minus the controls.
@MainActor
final class StageCameraCompositor {
    nonisolated static let width = 1280
    nonisolated static let height = 720
    private nonisolated static let canvas = CGRect(x: 0, y: 0, width: width, height: height)

    private var backdropKey: String?
    private var backdrop: CIImage?
    private var captionKey: String?
    private var caption: CIImage?
    private var overlays: [String: PhoneBezelDrawing.Overlay] = [:]

    func scene(for stage: StageController) -> StageCameraScene {
        let size = CGSize(width: Self.width, height: Self.height)
        let showsCaption = UserDefaults.standard.bool(forKey: "stageCaptionBar.standard")
        let captionHeight = showsCaption ? min(64, max(34, size.height * 0.085)) : 0
        let area = CGSize(width: size.width, height: size.height - captionHeight)
        let placed = stage.placedItems(area: area)

        var layers: [StageCameraLayer] = []
        for entry in placed where entry.hasPicture {
            let rect = CGRect(x: entry.rect.x, y: size.height - entry.rect.y - entry.rect.height, width: entry.rect.width, height: entry.rect.height)
            switch entry.item.kind {
            case .phone:
                guard let slot = stage.slot(for: entry.item), let buffer = slot.renderer.currentImage else { continue }
                var image = CIImage(cvImageBuffer: buffer)
                var letterbox = true
                if slot.drawsBezel, let framed = framed(image, slot: slot, width: CVPixelBufferGetWidth(buffer), height: CVPixelBufferGetHeight(buffer)) {
                    image = framed
                    letterbox = false
                }
                layers.append(StageCameraLayer(image: image, rect: rect, turns: 0, letterbox: letterbox))
            case .window:
                guard let surface = stage.windowSource(for: entry.item)?.relay.latest else { continue }
                layers.append(StageCameraLayer(image: CIImage(ioSurface: surface), rect: rect, turns: entry.item.quarterTurns, letterbox: true))
            case .camera:
                guard let buffer = stage.cameraSource(for: entry.item)?.latestFrame else { continue }
                layers.append(StageCameraLayer(image: CIImage(cvImageBuffer: buffer), rect: rect, turns: entry.item.quarterTurns, letterbox: true))
            }
        }

        var captionImage: CIImage?
        if showsCaption {
            captionImage = captionPicture(phones: placed.compactMap { stage.slot(for: $0.item) }, height: captionHeight)
        }
        return StageCameraScene(backdrop: backdropPicture(for: stage), layers: layers, caption: captionImage)
    }

    /// A phone's picture inside its frame, as the OBS feed draws it.
    private func framed(_ picture: CIImage, slot: Slot, width: Int, height: Int) -> CIImage? {
        let style = BezelStyle(modelCode: slot.config.lastPhoneModel)
        let key = "\(style)-\(slot.phoneTurns.map(String.init) ?? "-")-\(width)x\(height)"
        if overlays[key] == nil {
            if overlays.count > 8 { overlays.removeAll() }
            overlays[key] = PhoneBezelDrawing.overlay(style: style, width: width, height: height, turns: slot.phoneTurns)
        }
        guard let overlay = overlays[key] else { return nil }
        let screen = picture.transformed(by: CGAffineTransform(translationX: CGFloat(overlay.left), y: CGFloat(overlay.bottom)))
        return CIImage(cgImage: overlay.image).composited(over: screen)
            .cropped(to: CGRect(x: 0, y: 0, width: overlay.image.width, height: overlay.image.height))
    }

    private func backdropPicture(for stage: StageController) -> CIImage {
        let background = stage.background
        let key = "\(background?.color ?? "-")|\(background?.image ?? "-")|\(Theme.current.rawValue)"
        if key == backdropKey, let backdrop { return backdrop }
        var red = 0.0, green = 0.0, blue = 0.0
        if let hex = background?.color, let parts = stageColorComponents(hex: hex) {
            (red, green, blue) = parts
        } else if let color = NSColor(Theme.current.stageBackground).usingColorSpace(.sRGB) {
            (red, green, blue) = (Double(color.redComponent), Double(color.greenComponent), Double(color.blueComponent))
        }
        var picture = CIImage(color: CIColor(red: red, green: green, blue: blue)).cropped(to: Self.canvas)
        if let name = background?.image, let image = stage.backgroundImage(named: name),
           let cgImage = image.cgImage(forProposedRect: nil, context: nil, hints: nil) {
            // Fills the Stage, cropped to its shape.
            let scale = max(Self.canvas.width / CGFloat(cgImage.width), Self.canvas.height / CGFloat(cgImage.height))
            let width = CGFloat(cgImage.width) * scale
            let height = CGFloat(cgImage.height) * scale
            let placed = CIImage(cgImage: cgImage)
                .transformed(by: CGAffineTransform(scaleX: scale, y: scale))
                .transformed(by: CGAffineTransform(translationX: (Self.canvas.width - width) / 2, y: (Self.canvas.height - height) / 2))
            picture = placed.cropped(to: Self.canvas).composited(over: picture)
        }
        backdrop = picture
        backdropKey = key
        return picture
    }

    private func captionPicture(phones: [Slot], height: CGFloat) -> CIImage? {
        let key = "\(height)|" + phones.map(\.name).joined(separator: "\u{1}") + "|\(Theme.current.rawValue)"
        if key == captionKey { return caption }
        let renderer = ImageRenderer(content: StageCaption(phones: phones, height: height).frame(width: CGFloat(Self.width), height: height))
        renderer.scale = 1
        captionKey = key
        guard let image = renderer.cgImage else {
            caption = nil
            return nil
        }
        // At the bottom of the picture.
        caption = CIImage(cgImage: image)
        return caption
    }

    // MARK: Drawing

    private nonisolated static let context = CIContext(options: [
        .workingColorSpace: CGColorSpace(name: CGColorSpace.sRGB)!,
        .outputColorSpace: CGColorSpace(name: CGColorSpace.sRGB)!,
    ])
    private nonisolated static let pool = StageCameraPool()

    /// The picture, in a buffer that can go to another process. Runs off the main thread.
    nonisolated func render(_ scene: StageCameraScene) -> CVPixelBuffer? {
        guard let output = Self.pool.make(width: Self.width, height: Self.height) else { return nil }
        var canvas = scene.backdrop
        for layer in scene.layers {
            var image = layer.image
            if layer.turns % 4 != 0 {
                // Clockwise on screen, which is a negative angle with y pointing up.
                image = image.transformed(by: CGAffineTransform(rotationAngle: -CGFloat(layer.turns % 4) * .pi / 2))
            }
            let extent = image.extent
            guard extent.width > 0, extent.height > 0, layer.rect.width > 0, layer.rect.height > 0 else { continue }
            let scale = min(layer.rect.width / extent.width, layer.rect.height / extent.height)
            let width = extent.width * scale
            let height = extent.height * scale
            let placed = image
                .transformed(by: CGAffineTransform(translationX: -extent.minX, y: -extent.minY))
                .transformed(by: CGAffineTransform(scaleX: scale, y: scale))
                .transformed(by: CGAffineTransform(translationX: layer.rect.midX - width / 2, y: layer.rect.midY - height / 2))
            if layer.letterbox {
                canvas = placed.composited(over: CIImage(color: .black).cropped(to: layer.rect).composited(over: canvas))
            } else {
                canvas = placed.composited(over: canvas)
            }
        }
        if let caption = scene.caption {
            canvas = caption.composited(over: canvas)
        }
        Self.context.render(canvas.cropped(to: Self.canvas), to: output, bounds: Self.canvas, colorSpace: CGColorSpace(name: CGColorSpace.sRGB))
        return output
    }
}

/// BGRA buffers for the drawn pictures, shareable with other processes.
final class StageCameraPool: @unchecked Sendable {
    private let lock = NSLock()
    private var pool: CVPixelBufferPool?
    private var size = (width: 0, height: 0)

    func make(width: Int, height: Int) -> CVPixelBuffer? {
        lock.lock()
        defer { lock.unlock() }
        if pool == nil || size != (width, height) {
            let attributes: [CFString: Any] = [
                kCVPixelBufferPixelFormatTypeKey: kCVPixelFormatType_32BGRA,
                kCVPixelBufferWidthKey: width,
                kCVPixelBufferHeightKey: height,
                kCVPixelBufferIOSurfacePropertiesKey: [CFString: Any](),
                kCVPixelBufferMetalCompatibilityKey: true,
            ]
            pool = nil
            CVPixelBufferPoolCreate(kCFAllocatorDefault, nil, attributes as CFDictionary, &pool)
            size = (width, height)
        }
        guard let pool else { return nil }
        var output: CVPixelBuffer?
        CVPixelBufferPoolCreatePixelBuffer(kCFAllocatorDefault, pool, &output)
        return output
    }
}

// MARK: - Log

/// ~/Library/Logs/MirrorWall/camera.log: what the camera did, collected by File › Collect Logs….
final class StageCameraLog {
    static let shared = StageCameraLog()

    private let queue = DispatchQueue(label: "Mirror Wall camera log")
    private var file: FileHandle?
    private let formatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.dateFormat = "yyyy-MM-dd HH:mm:ss.SSS"
        return formatter
    }()

    func write(_ message: String) {
        queue.async { [self] in
            if file == nil { openFile() }
            file?.write(Data("\(formatter.string(from: Date())) \(message)\n".utf8))
        }
    }

    private func openFile() {
        let folder = FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Logs/MirrorWall")
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let url = folder.appendingPathComponent("camera.log")
        let previous = folder.appendingPathComponent("camera.previous.log")
        if FileManager.default.fileExists(atPath: url.path) {
            try? FileManager.default.removeItem(at: previous)
            try? FileManager.default.moveItem(at: url, to: previous)
        }
        FileManager.default.createFile(atPath: url.path, contents: nil)
        file = try? FileHandle(forWritingTo: url)
    }
}

// MARK: - Menu

/// "Stage as Camera", ticked while it's on; nothing in a copy without the camera. For the View menu,
/// the Stage's own menu and its More menu, like the Windows app's.
struct StageCameraItems: View {
    @ObservedObject var camera: StageCamera

    var body: some View {
        if StageCamera.isAvailable {
            Toggle("Stage as Camera", isOn: Binding(
                get: { camera.isOn },
                set: { _ in camera.toggle() }
            ))
        }
    }
}
