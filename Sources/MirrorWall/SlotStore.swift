import AppKit
import Combine
import Foundation
import MirrorCore
import SwiftUI

/// The list of slots, their own windows, the uxplay location, and persistence of all three.
@MainActor
final class SlotStore: ObservableObject {
    @Published private(set) var slots: [Slot] = []
    @Published private(set) var uxplayURL: URL?
    /// Slots currently shown in a window of their own.
    @Published private(set) var poppedOutIDs: Set<Int> = []
    /// The most frames a second phones are asked to send (30 or 60).
    @Published private(set) var maxFrameRate: Int
    /// Shows frames at the pace the phone captured them, a moment later, instead of as they arrive.
    @Published private(set) var smoothMotion: Bool
    /// Offers phones H.265, for portrait pictures twice as tall and wide. Off by default.
    @Published private(set) var sharpPicture: Bool
    /// The PIN phones type the first time they mirror to a slot over the direct iPhone-to-Mac
    /// link (a slot's Direct Connection). Random per Mac until the person sets their own.
    @Published private(set) var directLinkPIN: Int
    /// Looks for AirPlay Receiver being switched on while a slot is waiting for it.
    private var airPlayReceiverTimer: Timer?
    /// Whether macOS says AirPlay Receiver is on. The receiver refuses to start with the direct
    /// link otherwise, so the slots only ask for it while this is true.
    @Published private(set) var airPlayReceiverOn = SlotStore.readAirPlayReceiverOn()

    /// What `defaults -currentHost read com.apple.controlcenter AirplayReceiverEnabled` reports,
    /// which is what uxplay checks. macOS saves no value until the switch has been flipped once.
    nonisolated static func readAirPlayReceiverOn() -> Bool {
        let value = CFPreferencesCopyValue("AirplayReceiverEnabled" as CFString, "com.apple.controlcenter" as CFString, kCFPreferencesCurrentUser, kCFPreferencesCurrentHost)
        return (value as? Bool) ?? ((value as? NSNumber)?.boolValue ?? false)
    }

    private func directLinkPIN(for slot: Slot) -> Int? {
        slot.wantsDirectLink && airPlayReceiverOn ? directLinkPIN : nil
    }

    /// Whether a slot has Direct Connection on but macOS's AirPlay Receiver is off, so it can't
    /// work yet.
    var directLinkWaitingForAirPlayReceiver: Bool {
        !airPlayReceiverOn && slots.contains(where: \.wantsDirectLink)
    }
    /// The size of slots' own windows.
    @Published private(set) var popOutSize: PopOutSize
    /// With a Custom size, whether windows' sizes are locked against dragging. On by default.
    @Published private(set) var popOutSizeLocked: Bool
    /// Phones that have mirrored to this Mac, newest first.
    @Published private(set) var knownPhones: [KnownPhone]
    /// When on, only phones in `allowedDeviceIDs` can mirror. Off by default: any phone can.
    @Published private(set) var allowListEnabled: Bool
    @Published private(set) var allowedDeviceIDs: Set<String>
    /// Android phones have to be paired with this Mac once before they can share to it, and are
    /// encrypted from then on. Off by default: any Android phone can connect, as before.
    @Published private(set) var requireCastPairing: Bool
    /// Android phones paired with this Mac, newest first. They connect encrypted either way.
    @Published private(set) var pairedPhones: [PairedPhone]
    /// The window showing a pairing code, for each slot an Android phone is pairing with.
    private var pairingWindows: [Int: CastPairingWindow] = [:]
    /// What slots show while no phone is mirroring, unless a slot has its own.
    @Published private(set) var defaultStandby: StandbyPicture
    /// Every slot sends its picture to OBS unless turned off in its own menu. Off by default.
    @Published private(set) var obsFeedForAllSlots: Bool
    /// Reopens the slots' own windows that were open when Mirror Wall last quit. Off by default.
    @Published private(set) var reopensOwnWindows: Bool
    /// Every slot shows a phone frame around its picture unless turned off in its own menu. Off by default.
    @Published private(set) var bezelsForAllSlots: Bool
    /// Keeps the Mac and its screen from going to sleep while a phone is mirroring or a slot is
    /// recording. On by default.
    @Published private(set) var keepsMacAwake: Bool
    /// What's on the Stage window and where: phones, Mac windows and cameras, and saved layouts.
    let stage: StageController
    let streamDeck = StreamDeckControl()
    lazy var streamDeckSetup = StreamDeckSupport(control: streamDeck)

    private let defaults = UserDefaults.standard
    private let slotsKey = "slots"
    private let uxplayPathKey = "uxplayPath"
    private let poppedOutKey = "poppedOutSlots"
    private let maxFrameRateKey = "maxFrameRate"
    private let smoothMotionKey = "smoothMotion"
    private let sharpPictureKey = "sharpPicture"
    private let directLinkPINKey = "directLinkPIN"
    private let popOutSizeKey = "popOutSize"
    private let popOutSizeLockedKey = "popOutSizeLocked"
    private let knownPhonesKey = "knownPhones"
    private let allowListEnabledKey = "allowListEnabled"
    private let allowedDevicesKey = "allowedDevices"
    private let requireCastPairingKey = "requireCastPairing"
    private let pairedPhonesKey = "pairedPhones"
    private let defaultStandbyKey = "defaultStandby"
    private let obsFeedForAllSlotsKey = "obsFeedForAllSlots"
    private let reopensOwnWindowsKey = "reopenOwnWindows"
    private let bezelsForAllSlotsKey = "bezelsForAllSlots"
    private let keepsMacAwakeKey = "keepMacAwake"
    static let bounceKey = "bounceOnDisconnect"
    /// Shows Mirror Wall's icon in the menu bar, and keeps the app running (and mirroring) when
    /// the wall's window is closed. On by default.
    static let menuBarIconKey = "showMenuBarIcon"
    /// Settings › General: open to the Stage at launch, with the wall tucked away.
    static let opensToStageKey = "opensToStage"
    /// Settings › General › Video: use the GPU to decode video when it can. On by default.
    nonisolated static let hardwareDecodingKey = "hardwareDecoding"
    nonisolated static var hardwareDecoding: Bool {
        UserDefaults.standard.object(forKey: hardwareDecodingKey) as? Bool ?? true
    }
    /// Settings › Wall & Stage › Stage › Phones on the Stage (StagePhones).
    static let stagePhonesKey = "stagePhones"
    static let streamDeckKey = "streamDeckEnabled"
    /// Settings › Phones › Android phones: show a QR code for Android phones on empty slots (on by default).
    static let androidQRKey = "showAndroidQR"
    /// Settings › Wall & Stage › Wall: keep slots with no phone in the wall's grid instead of the
    /// Free slots column beside it. Off by default.
    static let emptySlotsInWallKey = "emptySlotsInWall"

