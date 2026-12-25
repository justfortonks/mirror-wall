import AppKit
import CryptoKit
import MirrorCore
import SystemConfiguration

/// Owns one receiver and one picture. App state is updated on the main queue.
final class LiteSession: ObservableObject {
    struct Pairing {
        let phoneName: String
        let code: String
    }

    @Published private(set) var phase: LiteConnection.Phase = .waiting
    @Published private(set) var hasPicture = false
    @Published private(set) var showsNetworkHint = false
    @Published private(set) var pin: String
    @Published private(set) var pairing: Pairing?

    @Published private(set) var recordingSince: Date?
    @Published private(set) var saveMessage: String?
    @Published private(set) var choosingFolder = false

    let renderer = H264Renderer()
    let receiverName: String
    let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "0.0"
    weak var window: NSWindow?

    private var run: LiteRun?
    private let castTest: LiteCastTest?
    private let castKey = P256.Signing.PrivateKey()
    private var castServer: CastServer?
    private var castCandidate: CastConnection?
    private var castPhone: CastConnection?
    private var identity: LiteReceiver
    private var connection = LiteConnection(at: ProcessInfo.processInfo.systemUptime)
    private var udp: UDPReceiver?
    private var receiver: LiteReceiverProcess?
    private var timer: Timer?
    private var generation = 0

    private let capture = LiteCapture()
    private var saveFolders = LiteSaveFolders()
    private var recordingFolder: URL?
    private var movieID: UUID?
    private var messageID: UUID?
    private var messageKind: LiteSaveFolders.Kind?

    init(run: LiteRun?, castTest: LiteCastTest?) {
        self.run = run
        self.castTest = castTest
        let computerName = SCDynamicStoreCopyComputerName(nil, nil) as String? ?? ""
        let identity = LiteReceiver(computerName: computerName)
        self.identity = identity
        receiverName = identity.name
        pin = identity.pin
    }

    var recordTitle: String {
        if recordingSince != nil { return "Stop Recording" }
        return hasPicture ? "Start Recording" : "Record When a Phone Connects"
    }

    func tryAgain() {
        do {
            if run == nil { run = try LiteRun.acquire() }
            guard run != nil else {
                connection.fail("Mirror Wall Lite is already open.")
                refreshView()
                return
            }
            connection = LiteConnection(at: ProcessInfo.processInfo.systemUptime)
            try startCastServer()
            try launchReceiver()
            startTimer()
            refreshView()
        } catch {
            fail(error.localizedDescription)
        }
    }

    private func startReceiver() {
        do {
            try launchReceiver()
        } catch {
            fail(error.localizedDescription)
        }
        refreshView()
    }

    private func launchReceiver() throws {
        let executable = try receiverExecutable()
        guard let run else { throw CocoaError(.fileNoSuchFile) }
        let runFolder = try run.prepareFolder()
        guard let basePort = LitePorts.airPlayBase() else {
            throw LiteStartupError("No AirPlay ports are available.")
        }
        let rtpPort = try LitePorts.rtp()
        let depacketizer = H264Depacketizer()
        let current = generation
        watchPictures()
        let udp = UDPReceiver(port: rtpPort) { [renderer] datagram in
            guard let packet = RTPPacket(datagram) else { return }
            let now = ProcessInfo.processInfo.systemUptime
            for frame in depacketizer.push(packet) {
                _ = renderer.render(frame, arrival: now)
            }
        }
        do {
            try udp.start()
        } catch {
            throw LiteStartupError(String(describing: error))
        }
        self.udp = udp

        receiver = try LiteReceiverProcess(
            executable: executable, arguments: identity.arguments(basePort: basePort, rtpPort: rtpPort),
            runFolder: runFolder,
            onLine: { [weak self] line in
                guard let self, self.generation == current else { return }
                self.handleLine(line)
            },
            onExit: { [weak self] status, runtime in
                guard let self, self.generation == current else { return }
                let now = ProcessInfo.processInfo.systemUptime
                let action = self.connection.receiverExited(status: status, after: runtime, at: now)
                self.receiver = nil
                if action == .restart {
                    self.restartReceiver()
                } else if case .failed(let reason) = self.connection.phase {
                    self.fail(reason)
                }
            }
        )
        castTest?.event("receiverStarted", ["port": basePort])
    }

