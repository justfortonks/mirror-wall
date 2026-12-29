import CoreMedia
import Foundation
import MirrorCore

/// A running mirroring slot: its uxplay process, the RTP stream it forwards, and the renderer.
///
/// Published properties change on the main queue only.
final class Slot: ObservableObject, Identifiable {
    enum State: Equatable {
        case stopped
        /// Receiver starting or running, no phone attached.
        case waiting
        /// A phone is connecting; no picture yet.
        case connecting
        case live
        /// The phone paused its stream, usually because its screen locked.
        case paused
        /// The phone stopped mirroring; it has to reconnect from Screen Mirroring.
        case disconnected
        case failed(String)
    }

    private(set) var config: SlotConfig
    var id: Int { config.id }

    @Published private(set) var state: State = .stopped {
        didSet {
            if state != oldValue { stateSince = Date() }
            syphonFeed?.passesFrames = carriesPhoneFrames
            // A slot in use drops out of the Android app's list until it's free again.
            castServer?.setAdvertised(!carriesPhoneFrames)
        }
    }
    /// True while a phone is (or is about to be) mirroring, so its frames belong in the OBS feed.
    var carriesPhoneFrames: Bool {
        state == .connecting || state == .live || state == .paused
    }
    /// When the current state began, e.g. how long the screen has been off.
    @Published private(set) var stateSince = Date()
    /// When the current phone connected; nil when none is.
    @Published private(set) var connectedSince: Date?
    /// When the last picture arrived; nil until the first one.
    /// Updated with every picture, so not published: a change here would redraw the whole tile
    /// several times a second, closing any menu open on it. Views that show it re-read it on a
    /// timer; `hasPicture` tells them when it starts and stops.
    private(set) var lastFrameAt: Date?
    /// True once a picture has arrived for the current stream.
    @Published private(set) var hasPicture = false
    /// When video started arriving that the decoder can't decode, so the picture is stuck on its
    /// last frame while the phone carries on; nil while pictures decode.
    @Published private(set) var pictureStuckSince: Date?
    /// Live in name only: frames arrive but none can be shown.
    var isPictureStuck: Bool { pictureStuckSince != nil && state == .live }
    /// Picture size in pixels, used for the tile's aspect ratio.
    @Published private(set) var videoSize: CGSize?
    /// The last picture size seen, kept after the phone leaves, for sizing the OBS feed's standby
    /// picture like the phone's.
    private(set) var lastPictureSize: CGSize?
    /// The receiver's output, kept apart so a new line only redraws the log window.
    let log = SlotLog()
    /// The connected phone's name, as it introduced itself to uxplay.
    @Published private(set) var phoneName: String?
    /// When recording started; nil when not recording.
    @Published private(set) var recordingSince: Date?
    /// The last recording error, shown in the tile until a picture is recorded again.
    @Published private(set) var recordingError: String?
    /// When the last screenshot was saved, for a moment's confirmation in the tile.
    @Published private(set) var screenshotSavedAt: Date?
    /// Why Android phones can't reach this slot, shown in place of the QR code.
    @Published private(set) var androidProblem: String?

    let renderer = H264Renderer()
    /// The slot's OBS feed, while it's on.
    private var syphonFeed: SyphonFeed?
    /// The most frames a second phones are asked to send; takes effect when the receiver starts.
    var maxFrameRate = 30
    /// Offers phones H.265 for a sharper picture; takes effect when the receiver starts.
    var sharpPicture = false
    /// The PIN for mirroring over the direct iPhone-to-Mac link, or nil while that's off; takes
    /// effect when the receiver starts.
    var directLinkPIN: Int?
    /// Numbers for the Stats for Nerds overlay, kept apart so they don't redraw everything else.
    let stats = SlotStats()
    /// Called when the config changes on its own (a new phone's name), so it can be saved.
    var onConfigChanged: (() -> Void)?
    /// Only phones with these device IDs may connect, or any phone if nil. Takes effect when the
    /// receiver starts.
    var allowedDevices: [String]?
    /// Called when a phone asks to connect, so the store can remember it for the allow-list.
    var onPhoneSeen: ((KnownPhone) -> Void)?
    /// Called when a mirroring phone drops unexpectedly (not when the slot is stopped).
    var onPhoneDropped: (() -> Void)?
    /// Whether Android phones have to be paired with this Mac, and which are; set by the store.
    var castTrust = CastTrust()
    /// Called when an Android phone has just paired with this Mac, for the store to remember.
    var onPhonePaired: ((PairedPhone) -> Void)?
    /// Shows the window with an Android phone's pairing code, or with nil closes it.
    var onPairingCode: ((CastPairingPrompt?) -> Void)?