    /// Which phones the Stage shows, chosen in Settings › Wall & Stage › Stage.
    enum StagePhones: String, CaseIterable, Identifiable {
        /// None at launch; put phones on it as you go (the default).
        case none
        /// Every phone, as it connects.
        case all
        /// The phones ticked last time, remembered from one launch to the next.
        case chosen

        var id: String { rawValue }

        var title: String {
            switch self {
            case .none: return "None until I add them"
            case .all: return "Every phone that connects"
            case .chosen: return "The phones I chose last time"
            }
        }

        static var current: StagePhones {
            UserDefaults.standard.string(forKey: stagePhonesKey).flatMap(StagePhones.init(rawValue:)) ?? .none
        }
    }

    private var popOutWindows: [Int: PopOutWindow] = [:]
    @Published private var stageWindow: StageWindow?
    /// Watches each slot's state, to send its standby picture to OBS when the phone leaves.
    private var standbyWatchers: [Int: AnyCancellable] = [:]
    /// Watches each slot's state and recording, to keep the Mac awake while any is in use.
    private var awakeWatchers: [Int: AnyCancellable] = [:]
    /// Puts a phone on the Stage as it connects (see watchForStage).
    private var stageWatchers: [Int: AnyCancellable] = [:]
    /// Slots with a phone connected, so a phone only goes on the Stage when it first connects and
    /// taking it off mid-demo sticks until it reconnects.
    private var connectedSlotIDs: Set<Int> = []
    /// True while a phone is connecting, mirroring or has its screen off, or a slot is recording.
    @Published private(set) var anySlotInUse = false
    /// Held while the Mac is being kept awake.
    private var awakeActivity: NSObjectProtocol?
    /// Set while quitting, so windows closing then are still reopened next launch.
    private var terminating = false

    static let maxSlots = 8

    init() {
        stage = StageController()
        defaults.register(defaults: [Self.bounceKey: true, popOutSizeLockedKey: true, keepsMacAwakeKey: true, Self.menuBarIconKey: true])
        let saved = defaults.data(forKey: slotsKey).flatMap { try? JSONDecoder().decode([SlotConfig].self, from: $0) }
        var configs = saved ?? (1...2).map { SlotConfig(id: $0, name: SlotConfig.defaultName(for: $0, computerName: Self.computerName)) }
        // Slots still on a name earlier versions gave them take the current default, so two Macs'
        // slots can be told apart on the phone.
        for index in configs.indices where SlotConfig.isOldDefaultName(configs[index].name, id: configs[index].id, computerName: Self.computerName) {
            configs[index].name = SlotConfig.defaultName(for: configs[index].id, computerName: Self.computerName)
        }
        let savedRate = defaults.integer(forKey: maxFrameRateKey)
        maxFrameRate = SlotConfig.frameRates.contains(savedRate) ? savedRate : 30
        smoothMotion = defaults.bool(forKey: smoothMotionKey)
        sharpPicture = defaults.bool(forKey: sharpPictureKey)
        var pin = defaults.integer(forKey: directLinkPINKey)
        // Any PIN Settings takes, 0001 to 9999; a new one is picked only when none is saved.
        if !(1...9999).contains(pin) {
            pin = Int.random(in: 1000...9999)
            defaults.set(pin, forKey: directLinkPINKey)
        }
        directLinkPIN = pin
        popOutSize = defaults.string(forKey: popOutSizeKey).flatMap(PopOutSize.init(rawValue:)) ?? .medium
        popOutSizeLocked = defaults.bool(forKey: popOutSizeLockedKey)
        knownPhones = defaults.data(forKey: knownPhonesKey).flatMap { try? JSONDecoder().decode([KnownPhone].self, from: $0) } ?? []
        allowListEnabled = defaults.bool(forKey: allowListEnabledKey)
        allowedDeviceIDs = Set(defaults.stringArray(forKey: allowedDevicesKey) ?? [])
        requireCastPairing = defaults.bool(forKey: requireCastPairingKey)
        pairedPhones = defaults.data(forKey: pairedPhonesKey).flatMap { try? JSONDecoder().decode([PairedPhone].self, from: $0) } ?? []
        defaultStandby = defaults.data(forKey: defaultStandbyKey).flatMap { try? JSONDecoder().decode(StandbyPicture.self, from: $0) } ?? .message
        obsFeedForAllSlots = defaults.bool(forKey: obsFeedForAllSlotsKey)
        reopensOwnWindows = defaults.bool(forKey: reopensOwnWindowsKey)
        bezelsForAllSlots = defaults.bool(forKey: bezelsForAllSlotsKey)
        keepsMacAwake = defaults.bool(forKey: keepsMacAwakeKey)
        // The Stage starts empty unless it's set to remember the phones chosen last time.
        let clearsStage = StagePhones.current != .chosen && configs.contains { $0.onStage != nil }
        if clearsStage {
            for index in configs.indices { configs[index].onStage = nil }
        }
        slots = configs.map { Slot(config: $0) }
        uxplayURL = Self.locateUxPlay(savedPath: defaults.string(forKey: uxplayPathKey))
        slots.forEach(watch)
        if saved != nil || clearsStage { save() }
        updateWindowTitles() // also starts the OBS feeds that were on
        stage.attach(self)
    }