    /// Both transports decode into the same display and capture path.
    private func watchPictures() {
        let updates = LitePictureUpdates()
        let current = generation
        renderer.onPicture = { [weak self, capture] image, timestamp in
            let now = ProcessInfo.processInfo.systemUptime
            capture.append(image, timestamp: timestamp, at: now)
            guard updates.isDue(at: now) else { return }
            DispatchQueue.main.async {
                guard let self, self.generation == current else { return }
                if self.connection.isCasting && !self.connection.hasPicture {
                    self.castTest?.picture(image, timestamp: timestamp)
                }
                self.connection.receivedPicture(at: now)
                self.airPlayTookSlotIfNeeded()
                self.refreshView()
                self.resumeRecordingIfNeeded()
            }
        }
    }

    private func startTimer() {
        let timer = Timer(timeInterval: 0.5, repeats: true) { [weak self] _ in
            guard let self else { return }
            if self.connection.checkSilence(at: ProcessInfo.processInfo.systemUptime) == .restart {
                if let phone = self.castPhone {
                    self.castPhoneLeft(phone)
                } else {
                    self.restartReceiver()
                }
            } else {
                self.refreshView()
            }
        }
        RunLoop.main.add(timer, forMode: .common)
        self.timer = timer
    }

    private func receiverExecutable() throws -> URL {
        if let castTest {
            guard let receiver = castTest.receiver, FileManager.default.isExecutableFile(atPath: receiver.path) else {
                throw LiteStartupError("The loopback test receiver was not found.")
            }
            return receiver
        }
        if let resources = Bundle.main.resourceURL {
            let packaged = resources.appendingPathComponent(PackagedReceiver.executablePathInResources)
            if FileManager.default.isExecutableFile(atPath: packaged.path) { return packaged }
        }
        if Bundle.main.bundleIdentifier != LiteRun.bundleID,
           let path = ProcessInfo.processInfo.environment["MIRRORWALL_LITE_UXPLAY"], path.hasPrefix("/"),
           FileManager.default.isExecutableFile(atPath: path) {
            return URL(fileURLWithPath: path)
        }
        throw LiteStartupError("uxplay was not found.")
    }

    private func handleLine(_ line: String) {
        let oldName = connection.phoneName
        let action = connection.receive(line: line, at: ProcessInfo.processInfo.systemUptime)
        if connection.phoneName != oldName { capture.renameMovie(for: connection.phoneName) }
        airPlayTookSlotIfNeeded()
        switch action {
        case .restart:
            restartReceiver()
        case .authenticationFailed:
            if identity.authenticationFailed(isMirroring: connection.isMirroring || renderer.currentImage != nil) {
                pin = identity.pin
                connection.prepareForPINRotation(at: ProcessInfo.processInfo.systemUptime)
                restartReceiver()
            } else {
                refreshView()
            }
        case .none:
            refreshView()
        }
    }

    private func restartReceiver() {
        stopReceiver()
        startReceiver()
    }

    private func stopReceiver() {
        generation += 1
        udp?.stop()
        udp = nil
        renderer.reset()
        renderer.onPicture = nil
        capture.finishMovie()
        movieID = nil
        if let receiver {
            receiver.stop()
            self.receiver = nil
            castTest?.event("receiverStopped")
        }
    }

    private func refreshView() {
        if phase != connection.phase {
            phase = connection.phase
            castServer?.setAdvertised(!connection.hasPhone)
            castTest?.event("phase", ["phase": String(describing: phase)])
        }
        if hasPicture != connection.hasPicture { hasPicture = connection.hasPicture }
        let hint = connection.showsNetworkHint(at: ProcessInfo.processInfo.systemUptime)
        if showsNetworkHint != hint { showsNetworkHint = hint }
    }

    private func fail(_ reason: String) {
        stopStreams()
        connection.fail(reason)
        refreshView()
    }

    private func stopStreams() {
        timer?.invalidate()
        timer = nil
        castServer?.stop()
        castServer = nil
        castPhone = nil
        castCandidate = nil
        setPairing(nil)
        stopReceiver()
    }

    func quit() {
        stopStreams()
        capture.finishSaving()
        run?.closeRun()
        run = nil
    }

    // MARK: - Android phones