    private var process: ReceiverProcess?
    /// Nil until this stream's phone introduces itself. An empty ID can be reported by uxplay.
    private var recordingDeviceID: String?
    /// A different phone's request can start a new movie while video keeps flowing.
    private var recordingSession = 0
    /// Used on the UDP thread and the main queue, so guarded by `recorderLock`.
    private var recorder: SlotRecorder?
    private let recorderLock = NSLock()
    private var receiver: UDPReceiver?
    private let requestPairingCooldown = RequestPairingCooldown()
    /// Listens for Android phones (Mirror Wall Cast) while the slot runs.
    private var castServer: CastServer?
    /// The Android phone that has the slot, if any. While one does, the slot's uxplay is stopped
    /// so iPhones don't list it.
    private var castPhone: CastConnection? {
        didSet {
            let android = castPhone != nil
            if android != viaAndroid { viaAndroid = android }
        }
    }
    /// What the connected Android phone said about itself, for naming the log it sends.
    private var castPhoneHello: CastHello?
    /// An Android phone pairing, or proving it's paired, before it can have the slot.
    private var castPhoneChecking: CastConnection?
    /// The connection whose pairing code is currently shown.
    private var pairingPhone: CastConnection?
    /// When the phone last paused its stream. A locked phone can still send a frame or two (its lock
    /// screen), so frames only count as a resume once they keep coming after this.
    private var pausedAt: Date?
    private var logFile: FileHandle?
    /// The day the log file began, "2026-11-30".
    private var logFileDay = ""
    /// When the phone last checked in or sent video. A phone on a charger, its screen off, can go
    /// quiet without ending the session, and uxplay never notices; the watchdog does.
    private var lastSignOfLifeAt: Date?
    /// The uxplay this slot runs, kept for giving each new connection a fresh receiver.
    private var uxplayURL: URL?
    private var watchdog: Timer?
    static let silenceLimit: TimeInterval = 10
    private static let connectingSilenceLimit: TimeInterval = 30
    /// iOS ends Screen Mirroring about a minute after its screen really goes off. A phone that
    /// paused its stream but is still checking in well after that has its screen on, just dimmed
    /// or showing a still picture (iPhones at zero brightness pause the stream too).
    static let stillScreenLimit: TimeInterval = 75
    /// Bumped on every start and stop, so callbacks from an old uxplay process are ignored.
    private var generation = 0
    /// When the receiver last started, to tell a crash after running a while (start a fresh one)
    /// from one that can't run at all (show the error).
    private var processStartedAt: Double?
    private var restartBudget = ReceiverRestartBudget()

    // Touched only on the UDP thread or the cast queue, under `streamLock`. (Only one of them
    // carries video at a time: uxplay is stopped while an Android phone has the slot.)
    private let streamLock = NSLock()
    /// The token for queued video updates. Changes on the main queue under `streamLock`
    /// when the stream resets, even when the receiver process stays the same.
    private var streamSession = 0
    /// Only these inputs may deliver video. Old socket callbacks can outlive a stop.
    private var rtpGeneration: Int?
    private var streamingPhone: CastConnection?
    private let depacketizer = H264Depacketizer()
    private let meter = StreamMeter()
    private var lostPacketsCounted = 0
    private var lastNotified: CFAbsoluteTime = 0
    private var lastDimensions: CMVideoDimensions?
    /// The Android phone's codec, read from its keyframes.
    private var castStreamCodec: VideoCodec = .h264
    private var lastLatencyReport: Double = 0
    /// When the last packet (or Android picture) arrived, to log long gaps.
    private var lastPacketAt: Double?

    init(config: SlotConfig) {
        self.config = config
        renderer.onPicture = { [weak self] image, rtpTimestamp in
            self?.record(image: image, rtpTimestamp: rtpTimestamp)
        }
        renderer.onLog = { [weak self] line in
            // Called by render under streamLock.
            guard let session = self?.streamSession else { return }
            DispatchQueue.main.async { [weak self] in
                guard let self, self.streamSession == session else { return }
                self.append(line)
            }
        }
        renderer.onPictureStuck = { [weak self] stuck in
            guard let session = self?.streamSession else { return }
            DispatchQueue.main.async { [weak self] in
                guard let self, self.streamSession == session, !stuck || self.carriesPhoneFrames else { return }
                self.pictureStuckSince = stuck ? (self.pictureStuckSince ?? Date()) : nil
            }
        }
    }

    var name: String { config.name }

    /// - Parameter freshLog: false when restarting after a disconnect, to keep what led up to it.
    func start(uxplay: URL, freshLog: Bool = true) {
        guard process == nil, watchdog == nil else { return }
        generation += 1
        let currentGeneration = generation
        uxplayURL = uxplay
        if freshLog {
            restartBudget.reset()
            log.lines = []
            openLogFile()
        }
        // Reserve the slot immediately. Callers may restore Disconnected before launch.
        startWatchdog()
        state = .waiting
        ReceiverProcess.stops.whenReady(slot: id) { [weak self] in
            guard let self, self.generation == currentGeneration else { return }
            self.launch(uxplay: uxplay, generation: currentGeneration)
        } onTimeout: { [weak self] in
            guard let self, self.generation == currentGeneration else { return }
            self.launchFailed("couldn't start uxplay: the previous receiver did not stop in time")
        }
    }

    /// Bind only after the old sender has exited. Its packets on a new socket would look current.
    private func launch(uxplay: URL, generation currentGeneration: Int) {
        if directLinkPIN != nil {
            do {
                try DirectConnectionPairing.shared.createDirectory()
            } catch {
                append("Couldn't create the Direct Connection pairing folder: \(error.localizedDescription)")
                launchFailed("couldn't start uxplay: \(error.localizedDescription)")
                return
            }
        }
        let arguments = config.uxplayArguments(maxFrameRate: maxFrameRate, allowedDevices: allowedDevices, sharpPicture: sharpPicture, computer: ReceiverTag.current, directLinkPIN: directLinkPIN)
        let receiver = UDPReceiver(port: config.rtpPort) { [weak self] datagram in
            self?.handle(datagram, generation: currentGeneration)
        }
        do {
            try receiver.start()
        } catch {
            launchFailed("\(error)")
            return
        }
        self.receiver = receiver
        streamLock.withLock { rtpGeneration = currentGeneration }

        let process = ReceiverProcess(
            executable: uxplay,
            arguments: arguments,
            writesClients: directLinkPIN != nil,
            onLine: { [weak self] line in
                guard let self, self.generation == currentGeneration else { return }
                self.append(line, fromReceiver: true)
            },
            onExit: { [weak self] status in
                guard let self, self.generation == currentGeneration else { return }
                self.processExited(status)
            }
        )
        do {
            try process.start()
        } catch {
            launchFailed("couldn't start uxplay: \(error.localizedDescription)")
            return
        }
        self.process = process
        processStartedAt = Self.uptime()
        startCastServer()
        viaDirectLink = false
        stats.link = nil
        append("Started: uxplay \(SlotConfig.loggable(arguments).joined(separator: " "))")
    }