    /// The Mac's name, as set in System Settings › General › Sharing.
    nonisolated static var computerName: String? {
        Host.current().localizedName
    }

    /// Saves a slot's config when it learns a new phone's name, and retitles windows to match.
    private func watch(_ slot: Slot) {
        slot.maxFrameRate = maxFrameRate
        slot.renderer.smoothMotion = smoothMotion
        slot.sharpPicture = sharpPicture
        slot.directLinkPIN = directLinkPIN(for: slot)
        if slot.wantsDirectLink && !airPlayReceiverOn {
            // Once the slot is in the list: start looking for AirPlay Receiver being switched on.
            DispatchQueue.main.async { [weak self] in self?.recheckAirPlayReceiver() }
        }
        slot.allowedDevices = allowedDevices
        slot.castTrust = castTrust
        slot.onPhonePaired = { [weak self] phone in
            MainActor.assumeIsolated { self?.addPairedPhone(phone) }
        }
        slot.onPairingCode = { [weak self, weak slot] prompt in
            MainActor.assumeIsolated {
                guard let self, let slot else { return }
                self.showPairing(prompt, for: slot)
            }
        }
        slot.showsBezel = slot.config.bezel ?? bezelsForAllSlots
        slot.onConfigChanged = { [weak self] in
            MainActor.assumeIsolated {
                self?.save()
                self?.updateWindowTitles()
            }
        }
        slot.onPhoneSeen = { [weak self] phone in
            MainActor.assumeIsolated { self?.remember(phone) }
        }
        slot.onPhoneDropped = { [weak self] in
            MainActor.assumeIsolated { self?.alertPhoneDropped() }
        }
        // Deferred to the next turn of the main queue, because @Published sends before the
        // property changes.
        standbyWatchers[slot.id] = slot.$state.combineLatest(slot.$hasPicture)
            .receive(on: DispatchQueue.main)
            .sink { [weak self, weak slot] _ in
                MainActor.assumeIsolated {
                    if let self, let slot { self.sendStandbyToOBS(slot) }
                }
            }
        awakeWatchers[slot.id] = slot.$state.combineLatest(slot.$recordingSince)
            .receive(on: DispatchQueue.main)
            .sink { [weak self] _ in
                MainActor.assumeIsolated { self?.updateKeepAwake() }
            }
        watchForStage(slot)
    }

    /// With Settings › Wall & Stage › Stage › Phones on the Stage set to every phone, a phone that
    /// connects goes on the Stage. It can still be taken off from the Stage's control bar; that
    /// holds until the phone disconnects and connects again.
    private func watchForStage(_ slot: Slot) {
        stageWatchers[slot.id] = slot.$state
            .receive(on: DispatchQueue.main)
            .sink { [weak self, weak slot] _ in
                MainActor.assumeIsolated {
                    guard let self, let slot else { return }
                    let connected = slot.state == .connecting || slot.state == .live || slot.state == .paused
                    if connected, !self.connectedSlotIDs.contains(slot.id) {
                        self.connectedSlotIDs.insert(slot.id)
                        if StagePhones.current == .all, !slot.showsOnStage { self.setShowsOnStage(slot, on: true) }
                    } else if !connected {
                        self.connectedSlotIDs.remove(slot.id)
                    }
                }
            }
    }

    // MARK: - Allow-list and alerts

    /// The device IDs receivers are restricted to, or nil when any phone may connect.
    private var allowedDevices: [String]? {
        allowListEnabled ? allowedDeviceIDs.sorted() : nil
    }

    /// Phones turned away are remembered too (so they can be allowed), and an Android phone names
    /// its own ID, so the list is capped: past this, the oldest phones not allowed are dropped.
    static let knownPhonesLimit = 100

    private func remember(_ phone: KnownPhone) {
        knownPhones.removeAll { $0.deviceID == phone.deviceID }
        knownPhones.insert(phone, at: 0)
        while knownPhones.count > Self.knownPhonesLimit,
              let oldest = knownPhones.lastIndex(where: { !allowedDeviceIDs.contains($0.deviceID) }) {
            knownPhones.remove(at: oldest)
        }
        if let data = try? JSONEncoder().encode(knownPhones) { defaults.set(data, forKey: knownPhonesKey) }
    }

    func forget(_ phone: KnownPhone) {
        knownPhones.removeAll { $0.deviceID == phone.deviceID }
        if let data = try? JSONEncoder().encode(knownPhones) { defaults.set(data, forKey: knownPhonesKey) }
        setAllowed(phone, false)
    }

    /// Turning the allow-list on starts with every known phone ticked, so nobody is locked out
    /// by surprise.
    func setAllowListEnabled(_ enabled: Bool) {
        guard enabled != allowListEnabled else { return }
        if enabled && allowedDeviceIDs.isEmpty {
            allowedDeviceIDs = Set(knownPhones.map(\.deviceID))
            defaults.set(allowedDeviceIDs.sorted(), forKey: allowedDevicesKey)
        }
        allowListEnabled = enabled
        defaults.set(enabled, forKey: allowListEnabledKey)
        applyAllowList()
    }