    private func startCastServer() throws {
        let server = CastServer(port: 0, name: receiverName, requestPairingCooldown: RequestPairingCooldown(),
                                signingKey: { [castKey] in castKey }, loopbackOnly: castTest != nil,
                                strictPairingDeadline: true) { [weak self] phone in
            self?.wireCastPhone(phone)
        }
        server.onListenFailed = { [weak self, weak server] in
            guard let self, let server, self.castServer === server else { return }
            self.fail("The Cast port couldn’t be opened.")
        }
        if let castTest {
            server.onReady = { [receiverName] port in
                castTest.event("castReady", ["port": port, "name": receiverName])
            }
        }
        try server.start()
        castServer = server
    }

    /// Cast queue. Only the accepted phone can render, and the AirPlay receiver has stopped by then.
    private func wireCastPhone(_ phone: CastConnection) {
        phone.onMessage = { [weak self, weak phone] message in
            guard let self, let phone else { return }
            switch message {
            case .video(let micros, let accessUnit):
                guard phone.isAccepted else { return }
                let units = annexBNALUnits(accessUnit)
                guard !units.isEmpty, castCodec(of: units) != .hevc else { return }
                let frame = H264Frame(nalUnits: units, timestamp: castRTPTimestamp(captureMicros: micros))
                self.renderer.render(frame, arrival: ProcessInfo.processInfo.systemUptime)
            case .log, .orientation:
                break
            default:
                DispatchQueue.main.async { self.castMessage(message, from: phone) }
            }
        }
        phone.onClose = { [weak self, weak phone] in
            guard let self, let phone else { return }
            DispatchQueue.main.async { self.castPhoneLeft(phone) }
        }
    }

    private func castMessage(_ message: CastMessage, from phone: CastConnection) {
        if case .hello(let hello) = message {
            if castServer != nil { castHello(hello, from: phone) }
            return
        }
        guard phone === castPhone else { return }
        let now = ProcessInfo.processInfo.systemUptime
        switch message {
        case .paused: connection.castPaused(true)
        case .resumed: connection.castPaused(false)
        case .heartbeat:
            let ping = DispatchTime.now().uptimeNanoseconds
            connection.castHeartbeat(ping: ping, at: now)
            phone.send(.ping(ping))
        case .pong(let ping): connection.castPong(ping, at: now)
        case .bye: castPhoneLeft(phone)
        default: return
        }
        refreshView()
    }

    private var busyReason: String? {
        if castPhone != nil { return "\(receiverName) is showing another phone." }
        if connection.hasPhone { return "\(receiverName) is showing \(connection.phoneName ?? "another phone")." }
        return nil
    }

    private func castHello(_ hello: CastHello, from phone: CastConnection) {
        connection.castAttempted()
        refreshView()
        if let busyReason {
            phone.refuse(busyReason)
            return
        }
        if let castCandidate, !castCandidate.makeWayForNewcomer(canReplacePairing: false) {
            phone.refuse("\(receiverName) is pairing with another phone. Try again in a minute.")
            return
        }

        let decision = CastSecurity.connectionDecision(
            for: hello, requirePairing: true, pairedKeys: [], pairedDeviceIDs: [], computerFingerprint: ""
        )
        let phoneName = hello.name
        castCandidate = phone
        phone.authenticate(hello, decision: decision, requirePairing: true, slotName: receiverName,
                           computerName: receiverName, showCode: { [weak self, weak phone] code in
            guard let self, let phone, self.castCandidate === phone else { return }
            self.setPairing(code.map { Pairing(phoneName: phoneName, code: CastSecurity.formatCode($0)) })
        }) { [weak self, weak phone] _ in
            guard let self, let phone, self.castCandidate === phone else { return }
            self.castCandidate = nil
            self.setPairing(nil)
            if let reason = self.busyReason {
                phone.refuse(reason)
                return
            }

            self.castPhone = phone
            self.castServer?.setAdvertised(false)
            self.stopReceiver()
            self.connection.castConnected(name: phoneName, at: ProcessInfo.processInfo.systemUptime)
            self.watchPictures()
            self.refreshView()
            phone.accept(CastWelcome(slot: self.receiverName, maxFrameRate: 30, sharpPicture: false))
        }
    }

    private func setPairing(_ prompt: Pairing?) {
        guard prompt != nil || pairing != nil else { return }
        pairing = prompt
        if let prompt {
            castTest?.event("pairing", ["phone": prompt.phoneName, "code": prompt.code])
        } else {
            castTest?.event("pairingEnded")
        }
    }

    /// An AirPlay phone can take the slot while Android is still proving its key.
    private func airPlayTookSlotIfNeeded() {
        guard !connection.isCasting, let reason = busyReason, let castCandidate else { return }
        self.castCandidate = nil
        setPairing(nil)
        castCandidate.refuse(reason)
    }