    private func launchFailed(_ message: String) {
        append(message)
        fail(message)
    }

    func stop() {
        generation += 1
        watchdog?.invalidate()
        watchdog = nil
        stopReceiver()
        resetStream()
        castPhoneChecking = nil
        closePairingCode()
        castServer?.stop()
        castServer = nil
        androidProblem = nil
        castPhone = nil
        castPhoneHello = nil
        phoneTurns = nil
        viaDirectLink = false
        stats.link = nil
        phoneName = nil
        state = .stopped
    }

    private func stopReceiver() {
        streamLock.withLock { rtpGeneration = nil }
        process?.stop(slot: id)
        process = nil
        processStartedAt = nil
        if let receiver { ReceiverProcess.stops.track(slot: id) { receiver.stop() } }
        receiver = nil
    }

    /// Ends the old stream while leaving the recording armed and the phone's display name in place.
    private func resetStream() {
        let sourceName = phoneName ?? config.lastPhoneName ?? name
        streamLock.withLock {
            streamSession += 1
            streamingPhone = nil
            depacketizer.reset()
            meter.reset()
            lostPacketsCounted = depacketizer.lostPackets
            lastPacketAt = nil
            lastNotified = 0
            lastDimensions = nil
            lastLatencyReport = 0
            castStreamCodec = .h264
            renderer.reset()
            _ = renderer.takeCounts()
            recorderLock.withLock {
                recorder?.endFile()
                recordingSession += 1
                recorder?.source = RecordingSource(name: sourceName, deviceID: "", session: recordingSession)
            }
        }
        recordingDeviceID = nil
        stats.clearStream()
        lastSignOfLifeAt = nil
        pausedAt = nil
        lastFrameAt = nil
        hasPicture = false
        pictureStuckSince = nil
        videoSize = nil
        connectedSince = nil
    }

    private func fail(_ message: String) {
        // Close the stream and any pairing window before leaving the tile Failed.
        let phone = phoneName
        stop()
        phoneName = phone
        state = .failed(message)
    }

    func restart(uxplay: URL) {
        stop()
        start(uxplay: uxplay)
    }

    func rename(to name: String, uxplay: URL?) {
        objectWillChange.send()
        config.name = name
        if let uxplay, process != nil {
            restart(uxplay: uxplay)
        }
    }

    /// Sends the slot's picture to OBS through Syphon, under `name`, or stops. Returns false if
    /// the feed couldn't start (no Syphon in this build).
    @discardableResult
    func setOBSFeed(_ on: Bool, name: String) -> Bool {
        objectWillChange.send()
        if on {
            if let feed = syphonFeed {
                feed.name = name
            } else if let feed = SyphonFeed(name: name) {
                syphonFeed = feed
                feed.passesFrames = carriesPhoneFrames
                updateFeedBezel()
                renderer.onShow = { [weak feed] image in feed?.publishFrame(image) }
                if let image = renderer.currentImage { feed.publishFrame(image) }
            } else {
                return false
            }
        } else {
            renderer.onShow = nil
            syphonFeed?.stop()
            syphonFeed = nil
        }
        return true
    }

    /// Remembers this slot's own OBS feed choice; nil follows the setting for all slots.
    func rememberOBSFeed(_ choice: Bool?) {
        config.obsFeed = choice
    }

    /// Whether the picture has a phone frame around it, on the wall and in its own window. Set by
    /// the store from the slot's own choice or the setting for all slots.
    @Published var showsBezel = false

    /// Whether the frame is drawn now: only around a phone's picture, so an empty or
    /// disconnected slot shows its standby picture bare, and the frame comes back styled after
    /// whichever phone connects next.
    var drawsBezel: Bool { showsBezel && showsPicture }

    /// Whether the phone mirroring now came in over the direct iPhone-to-Mac link rather than the
    /// network.
    @Published private(set) var viaDirectLink = false

    /// Whether an Android phone (Mirror Wall Cast) has the slot, rather than an iPhone.
    @Published private(set) var viaAndroid = false

    /// Whether the slot is set to take iPhones over the direct link.
    var wantsDirectLink: Bool { config.directLink == true }

    func rememberDirectLink(_ on: Bool) {
        // Redraws the menus and the PIN on the tile, which read this.
        objectWillChange.send()
        config.directLink = on ? true : nil
    }

    func rememberBezel(_ choice: Bool?) {
        config.bezel = choice
    }

    /// The frame for a picture of this size (the phone's shape), styled after the last phone and
    /// turned the way an Android phone says it's held.
    func bezel(for picture: CGSize) -> BezelGeometry {
        BezelGeometry(modelCode: config.lastPhoneModel, pictureWidth: picture.width, pictureHeight: picture.height, turns: phoneTurns)
    }

    /// Which way up the Android phone says it's held (see `CastMessage.orientation`); nil for an
    /// iPhone or an older Android app, which don't say.
    @Published private(set) var phoneTurns: Int? {
        didSet { syphonFeed?.bezelTurns = phoneTurns }
    }

    /// Whether the OBS feed has the phone frame around the picture, with see-through corners.
    var framesOBSFeed: Bool { config.feedBezel ?? false }

    /// Puts the phone frame around the OBS feed's picture, or takes it off. The store re-sends
    /// the standby picture.
    func setFramesOBSFeed(_ on: Bool) {
        objectWillChange.send()
        config.feedBezel = on ? true : nil
        updateFeedBezel()
        if showsPicture, let image = renderer.currentImage { syphonFeed?.publishFrame(image) }
    }