    func setAllowed(_ phone: KnownPhone, _ allowed: Bool) {
        let before = allowedDeviceIDs
        if allowed { allowedDeviceIDs.insert(phone.deviceID) } else { allowedDeviceIDs.remove(phone.deviceID) }
        guard allowedDeviceIDs != before else { return }
        defaults.set(allowedDeviceIDs.sorted(), forKey: allowedDevicesKey)
        if allowListEnabled { applyAllowList() }
    }

    /// Receivers read the allow-list when they start, so each one restarts.
    private func applyAllowList() {
        for slot in slots {
            slot.allowedDevices = allowedDevices
            restart(slot)
        }
    }

    // MARK: - Android pairing

    private var castTrust: CastTrust {
        CastTrust(requirePairing: requireCastPairing, pairedKeys: Set(pairedPhones.map(\.key)),
                  pairedDeviceIDs: Set(pairedPhones.map(\.deviceID)))
    }

    /// Applies to Android phones that connect from now on; phones sharing now carry on.
    func setRequireCastPairing(_ on: Bool) {
        guard on != requireCastPairing else { return }
        requireCastPairing = on
        defaults.set(on, forKey: requireCastPairingKey)
        applyCastTrust()
    }

    /// The phone has to pair again to connect encrypted (or at all, with pairing required).
    func forgetPairedPhone(_ phone: PairedPhone) {
        pairedPhones.removeAll { $0.key == phone.key }
        savePairedPhones()
    }

    /// A phone that paired again (after reinstalling Mirror Wall Cast, say) replaces its old entry.
    private func addPairedPhone(_ phone: PairedPhone) {
        pairedPhones.removeAll { $0.key == phone.key || $0.deviceID == phone.deviceID }
        pairedPhones.insert(phone, at: 0)
        savePairedPhones()
    }

    private func savePairedPhones() {
        if let data = try? JSONEncoder().encode(pairedPhones) { defaults.set(data, forKey: pairedPhonesKey) }
        applyCastTrust()
    }

    private func applyCastTrust() {
        for slot in slots { slot.castTrust = castTrust }
    }

    /// Shows (or with nil closes) the window with the code an Android phone pairing with `slot`
    /// scans or types.
    private func showPairing(_ prompt: CastPairingPrompt?, for slot: Slot) {
        pairingWindows.removeValue(forKey: slot.id)?.dismiss()
        guard let prompt else { return }
        let id = slot.id
        pairingWindows[id] = CastPairingWindow(
            phoneName: prompt.phoneName,
            phoneModel: prompt.phoneModel,
            slotName: slot.name,
            code: prompt.code
        ) { [weak self] in
            self?.pairingWindows[id] = nil
            prompt.cancel()
        }
    }

    /// Bounces the Dock icon until Mirror Wall is clicked (macOS doesn't while it's in front).
    private func alertPhoneDropped() {
        guard defaults.bool(forKey: Self.bounceKey) else { return }
        NSApp.requestUserAttention(.criticalRequest)
    }

    // MARK: - uxplay

    /// Where to look for uxplay: the one packaged inside MirrorWall.app first (it brings its own
    /// GStreamer, so it works on any Mac), then any path the user picked, then the usual places.
    static func candidatePaths(savedPath: String?) -> [String] {
        let home = FileManager.default.homeDirectoryForCurrentUser.path
        // Where the milestone 1 test built UxPlay.
        let testFolders = ["casting app", "Apple Casting App"].map { home + "/Documents/Claude Code/\($0)/UxPlay" }
        let packaged = Bundle.main.resourceURL?.appendingPathComponent(PackagedReceiver.executablePathInResources).path
        return [packaged, savedPath].compactMap { $0 } + [
            "/opt/homebrew/bin/uxplay",
            "/usr/local/bin/uxplay",
        ] + testFolders.flatMap { [$0 + "/build/uxplay", $0 + "/uxplay"] }
    }

    static func locateUxPlay(savedPath: String?) -> URL? {
        candidatePaths(savedPath: savedPath)
            .first { FileManager.default.isExecutableFile(atPath: $0) }
            .map { URL(fileURLWithPath: $0) }
    }

    func chooseUxPlay() {
        let panel = NSOpenPanel()
        panel.title = "Choose the uxplay program"
        panel.message = "Pick the uxplay binary you built (for example UxPlay/build/uxplay)."
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        panel.allowsMultipleSelection = false
        panel.treatsFilePackagesAsDirectories = true
        guard panel.runModal() == .OK, let url = panel.url else { return }
        guard FileManager.default.isExecutableFile(atPath: url.path) else {
            NSSound.beep()
            return
        }
        defaults.set(url.path, forKey: uxplayPathKey)
        uxplayURL = url
        stopAll()
        startAll()
    }

    /// Stops uxplay processes left behind by an earlier run that crashed or was killed.
    /// They are recognised by the device IDs only Mirror Wall slots use (this Mac's, or the
    /// untagged ones versions before 0.150 used) and by having been orphaned: macOS hands a
    /// process whose parent ended to launchd (process 1), so a running Mirror Wall's own receivers
    /// are never touched.
    nonisolated static func stopLeftoverReceivers() {
        // This Mac's IDs without the slot number, e.g. "02:5A:1F:C3:09".
        let tag = SlotConfig(id: 1, name: "").deviceID(computer: ReceiverTag.current).dropLast(3)
        let pkill = Process()
        pkill.executableURL = URL(fileURLWithPath: "/usr/bin/pkill")
        pkill.arguments = ["-P", "1", "-f", "uxplay .*-m (02:00:00:00:00|\(tag)):[0-9A-F]{2}"]
        guard (try? pkill.run()) != nil else { return }
        pkill.waitUntilExit()
        if pkill.terminationStatus == 0 {
            Thread.sleep(forTimeInterval: 0.5) // let them release their ports
        }
    }