    private func castPhoneLeft(_ phone: CastConnection) {
        if phone === castCandidate {
            castCandidate = nil
            setPairing(nil)
        }
        guard phone === castPhone else { return }
        castPhone = nil
        phone.hangUp()
        connection.castDisconnected(at: ProcessInfo.processInfo.systemUptime)
        restartReceiver()
    }

    // MARK: - Saving

    func takeScreenshot() {
        guard hasPicture, !choosingFolder, let image = renderer.currentImage else { return }
        let phoneName = connection.phoneName
        let takenAt = Date()
        withFolder(.screenshots) { [weak self] folder in
            guard let self, let folder else { return }
            self.capture.saveScreenshot(image, phoneName: phoneName, takenAt: takenAt, in: folder) { [weak self] result in
                switch result {
                case .success: self?.showMessage("Screenshot saved", kind: .screenshots, temporary: true)
                case .failure(let error): self?.showSaveError(error.localizedDescription, kind: .screenshots)
                }
            }
        }
    }

    func toggleRecording() {
        guard !choosingFolder else { return }
        if recordingSince != nil {
            stopRecording()
            return
        }
        withFolder(.recordings) { [weak self] folder in
            guard let self, let folder else { return }
            self.recordingFolder = folder
            self.recordingSince = Date()
            self.resumeRecordingIfNeeded()
        }
    }

    private func stopRecording() {
        recordingSince = nil
        recordingFolder = nil
        movieID = nil
        capture.finishMovie()
    }

    private func resumeRecordingIfNeeded() {
        guard recordingSince != nil, hasPicture, movieID == nil,
              !choosingFolder, let folder = recordingFolder else { return }
        if LiteSaveFolders.isWritableDirectory(folder) {
            startMovie(in: folder)
        } else {
            withFolder(.recordings) { [weak self] chosen in
                guard let self else { return }
                guard let chosen else {
                    self.stopRecording()
                    return
                }
                self.recordingFolder = chosen
                if self.hasPicture { self.startMovie(in: chosen) }
            }
        }
    }

    private func startMovie(in folder: URL) {
        let id = UUID()
        movieID = id
        if messageKind == .recordings { saveMessage = nil }
        capture.startMovie(in: folder, phoneName: connection.phoneName, renderer: renderer, onError: { [weak self] reason in
            DispatchQueue.main.async { self?.showSaveError(reason, kind: .recordings) }
        }, onRecovered: { [weak self] in
            DispatchQueue.main.async {
                guard let self, self.movieID == id, self.messageKind == .recordings else { return }
                self.saveMessage = nil
            }
        })
    }

    private func withFolder(_ kind: LiteSaveFolders.Kind, completion: @escaping (URL?) -> Void) {
        if let existing = saveFolders.folder(for: kind, choose: { nil }) {
            completion(existing)
            return
        }
        guard let window else { completion(nil); return }
        let panel = NSOpenPanel()
        panel.title = kind == .screenshots ? "Save screenshots to" : "Save recordings to"
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.canCreateDirectories = true
        panel.allowsMultipleSelection = false
        choosingFolder = true
        panel.beginSheetModal(for: window) { [weak self] response in
            guard let self else { return }
            self.choosingFolder = false
            defer { self.resumeRecordingIfNeeded() }
            guard response == .OK, let chosen = panel.url else {
                completion(nil)
                return
            }
            let folder = self.saveFolders.folder(for: kind, choose: { chosen })
            if folder == nil { self.showSaveError("The folder isn’t writable.", kind: kind) }
            completion(folder)
        }
    }

    private func showSaveError(_ reason: String, kind: LiteSaveFolders.Kind) {
        showMessage("Couldn’t save: \(reason)", kind: kind)
    }

    private func showMessage(_ message: String, kind: LiteSaveFolders.Kind, temporary: Bool = false) {
        let id = UUID()
        messageID = id
        messageKind = kind
        saveMessage = message
        if temporary {
            DispatchQueue.main.asyncAfter(deadline: .now() + 2) { [weak self] in
                guard let self, self.messageID == id else { return }
                self.saveMessage = nil
            }
        }
    }
}

private struct LiteStartupError: LocalizedError {
    let errorDescription: String?
    init(_ reason: String) { errorDescription = reason }
}