    /// The feed's frame follows the last phone's model.
    private func updateFeedBezel() {
        syphonFeed?.bezelStyle = framesOBSFeed ? BezelStyle(modelCode: config.lastPhoneModel) : nil
        syphonFeed?.bezelTurns = phoneTurns
    }

    /// Whether the phone appears in the Stage window while it's mirroring. Off until it's put on
    /// the Stage (see SlotStore.StagePhones).
    var showsOnStage: Bool { config.onStage ?? false }

    func setShowsOnStage(_ on: Bool) {
        objectWillChange.send()
        config.onStage = on ? true : nil
    }

    /// True while the slot is sending its picture to OBS through Syphon.
    var sendsToOBS: Bool { syphonFeed != nil }
    /// The name OBS lists the slot's feed under, while it's on.
    var obsFeedName: String? { syphonFeed?.name }

    /// Sends a still picture (the standby picture) down the OBS feed, if it's on, without the
    /// phone frame.
    func sendToOBS(_ image: CVImageBuffer) {
        syphonFeed?.publish(image, framed: false)
    }

    func setStandby(_ standby: StandbyPicture?) {
        objectWillChange.send()
        config.standby = standby
    }

    /// True while there's a current picture: live, or paused on its last frame.
    var showsPicture: Bool {
        hasPicture && (state == .live || state == .paused)
    }

    // MARK: - Screenshots

    enum ScreenshotOutcome {
        case saved
        case noPicture
        case failed
    }