    // MARK: - Slots

    func startAll() {
        guard let uxplayURL else { return }
        slots.forEach { $0.start(uxplay: uxplayURL) }
    }

    func stopAll() {
        slots.forEach { $0.stop() }
    }

    var isAnyRecording: Bool { slots.contains { $0.recordingSince != nil } }

    func startAllRecordings() {
        slots.forEach { $0.startRecording() }
        objectWillChange.send()
    }

    func stopAllRecordings() {
        slots.forEach { $0.stopRecording() }
        objectWillChange.send()
    }

    func showRecordings() {
        SaveFolders.showInFinder(.recordings)
    }

    /// File ▸ Collect Logs…: every log in one zip on the Desktop, for sending along.
    func collectLogs() {
        LogCollector.collect(summary: slots.map { slot in
            "\(slot.name): \(slot.state)" + (slot.phoneName.map { ", \($0)" } ?? "")
        })
    }

    var canAddSlot: Bool { slots.count < Self.maxSlots }

    @discardableResult
    func addSlot(name: String? = nil) -> Slot? {
        guard canAddSlot else { return nil }
        let used = Set(slots.map(\.id))
        guard let id = (1...Self.maxSlots).first(where: { !used.contains($0) }) else { return nil }
        let tidy = name.map(SlotConfig.tidyName) ?? ""
        let slot = Slot(config: SlotConfig(id: id, name: tidy.isEmpty ? SlotConfig.defaultName(for: id, computerName: Self.computerName) : tidy))
        watch(slot)
        slots.append(slot)
        slots.sort { $0.id < $1.id }
        if let uxplayURL { slot.start(uxplay: uxplayURL) }
        save()
        updateWindowTitles()
        return slot
    }

    func remove(_ slot: Slot) {
        slot.stop()
        pairingWindows.removeValue(forKey: slot.id)?.dismiss()
        // A Direct Connection receiver can still write the list on its way out.
        ReceiverProcess.stops.beforeRelaunch { [self] in
            guard slots.contains(where: { $0 === slot }) else { return }
            // Settings may have queued another start while we waited.
            if slot.state != .stopped { slot.stop() }
            finishRemoving(slot)
        }
    }

    private func finishRemoving(_ slot: Slot) {
        do {
            try DirectConnectionPairing.shared.clearClients(for: slot.id)
        } catch {
            NSLog("Couldn't clear the Direct Connection list for slot \(slot.id): %@", error.localizedDescription)
            if !terminating, let uxplayURL { slot.start(uxplay: uxplayURL) }
            return
        }
        closeOwnWindow(slot)
        slot.setOBSFeed(false, name: "")
        slot.stopRecording()
        StandbyPictures.discard(slot.config.standby)
        standbyWatchers[slot.id] = nil
        awakeWatchers[slot.id] = nil
        stageWatchers[slot.id] = nil
        connectedSlotIDs.remove(slot.id)
        slots.removeAll { $0 === slot }
        save()
        updateWindowTitles()
        updateKeepAwake()
    }

    /// Changes the frame rate phones are asked for. Each receiver restarts to apply it, so phones
    /// mirroring now have to reconnect.
    func setMaxFrameRate(_ rate: Int) {
        guard rate != maxFrameRate, SlotConfig.frameRates.contains(rate) else { return }
        maxFrameRate = rate
        defaults.set(rate, forKey: maxFrameRateKey)
        for slot in slots {
            slot.maxFrameRate = rate
            restart(slot)
        }
    }

    /// Turns Smoother Motion on or off for every slot. Takes effect at once; nothing restarts.
    func setSmoothMotion(_ on: Bool) {
        guard on != smoothMotion else { return }
        smoothMotion = on
        defaults.set(on, forKey: smoothMotionKey)
        for slot in slots { slot.renderer.smoothMotion = on }
    }

    /// View › Sharper Picture: asks first when phones are mirroring, since the change restarts
    /// every receiver and drops them. With no phone on any slot it just switches.
    func confirmSharpPicture(_ on: Bool) {
        guard on != sharpPicture else { return }
        let phones = slots.filter(\.carriesPhoneFrames)
        if !phones.isEmpty {
            NSApp.activate(ignoringOtherApps: true)
            let alert = NSAlert()
            alert.alertStyle = .warning
            alert.messageText = "Turn \(on ? "on" : "off") Sharper Picture?"
            alert.informativeText = Self.sharpPictureWarning(phones.map { (phone: $0.phoneName, slot: $0.name) })
            alert.addButton(withTitle: on ? "Turn On" : "Turn Off")
            alert.addButton(withTitle: "Cancel")
            guard alert.runModal() == .alertFirstButtonReturn else { return }
        }
        setSharpPicture(on)
    }

    /// "Every slot restarts to apply this, so iPhone 17 Pro Max (Mirror Wall 1) will disconnect. …"
    static func sharpPictureWarning(_ phones: [(phone: String?, slot: String)]) -> String {
        let names = phones.map { "\($0.phone ?? "the phone") (\($0.slot))" }
        let list = names.count <= 1 ? (names.first ?? "")
            : names.dropLast().joined(separator: ", ") + " and " + names.last!
        return "Every slot restarts to apply this, so \(list) will disconnect. "
            + "iPhones have to start Screen Mirroring again; the Android app reconnects on its own."
    }

    /// Turns the sharper picture on or off. Each receiver restarts to apply it, so phones
    /// mirroring now have to reconnect.
    func setSharpPicture(_ on: Bool) {
        guard on != sharpPicture else { return }
        sharpPicture = on
        defaults.set(on, forKey: sharpPictureKey)
        for slot in slots {
            slot.sharpPicture = on
            restart(slot)
        }
    }

    /// Turns a slot's Direct Connection on or off: whether iPhones can reach it over the direct
    /// iPhone-to-Mac link. The slot's receiver restarts to apply it.
    func setDirectLink(_ slot: Slot, on: Bool) {
        guard on != slot.wantsDirectLink else { return }
        slot.rememberDirectLink(on)
        save()
        recheckAirPlayReceiver()
        guard on, !airPlayReceiverOn else { return }
        let alert = NSAlert()
        alert.messageText = "Turn on AirPlay Receiver to use Direct Connection"
        alert.informativeText = "In System Settings › General › AirDrop & Continuity, turn AirPlay Receiver off and on again. Direct Connection starts by itself once it's on."
        alert.addButton(withTitle: "OK")
        alert.runModal()
    }

    /// Shows how to reach this slot from Mirror Wall Cast on an Android phone: a QR code to scan,
    /// and under it the address to type into "Or connect by address" if scanning isn't possible.
    /// The QR code and the address only say where the slot is; they add no security.
    func showAndroidAddress(for slot: Slot) {
        let port = slot.config.castPort
        let alert = NSAlert()
        if let problem = slot.androidProblem {
            alert.messageText = "Android phones can't connect to \(slot.name)"
            alert.informativeText = "\(problem), most likely because another program is using it. Close that program, then choose Restart Receiver for this slot."
            alert.addButton(withTitle: "OK")
            alert.runModal()
            return
        }
        let hosts = ComputerAddress.ipv4()
        guard !hosts.isEmpty else {
            alert.messageText = "Android address for \(slot.name)"
            alert.informativeText = "This Mac has no network address right now. Connect it to Wi-Fi or Ethernet first."
            alert.addButton(withTitle: "OK")
            alert.runModal()
            return
        }
        let stack = NSStackView()
        stack.orientation = .vertical
        stack.alignment = .centerX
        stack.spacing = 10
        let qr = NSImageView()
        qr.imageScaling = .scaleNone
        stack.addArrangedSubview(qr)
        let hint = NSTextField(wrappingLabelWithString: "")
        hint.alignment = .center
        let list = NSTextField(wrappingLabelWithString: "")
        list.alignment = .center
        list.isSelectable = true
        list.font = .monospacedSystemFont(ofSize: 13, weight: .medium)
        for label in [hint, list] {
            label.widthAnchor.constraint(equalToConstant: 320).isActive = true
            stack.addArrangedSubview(label)
        }
        alert.accessoryView = stack
        let copy = alert.addButton(withTitle: "Copy Address")
        alert.addButton(withTitle: "Done")

        var shownHosts: [String] = []
        @MainActor func updateAddresses(_ hosts: [String]) {
            guard shownHosts != hosts else { return }
            shownHosts = hosts
            let online = !hosts.isEmpty
            alert.messageText = online ? "Scan with Mirror Wall Cast to share to \(slot.name)" : "Android address for \(slot.name)"
            let image = online ? QRCodeImage.make(for: ConnectLink.url(hosts: hosts, port: port, name: slot.name)) : nil
            qr.image = image
            if let image { qr.frame.size = image.size }
            qr.isHidden = image == nil
            var text = online ? "Or, if you can't scan it, type this under “Or connect by address”:"
                : "This Mac has no network address right now. Connect it to Wi-Fi or Ethernet first."
            if hosts.count > 1 { text += " (this Mac has more than one address; use the one on the phone's network)" }
            hint.stringValue = text
            list.stringValue = hosts.map { "\($0):\(port)" }.joined(separator: "\n")
            list.isHidden = !online
            copy.isEnabled = online
            stack.setFrameSize(stack.fittingSize)
            alert.layout()
        }
        updateAddresses(hosts)
        // A default-mode timer would wait until the alert closes.
        let timer = Timer(timeInterval: 2, repeats: true) { _ in
            MainActor.assumeIsolated { updateAddresses(ComputerAddress.ipv4()) }
        }
        RunLoop.main.add(timer, forMode: .modalPanel)
        defer { timer.invalidate() }
        if alert.runModal() == .alertFirstButtonReturn, let first = shownHosts.first {
            NSPasteboard.general.clearContents()
            NSPasteboard.general.setString("\(first):\(port)", forType: .string)
        }
    }

    /// Sets the PIN iPhones type the first time they use a slot's Direct Connection (1...9999).
    /// Slots using Direct Connection restart to apply it.
    func setDirectLinkPIN(_ pin: Int) {
        guard (1...9999).contains(pin), pin != directLinkPIN else { return }
        let affected = slots.filter { $0.directLinkPIN != nil }
        affected.forEach { $0.stop() }
        // Settings reads the value back immediately. Commit only the latest edit, after even
        // previously stopped receivers (e.g. an Android takeover) have finished writing.
        directLinkPIN = pin
        ReceiverProcess.stops.beforeRelaunch { [self] in
            guard directLinkPIN == pin else { return }
            do {
                try DirectConnectionPairing.shared.clearClients()
                defaults.set(pin, forKey: directLinkPINKey)
            } catch {
                NSLog("Couldn't clear the Direct Connection lists: %@", error.localizedDescription)
                directLinkPIN = defaults.integer(forKey: directLinkPINKey)
            }
            for slot in slots where slot.directLinkPIN != nil { slot.directLinkPIN = directLinkPIN }
        }
        if let uxplayURL { affected.forEach { $0.start(uxplay: uxplayURL) } }
    }