    /// Saves the picture on screen now, at the stream's full size, to the screenshots folder.
    @MainActor
    func takeScreenshot(completion: (@MainActor @Sendable (ScreenshotOutcome) -> Void)? = nil) {
        guard showsPicture, let image = renderer.currentImage else {
            completion?(.noPicture)
            return
        }
        let base = phoneName ?? config.lastPhoneName ?? name
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let outcome: ScreenshotOutcome
            do {
                let url = try Screenshots.save(image, baseName: base)
                DispatchQueue.main.async {
                    self?.screenshotSavedAt = Date()
                    self?.append("Saved screenshot \(url.lastPathComponent)")
                }
                outcome = .saved
            } catch {
                DispatchQueue.main.async { self?.append("Screenshot failed: \(error.localizedDescription)") }
                outcome = .failed
            }
            if let completion {
                performInMainRunLoop { completion(outcome) }
            }
        }
    }

    // MARK: - Recording

    func startRecording() {
        guard recordingSince == nil else { return }
        let recorder = SlotRecorder(folder: SlotRecorder.defaultFolder, source: RecordingSource(
            name: phoneName ?? config.lastPhoneName ?? name, deviceID: recordingDeviceID ?? "", session: recordingSession))
        recorder.onError = { [weak self, weak recorder] message in
            DispatchQueue.main.async {
                guard let self else { return }
                self.append("Recording: \(message)")
                // A recording already stopped can still report finishing its last file.
                if let recorder, self.recorderLock.withLock({ self.recorder === recorder }) {
                    self.recordingError = message
                }
            }
        }
        recorder.onRecovered = { [weak self, weak recorder] in
            DispatchQueue.main.async {
                guard let self, let recorder, self.recorderLock.withLock({ self.recorder === recorder }) else { return }
                self.recordingError = nil
                self.append("Recording: writing again")
            }
        }
        recorderLock.withLock {
            self.recorder = recorder
            // Start with the picture on screen now: a still screen sends nothing until it changes.
            if let image = renderer.currentImage {
                recorder.append(image: image, rtpTimestamp: nil, arrival: Self.uptime())
            }
        }
        recordingError = nil
        recordingSince = Date()
        append("Recording to \(SlotRecorder.defaultFolder.path)")
    }

    func stopRecording() {
        guard recordingSince != nil else { return }
        recorderLock.withLock {
            recorder?.endFile()
            recorder = nil
        }
        recordingSince = nil
        append("Recording stopped")
    }

    /// Decoder thread: hands a picture to the recorder, if recording.
    private func record(image: CVImageBuffer, rtpTimestamp: UInt32) {
        recorderLock.withLock {
            recorder?.append(image: image, rtpTimestamp: rtpTimestamp, arrival: Self.uptime())
        }
    }

    // MARK: - UDP thread

    private func handle(_ datagram: [UInt8], generation: Int) {
        guard let packet = RTPPacket(datagram) else { return }
        streamLock.withLock {
            guard rtpGeneration == generation else { return }
            let frames = depacketizer.push(packet)
            let arrivedAt = Self.uptime()
            meter.packet(bytes: packet.payload.count, lost: depacketizer.lostPackets - lostPacketsCounted, at: arrivedAt)
            lostPacketsCounted = depacketizer.lostPackets
            deliver(frames, arrivedAt: arrivedAt)
        }
    }

    /// Cast queue: one picture from the Android phone.
    private func handleCastVideo(captureMicros: Int64, accessUnit: [UInt8], from phone: CastConnection) {
        let nalUnits = annexBNALUnits(accessUnit)
        guard !nalUnits.isEmpty else { return }
        streamLock.withLock {
            guard streamingPhone === phone else { return }
            if let codec = castCodec(of: nalUnits) { castStreamCodec = codec }
            let frame = H264Frame(nalUnits: nalUnits, timestamp: castRTPTimestamp(captureMicros: captureMicros), codec: castStreamCodec)
            let arrivedAt = Self.uptime()
            meter.packet(bytes: accessUnit.count, lost: 0, at: arrivedAt)
            deliver([frame], arrivedAt: arrivedAt)
            // Arrival minus capture time, on clocks with an unknown offset: only its rise above
            // the best so far means anything, which is what Lag vs best shows.
            if arrivedAt - lastLatencyReport >= 1 {
                lastLatencyReport = arrivedAt
                let latency = arrivedAt - Double(captureMicros) / 1e6
                let session = streamSession
                DispatchQueue.main.async { [weak self] in
                    guard let self, self.streamSession == session else { return }
                    self.stats.recordLatency(latency)
                }
            }
        }
    }

    /// Under `streamLock`: decodes frames from either kind of phone and keeps the tile up to date.
    private func deliver(_ frames: [H264Frame], arrivedAt: Double) {
        let session = streamSession
        if let lastPacketAt, arrivedAt - lastPacketAt >= 2 {
            let gap = arrivedAt - lastPacketAt
            DispatchQueue.main.async { [weak self] in
                guard let self, self.streamSession == session else { return }
                self.append(String(format: "Mirror Wall app: video arriving again after %.1f s with none", gap))
            }
        }
        lastPacketAt = arrivedAt
        var rendered = false
        for frame in frames {
            let shown = renderer.render(frame, arrival: arrivedAt)
            meter.frame(at: arrivedAt, isKeyframe: frame.isKeyframe, macTime: shown ? Self.uptime() - arrivedAt : nil)
            rendered = rendered || shown
        }
        if let snapshot = meter.snapshotIfDue(at: arrivedAt) {
            let codec = renderer.codecDescription
            let (counts, waitingForKeyframe) = renderer.takeCounts()
            DispatchQueue.main.async { [weak self] in
                guard let self, self.streamSession == session else { return }
                self.stats.stream = snapshot
                self.stats.codec = codec
                self.append(Self.countsLine(snapshot, counts, waitingForKeyframe: waitingForKeyframe, state: self.state))
            }
        }
        guard rendered else { return }

        // Tell the UI at most a few times a second; the layer shows every frame by itself.
        let now = CFAbsoluteTimeGetCurrent()
        let dimensions = renderer.dimensions
        let sizeChanged = dimensions?.width != lastDimensions?.width || dimensions?.height != lastDimensions?.height
        guard sizeChanged || now - lastNotified > 0.5 else { return }
        lastNotified = now
        lastDimensions = dimensions

        DispatchQueue.main.async { [weak self] in
            guard let self, self.streamSession == session else { return }
            self.lastFrameAt = Date()
            if !self.hasPicture { self.hasPicture = true }
            if let dimensions {
                let size = CGSize(width: Int(dimensions.width), height: Int(dimensions.height))
                if self.videoSize != size { self.videoSize = size }
                self.lastPictureSize = size
            }
            self.lastSignOfLifeAt = Date()
            let pauseSettled = self.pausedAt.map { Date().timeIntervalSince($0) > 3 } ?? true
            if self.state != .live && self.state != .disconnected && (self.state != .paused || pauseSettled) {
                self.state = .live
            }
        }
    }

    /// Once a second while video arrives, what happened to it in the app, so a log shows where a
    /// frozen picture stops: frames not arriving, not decoding, or not reaching the screen.
    private static func countsLine(_ snapshot: StreamSnapshot, _ counts: H264Renderer.Counts, waitingForKeyframe: Bool, state: State) -> String {
        var line = String(format: "Mirror Wall app counts: %.1f s, %d packets (%d lost), %d frames in (%d keyframes, %d skipped), "
                          + "%d decoded, %d decode errors, %d shown, %.1f Mbps",
                          snapshot.seconds, snapshot.packets, snapshot.packetsLost, snapshot.framesArrived,
                          snapshot.keyframesArrived, snapshot.framesSkipped, counts.decoded, counts.decodeErrors,
                          counts.shown, snapshot.bitsPerSecond / 1e6) + ", \(state)"
        if waitingForKeyframe { line += ", waiting for a keyframe" }
        if counts.decodeErrors > 0 { line += ", last decode error \(counts.lastDecodeError)" }
        if counts.layerResets > 0 { line += ", \(counts.layerResets) display resets" }
        return line
    }

    // MARK: - Android phones (Mirror Wall Cast)

    private func startCastServer() {
        androidProblem = nil
        let port = config.castPort
        let server = CastServer(
            port: port, name: config.name, requestPairingCooldown: requestPairingCooldown
        ) { [weak self] phone in
            self?.castPhoneConnected(phone)
        }
        server.onListenFailed = { [weak self, weak server] in
            guard let self, let server, self.castServer === server else { return }
            self.androidProblem = "Port \(port) couldn't be opened"
            self.append("Android phones can't connect to this slot: couldn't listen on port \(port)")
        }
        do {
            server.setAdvertised(!carriesPhoneFrames)
            try server.start()
            castServer = server
        } catch {
            androidProblem = "Port \(port) couldn't be opened"
            append("Android phones can't connect to this slot: couldn't listen on port \(port) (\(error))")
        }
    }

    /// Cast queue: wires up a new connection. Nothing is decided until the phone says hello.
    private func castPhoneConnected(_ phone: CastConnection) {
        phone.onMessage = { [weak self, weak phone] message in
            guard let self, let phone else { return }
            switch message {
            case .video(let captureMicros, let accessUnit):
                if phone.isAccepted { self.handleCastVideo(captureMicros: captureMicros, accessUnit: accessUnit, from: phone) }
            default:
                DispatchQueue.main.async { self.castMessage(message, from: phone) }
            }
        }
        phone.onClose = { [weak self, weak phone] in
            DispatchQueue.main.async {
                guard let self, let phone else { return }
                self.castPhoneLeft(phone)
            }
        }
    }

    private func castMessage(_ message: CastMessage, from phone: CastConnection) {
        if case .hello(let hello) = message {
            castHello(hello, from: phone)
            return
        }
        guard phone === castPhone else { return }
        switch message {
        case .paused: apply(.streamPaused)
        case .resumed: apply(.streamStarted)
        case .heartbeat:
            apply(.heartbeat)
            // A still screen sends no pictures; don't leave the last second's numbers up.
            if let lastFrameAt, Date().timeIntervalSince(lastFrameAt) > 1.5, stats.stream?.framesPerSecond != 0 {
                stats.stream?.framesPerSecond = 0
                stats.stream?.bitsPerSecond = 0
            }
            phone.send(.ping(DispatchTime.now().uptimeNanoseconds))
        case .pong(let sentAt):
            let now = DispatchTime.now().uptimeNanoseconds
            if now > sentAt { stats.roundTrip = Double(now - sentAt) / 1e9 }
        case .bye: append("\(phoneName ?? "The Android phone") stopped sharing")
        case .orientation(let turns): if phoneTurns != turns { phoneTurns = turns }
        case .log(let payload): savePhoneLog(payload)
        default: break
        }
    }

    /// The phone sent its recent log (when it connected, or as it stopped sharing). It's saved next
    /// to this slot's log as phone-<name>-<id>.log, replacing that phone's last one, so it can be
    /// read, or collected with the rest by File ▸ Collect Logs…, without touching the phone.
    private func savePhoneLog(_ payload: [UInt8]) {
        guard let hello = castPhoneHello else { return }
        let folder = Self.logsFolder
        let slotName = name
        DispatchQueue.global(qos: .utility).async { [weak self] in
            let result = Result {
                try PhoneLog.save(payload: payload, phoneName: hello.name, model: hello.model, deviceID: hello.deviceID, slot: slotName, into: folder)
            }
            DispatchQueue.main.async {
                switch result {
                case .success(let saved?):
                    self?.append("Saved \(hello.name)'s log (\(saved.lines) lines) to \(saved.url.lastPathComponent)")
                case .success(nil): break
                case .failure(let error):
                    self?.append("Couldn't save \(hello.name)'s log: \(error.localizedDescription)")
                }
            }
        }
    }

    private func castHello(_ hello: CastHello, from phone: CastConnection) {
        guard castServer != nil, castPhone == nil else {
            phone.refuse("\(name) is showing another phone.")
            return
        }
        if state == .connecting || state == .live || state == .paused {
            phone.refuse("\(name) is showing \(phoneName ?? "another phone").")
            return
        }
        // With pairing required, being paired is what lets an Android phone in; the allow-list is
        // for everything else.
        if !castTrust.requirePairing, let allowedDevices, !allowedDevices.contains(hello.deviceID) {
            onPhoneSeen?(KnownPhone(deviceID: hello.deviceID, name: hello.name, model: hello.model, lastSeen: Date()))
            append("Turned away \(hello.name) (\(hello.model)): not on the allow-list")
            phone.refuse("This phone isn't allowed on \(name). It can be allowed in Mirror Wall's Settings.")
            return
        }
        let decision = castTrust.decision(for: hello)
        if let checking = castPhoneChecking {
            // A newcomer about to be turned away takes nobody's place.
            let canReplace = decision != .pairedPhoneRequiresEncryption
                && (!castTrust.requirePairing || decision == .secure(paired: true))
            guard checking.makeWayForNewcomer(canReplacePairing: canReplace) else {
                phone.refuse("\(name) is pairing with another phone. Try again in a minute.")
                return
            }
            closePairingCode()
        }
        castPhoneChecking = phone
        phone.authenticate(hello, decision: decision, requirePairing: castTrust.requirePairing,
                           slotName: name, computerName: SlotStore.computerName ?? name, showCode: { [weak self, weak phone] code in
            guard let self, let phone else { return }
            guard let code else {
                if self.pairingPhone === phone { self.closePairingCode() }
                return
            }
            guard self.castPhoneChecking === phone else { return }
            self.pairingPhone = phone
            self.append("Pairing an Android phone: \(hello.name) (\(hello.model)), code shown on this Mac")
            self.onPairingCode?(CastPairingPrompt(phoneName: hello.name, phoneModel: hello.model, code: code) { [weak phone] in
                phone?.cancelPairing()
            })
        }) { [weak self, weak phone] result in
            guard let self, let phone, self.castPhoneChecking === phone else { return }
            self.castPhoneChecking = nil
            if self.pairingPhone === phone { self.closePairingCode() }
            self.castPhoneReady(hello, from: phone, result)
        }
    }

    private func closePairingCode() {
        guard pairingPhone != nil else { return }
        pairingPhone = nil
        onPairingCode?(nil)
    }

    /// The phone is through pairing or the handshake (or needed neither): it takes the slot,
    /// unless something else took it meanwhile.
    private func castPhoneReady(_ hello: CastHello, from phone: CastConnection, _ result: CastAuthentication) {
        guard castServer != nil, castPhone == nil else {
            phone.refuse("\(name) is showing another phone.")
            return
        }
        if state == .connecting || state == .live || state == .paused {
            phone.refuse("\(name) is showing \(phoneName ?? "another phone").")
            return
        }
        var secure = false
        if case .secure(let key, let newlyPaired) = result {
            secure = true
            if newlyPaired {
                append("Paired \(hello.name) (\(hello.model)) with this Mac")
                onPhonePaired?(PairedPhone(key: key, name: hello.name, model: hello.model, deviceID: hello.deviceID, pairedAt: Date()))
            }
        }
        castPhone = phone
        castPhoneHello = hello
        phoneTurns = nil
        append("Android phone connecting: \(hello.name) (\(hello.model)) from \(phone.remoteDescription)\(secure ? ", paired and encrypted" : "")")
        // Take the slot off iPhones' Screen Mirroring list while the Android phone has it. The
        // generation bump keeps the stopping uxplay's exit, and any pending restart, from
        // touching the slot.
        generation += 1
        stopReceiver()
        resetStream()
        apply(.clientConnecting(name: hello.name, model: hello.model, deviceID: hello.deviceID))
        stats.link = secure ? "Network, paired and encrypted" : "Network, not encrypted"
        streamLock.withLock { streamingPhone = phone }
        phone.accept(CastWelcome(slot: name, maxFrameRate: maxFrameRate, sharpPicture: sharpPicture))
    }

    /// The Android phone hung up, or the connection broke. Ends like an iPhone disconnecting:
    /// Disconnected, then a fresh uxplay so iPhones can see the slot again.
    private func castPhoneLeft(_ phone: CastConnection) {
        if phone === castPhoneChecking { castPhoneChecking = nil }
        if phone === pairingPhone { closePairingCode() }
        guard phone === castPhone else { return }
        append("\(phoneName ?? "The Android phone") disconnected")
        phoneDropped()
    }

    // MARK: - Main queue

    /// Logs a line. Only the receiver's own output is read for events: Mirror Wall's lines can
    /// quote a phone's name, and a name like "x connection request from y with deviceID z" must
    /// not look like the receiver reporting a phone.
    private func append(_ line: String, fromReceiver: Bool = false) {
        let event = fromReceiver ? UxPlayEvent(line: line) : nil
        var line = line
        // In case the receiver mentions the Direct Connection PIN, which the log shouldn't show.
        if fromReceiver, let directLinkPIN, line.range(of: "pin", options: .caseInsensitive) != nil {
            line = line.replacingOccurrences(of: String(format: "%04d", min(max(directLinkPIN, 1), 9999)), with: "****")
        }
        // Latency reports come every second; they feed the stats overlay, not the log.
        if case .videoLatency? = event {} else {
            let stamp = Self.timeFormatter.string(from: Date())
            if logFile != nil, !stamp.hasPrefix(logFileDay) {
                // A new day: start a new file, so History holds one file per slot per day.
                openLogFile()
            }
            try? logFile?.write(contentsOf: Data((stamp + " " + line + "\n").utf8))
            // Once-a-second counts go to the file only, so they don't crowd the log window.
            if !line.hasPrefix("Mirror Wall app counts:") && !line.contains("Mirror Wall receiver counts:") {
                log.lines.append(line)
                if log.lines.count > 300 { log.lines.removeFirst(log.lines.count - 300) }
            }
        }
        if let event {
            apply(event)
        }
    }

    /// A phone newer than this copy of Mirror Wall's name table connects with a model code that has
    /// no name yet ("iPhone18,9"). Asks PhoneModelDirectory for it, which asks AppleDB once and
    /// remembers, then shows the name where the code was.
    private func lookUpModelName(_ model: String) {
        guard !model.isEmpty, !phoneModelIsKnown(model) else { return }
        Task { [weak self] in
            let result = await PhoneModelDirectory.shared.lookUp(model)
            DispatchQueue.main.async {
                guard let self else { return }
                switch result {
                case .found(let name):
                    self.append("Looked up \(model) online: \(name)")
                    if self.config.lastPhoneModel == model { self.stats.phoneModel = name }
                case .notFound:
                    self.append("The online list has no name for \(model) yet")
                case .failed(let reason):
                    self.append("Couldn't look up the name of \(model) online: \(reason)")
                case .skipped:
                    break
                }
            }
        }
    }

    private func apply(_ event: UxPlayEvent) {
        switch event {
        case .remoteAddress(let interface):
            // The direct link is its own network interface: "awdl0", or "llw0" for its low-latency twin.
            var name = [CChar](repeating: 0, count: Int(IF_NAMESIZE))
            let direct = interface.map { $0 != 0 && if_indextoname($0, &name) != nil && ["awdl", "llw"].contains { String(cString: name).hasPrefix($0) } } ?? false
            if direct != viaDirectLink { viaDirectLink = direct }
            stats.link = direct ? "Direct (no shared network)" : "Network"
        case .clientConnecting(let name, let model, let deviceID):
            // A request can follow the first pictures or come from a phone uxplay won't admit.
            // Split the movie for a different phone while keeping the decoder and its callbacks.
            let differentPhone = recordingDeviceID != nil && (recordingDeviceID != deviceID || phoneName != name)
            let now = Date()
            phoneName = name
            if !hasPicture || differentPhone || connectedSince == nil { connectedSince = now }
            recordingDeviceID = deviceID
            recorderLock.withLock {
                if differentPhone {
                    recorder?.endFile()
                    recordingSession += 1
                }
                recorder?.source = RecordingSource(name: name, deviceID: deviceID, session: recordingSession)
            }
            stats.phoneModel = model.isEmpty ? nil : phoneModelName(model)
            lookUpModelName(model)
            stats.connections += 1
            if !deviceID.isEmpty {
                onPhoneSeen?(KnownPhone(deviceID: deviceID, name: name, model: model, lastSeen: Date()))
            }
            if config.lastPhoneName != name || (!model.isEmpty && config.lastPhoneModel != model) {
                objectWillChange.send()
                config.lastPhoneName = name
                if !model.isEmpty { config.lastPhoneModel = model }
                updateFeedBezel()
                onConfigChanged?()
            }
            lastSignOfLifeAt = hasPicture ? now : nil
            state = hasPicture ? .live : .connecting
        case .streamStarted:
            if state == .paused || (hasPicture && (state == .connecting || state == .disconnected)) {
                state = hasPicture ? .live : .connecting
            }
        case .streamPaused:
            pausedAt = Date()
            if state == .live || state == .connecting { state = .paused }
        case .openConnections(0), .lostConnection:
            if state != .waiting && state != .disconnected {
                phoneDropped()
            }
        case .heartbeat:
            lastSignOfLifeAt = Date()
            stats.heartbeat()
        case .networkRoundTrip(let seconds):
            stats.roundTrip = seconds
        case .videoLatency(let seconds):
            stats.recordLatency(seconds)
        case .openConnections:
            break
        }
    }

    private func startWatchdog() {
        watchdog?.invalidate()
        // In the common modes, so it keeps checking while a menu is open (a plain scheduled
        // timer waits until the menu closes, and a silent phone then looks live for longer).
        let timer = Timer(timeInterval: 2, repeats: true) { [weak self] _ in
            self?.checkForSilence()
        }
        RunLoop.main.add(timer, forMode: .common)
        watchdog = timer
    }

    private func checkForSilence() {
        // iPhones only: an Android phone keeps checking in with its screen off, and says itself
        // when its screen comes back on.
        if state == .paused, castPhone == nil, let pausedAt, let lastSignOfLifeAt,
           Date().timeIntervalSince(pausedAt) > Self.stillScreenLimit,
           Date().timeIntervalSince(lastSignOfLifeAt) <= Self.silenceLimit {
            append("Still connected \(Int(Self.stillScreenLimit)) seconds after the phone paused its stream, so its screen is on; showing it as live")
            state = .live
            return
        }
        guard carriesPhoneFrames else { return }
        // A request alone starts the longer clock. A check-in or a picture switches to the
        // normal silence limit. Receiver start/pause messages don't count as check-ins.
        let limit = lastSignOfLifeAt == nil ? Self.connectingSilenceLimit : Self.silenceLimit
        guard let last = lastSignOfLifeAt ?? connectedSince, Date().timeIntervalSince(last) >= limit else { return }
        append("No check-in or video from the phone for \(Int(limit)) seconds; treating it as disconnected")
        if viaDirectLink, state == .paused {
            append("It was on Direct Connection with its screen off: a locked iPhone can stop using the direct link, and then needs the slot picked again")
        }
        phoneDropped()
    }

    private func phoneDropped() {
        let wasMirroring = carriesPhoneFrames
        resetStream()
        castPhone = nil
        castPhoneHello = nil
        phoneTurns = nil
        viaDirectLink = false
        stats.link = nil
        state = .disconnected
        restartReceiverSoon()
        if wasMirroring { onPhoneDropped?() }
    }

    /// After a phone disconnects, uxplay sometimes fails to rebuild its video output. Start a fresh
    /// receiver after a moment if the slot is still disconnected from that same drop.
    private func restartReceiverSoon() {
        let currentGeneration = generation
        let droppedSession = streamSession
        // A moment for uxplay to finish logging the disconnect.
        DispatchQueue.main.asyncAfter(deadline: .now() + 1) { [weak self] in
            guard let self, self.generation == currentGeneration, self.streamSession == droppedSession,
                  self.state == .disconnected else { return }
            if self.hasPicture {
                if self.connectedSince == nil { self.connectedSince = Date() }
                self.state = .live
                return
            }
            guard let uxplay = self.uxplayURL else { return }
            let phone = self.phoneName
            self.append("Restarting the receiver so the next connection starts fresh")
            self.stop()
            self.start(uxplay: uxplay, freshLog: false)
            if self.state == .waiting {
                self.phoneName = phone
                self.state = .disconnected
            }
        }
    }

    /// Each log file line starts with the time, e.g. "2026-11-03 13:14:20.123".
    private static let timeFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.dateFormat = "yyyy-MM-dd HH:mm:ss.SSS"
        return formatter
    }()

    /// Seconds on a steady clock, for timing frames.
    private static func uptime() -> Double {
        Double(DispatchTime.now().uptimeNanoseconds) / 1e9
    }

    /// ~/Library/Logs/MirrorWall: the slots' logs, with a month of older ones in History.
    static var logsFolder: URL {
        FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent("Library/Logs/MirrorWall")
    }

    /// Mirrors the log to ~/Library/Logs/MirrorWall/slot-N.log for troubleshooting. Each start,
    /// and each new day, moves the log so far to History, where logs are kept for 30 days.
    private func openLogFile() {
        try? logFile?.close()
        logFile = nil
        let folder = Self.logsFolder
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        let url = folder.appendingPathComponent("slot-\(config.id).log")
        let history = folder.appendingPathComponent(LogHistory.folderName)
        // Earlier versions kept only the log before last, under this name.
        LogHistory.archive(folder.appendingPathComponent("slot-\(config.id).previous.log"), slot: config.id, into: history)
        LogHistory.archive(url, slot: config.id, into: history)
        FileManager.default.createFile(atPath: url.path, contents: nil)
        logFile = try? FileHandle(forWritingTo: url)
        logFileDay = String(Self.timeFormatter.string(from: Date()).prefix(10))
    }

    private func processExited(_ status: Int32) {
        append("uxplay exited with status \(status)")
        process = nil
        let now = Self.uptime()
        guard let uxplay = uxplayURL, let processStartedAt,
              restartBudget.allowRestart(at: now, receiverUptime: now - processStartedAt) else {
            fail("The receiver stopped (exit status \(status)). Use Restart, or check the log.")
            return
        }
        let wasMirroring = carriesPhoneFrames
        let phone = phoneName
        append("Starting a fresh receiver")
        stop()
        start(uxplay: uxplay, freshLog: false)
        if wasMirroring || phone != nil, state == .waiting {
            phoneName = phone
            state = .disconnected
        }
        if wasMirroring { onPhoneDropped?() }
    }
}

/// A slot's recent receiver output, for the log window.
final class SlotLog: ObservableObject {
    @Published var lines: [String] = []
}