    /// Looks again at whether AirPlay Receiver is on, and restarts the slots whose Direct
    /// Connection that changes. Keeps looking every few seconds while a slot is waiting for it.
    func recheckAirPlayReceiver() {
        airPlayReceiverOn = Self.readAirPlayReceiverOn()
        for slot in slots where slot.directLinkPIN != directLinkPIN(for: slot) {
            slot.directLinkPIN = directLinkPIN(for: slot)
            restart(slot)
        }
        if directLinkWaitingForAirPlayReceiver {
            if airPlayReceiverTimer == nil {
                airPlayReceiverTimer = Timer.scheduledTimer(withTimeInterval: 3, repeats: true) { [weak self] _ in
                    MainActor.assumeIsolated { self?.recheckAirPlayReceiver() }
                }
            }
        } else {
            airPlayReceiverTimer?.invalidate()
            airPlayReceiverTimer = nil
        }
    }

    func restart(_ slot: Slot) {
        guard let uxplayURL else { return }
        slot.restart(uxplay: uxplayURL)
    }

    func rename(_ slot: Slot, to name: String) {
        let tidy = SlotConfig.tidyName(name)
        guard !tidy.isEmpty, tidy != slot.name else { return }
        slot.rename(to: tidy, uxplay: uxplayURL)
        streamDeck.scheduleStatePush()
        save()
        updateWindowTitles()
        objectWillChange.send()
    }

    func resetName(_ slot: Slot) {
        rename(slot, to: SlotConfig.defaultName(for: slot.id, computerName: Self.computerName))
    }

    // MARK: - Standby pictures and screenshots

    func setStandby(_ slot: Slot, _ standby: StandbyPicture?) {
        let old = slot.config.standby
        guard standby != old else { return }
        slot.setStandby(standby)
        StandbyPictures.discard(old)
        save()
        sendStandbyToOBS(slot)
    }

    func chooseStandbyImage(for slot: Slot) {
        guard let picture = StandbyPictures.choose(label: "slot-\(slot.id)") else { return }
        setStandby(slot, picture)
    }

    /// What `slot` shows while no phone is mirroring: its own choice, or the one for all slots.
    func standby(for slot: Slot) -> StandbyPicture {
        slot.config.standby ?? defaultStandby
    }

    func setDefaultStandby(_ standby: StandbyPicture) {
        let old = defaultStandby
        guard standby != old else { return }
        defaultStandby = standby
        if let data = try? JSONEncoder().encode(standby) { defaults.set(data, forKey: defaultStandbyKey) }
        StandbyPictures.discard(old)
        slots.forEach(sendStandbyToOBS)
    }

    func chooseDefaultStandbyImage() {
        guard let picture = StandbyPictures.choose(label: "all-slots") else { return }
        setDefaultStandby(picture)
    }

    func screenshotAll() {
        slots.forEach { $0.takeScreenshot() }
    }

    // MARK: - Own windows

    func setPopOutSize(_ size: PopOutSize) {
        guard size != popOutSize else { return }
        popOutSize = size
        defaults.set(size.rawValue, forKey: popOutSizeKey)
        popOutWindows.values.forEach { $0.size = size }
    }

    func setPopOutSizeLocked(_ locked: Bool) {
        guard locked != popOutSizeLocked else { return }
        popOutSizeLocked = locked
        defaults.set(locked, forKey: popOutSizeLockedKey)
        popOutWindows.values.forEach { $0.locked = locked }
    }

    func openOwnWindow(_ slot: Slot) {
        if let existing = popOutWindows[slot.id] {
            existing.show()
            return
        }
        let window = PopOutWindow(slot: slot, store: self, title: windowTitles[slot.id] ?? "MacMirror-\(slot.name)", size: popOutSize, locked: popOutSizeLocked)
        let id = slot.id
        window.onClose = { [weak self] in self?.ownWindowClosed(id) }
        popOutWindows[id] = window
        poppedOutIDs.insert(id)
        window.show()
        savePoppedOut()
    }

    // MARK: - Stage

    var isStageOpen: Bool { stageWindow != nil }

    func setStageStandby(_ on: Bool) {
        if on, !stage.isOnStandby { stageWindow?.dismissPopupMenus() }
        stage.setStandby(on)
        if on, !isStageOpen { showStage() }
    }

    func setPresenterView(_ on: Bool) {
        stage.setControlsPoppedOut(on)
        if on, !isStageOpen { showStage() }
    }

    func showStage() {
        if stageWindow == nil {
            let window = StageWindow(store: self)
            window.onClose = { [weak self] in
                self?.stageWindow = nil
                // Cameras and window captures only run while the Stage is open.
                self?.stage.suspend()
                self?.streamDeck.pushState()
            }
            stageWindow = window
        }
        stageWindow?.show()
        stage.resume()
        streamDeck.pushState()
    }

    func setShowsOnStage(_ slot: Slot, on: Bool) {
        setShowsOnStage([(slot, on)], syncStage: true)
    }

    /// Applies a scene's slot switches before saving them or letting the Stage sync.
    func setShowsOnStage(_ changes: [(Slot, Bool)], syncStage: Bool) {
        guard !changes.isEmpty else { return }
        for (slot, on) in changes { slot.setShowsOnStage(on) }
        save()
        if syncStage { stage.syncPhones() }
    }

    func closeOwnWindow(_ slot: Slot) {
        popOutWindows[slot.id]?.close()
    }

    /// Reopens the windows that were open when the app last quit, if that's turned on.
    func restoreOwnWindows() {
        guard reopensOwnWindows else { return }
        let ids = Set(defaults.array(forKey: poppedOutKey) as? [Int] ?? [])
        slots.filter { ids.contains($0.id) }.forEach(openOwnWindow)
    }

    func prepareForTermination() {
        terminating = true
    }

    private var windowTitles: [Int: String] {
        SlotConfig.windowTitles(for: slots.map(\.config))
    }

    /// Keeps the slots' own windows and OBS feeds named after their phones. A feed goes by the
    /// same name as the window, so an OBS scene can switch between the two without renaming.
    private func updateWindowTitles() {
        let titles = windowTitles
        for (id, window) in popOutWindows {
            if let title = titles[id], window.window.title != title { window.window.title = title }
        }
        for slot in slots where wantsOBSFeed(slot) {
            if let title = titles[slot.id], slot.obsFeedName != title { slot.setOBSFeed(true, name: title) }
        }
    }

    /// Whether a slot should send to OBS: its own choice, or the setting for all slots.
    private func wantsOBSFeed(_ slot: Slot) -> Bool {
        slot.config.obsFeed ?? obsFeedForAllSlots
    }

    /// Turns a slot's OBS feed (Syphon) on or off. Remembered per slot.
    func setOBSFeed(_ slot: Slot, on: Bool) {
        let started = slot.setOBSFeed(on, name: windowTitles[slot.id] ?? "MacMirror-\(slot.name)")
        slot.rememberOBSFeed(started ? (on == obsFeedForAllSlots ? nil : on) : nil)
        save()
        sendStandbyToOBS(slot)
    }

    /// Turns every slot's OBS feed on or off, including slots added later. A slot's own menu can
    /// still change it afterwards.
    func setOBSFeedForAllSlots(_ on: Bool) {
        guard on != obsFeedForAllSlots else { return }
        obsFeedForAllSlots = on
        defaults.set(on, forKey: obsFeedForAllSlotsKey)
        for slot in slots {
            slot.rememberOBSFeed(nil)
            slot.setOBSFeed(on, name: windowTitles[slot.id] ?? "MacMirror-\(slot.name)")
            sendStandbyToOBS(slot)
        }
        save()
    }

    func setReopensOwnWindows(_ on: Bool) {
        reopensOwnWindows = on
        defaults.set(on, forKey: reopensOwnWindowsKey)
    }

    // MARK: - Phone bezels

    /// Turns a slot's phone frame on or off. Remembered per slot, unless it matches the setting
    /// for all slots.
    func setBezel(_ slot: Slot, on: Bool) {
        slot.rememberBezel(on == bezelsForAllSlots ? nil : on)
        slot.showsBezel = on
        save()
    }

    /// Turns every slot's phone frame on or off, including slots added later. A slot's own menu
    /// can still change it afterwards.
    func setBezelsForAllSlots(_ on: Bool) {
        guard on != bezelsForAllSlots else { return }
        bezelsForAllSlots = on
        defaults.set(on, forKey: bezelsForAllSlotsKey)
        for slot in slots {
            slot.rememberBezel(nil)
            slot.showsBezel = on
        }
        save()
    }

    /// Puts the phone frame around a slot's OBS feed, or takes it off. Remembered per slot.
    func setFramesOBSFeed(_ slot: Slot, on: Bool) {
        slot.setFramesOBSFeed(on)
        save()
        sendStandbyToOBS(slot)
    }

    // MARK: - Keeping the Mac awake

    func setKeepsMacAwake(_ on: Bool) {
        guard on != keepsMacAwake else { return }
        keepsMacAwake = on
        defaults.set(on, forKey: keepsMacAwakeKey)
        updateKeepAwake()
    }

    /// True while a phone is connecting, mirroring or has its screen off, or a slot is recording.
    var isAnySlotInUse: Bool {
        slots.contains { slot in
            slot.recordingSince != nil || slot.state == .connecting || slot.state == .live || slot.state == .paused
        }
    }

    /// Stops the Mac (and its screen) going to sleep on its own while a slot is in use, and lets
    /// it again once none is. Closing the lid or choosing Sleep still works.
    private func updateKeepAwake() {
        let inUse = isAnySlotInUse
        if inUse != anySlotInUse { anySlotInUse = inUse }
        let wanted = keepsMacAwake && inUse
        if wanted, awakeActivity == nil {
            awakeActivity = ProcessInfo.processInfo.beginActivity(
                options: [.idleSystemSleepDisabled, .idleDisplaySleepDisabled],
                reason: "A phone is mirroring to Mirror Wall"
            )
        } else if !wanted, let activity = awakeActivity {
            ProcessInfo.processInfo.endActivity(activity)
            awakeActivity = nil
        }
    }

    /// While no phone is mirroring, sends the slot's standby picture down its OBS feed, drawn as
    /// its own window draws it and at the size of the phone's last picture (an iPhone-shaped
    /// 1179×2556 before any phone has connected). Live pictures replace it when a phone returns.
    func sendStandbyToOBS(_ slot: Slot) {
        guard slot.sendsToOBS, !slot.showsPicture else { return }
        let size = slot.lastPictureSize ?? CGSize(width: 1179, height: 2556)
        // Drawn at a third of the size and scaled up 3×, so the waiting message is about as big
        // relative to the picture as in the slot's own window.
        let scale: CGFloat = 3
        let content = ZStack {
            Color.black
            StandbyContent(standby: standby(for: slot), slot: slot)
        }
        .frame(width: size.width / scale, height: size.height / scale)
        let renderer = ImageRenderer(content: content)
        renderer.scale = scale
        guard let image = renderer.cgImage, let buffer = makePixelBuffer(from: image) else { return }
        slot.sendToOBS(buffer)
    }

    private func ownWindowClosed(_ id: Int) {
        popOutWindows[id] = nil
        poppedOutIDs.remove(id)
        if !terminating { savePoppedOut() }
    }

    private func savePoppedOut() {
        defaults.set(poppedOutIDs.sorted(), forKey: poppedOutKey)
    }

    private func save() {
        if let data = try? JSONEncoder().encode(slots.map(\.config)) {
            defaults.set(data, forKey: slotsKey)
        }
    }
}
