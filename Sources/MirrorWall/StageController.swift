import AppKit
import AVFoundation
import Combine
import MirrorCore
import ScreenCaptureKit
import SwiftUI
import UniformTypeIdentifiers

/// What's on the Stage and where: phones, Mac windows and cameras, placed by one of the automatic
/// layouts or freely by dragging, and the layouts saved under names. The Stage window draws what
/// this says (StageWindow.swift); the sources behind the pictures are in StageSources.swift.
///
/// A phone is on the Stage when its slot says so (`Slot.showsOnStage`: the slot's menu, the
/// Stage's chips, View › Phones on Stage), and this keeps one item per such phone, so those
/// switches work in a free arrangement too.
@MainActor
final class StageController: ObservableObject {
    /// What's on the Stage now.
    @Published private(set) var arrangement: StageArrangement
    @Published private(set) var savedLayouts: [SavedStageLayout]
    /// The scene the Stage is showing (every change is kept in it), if any.
    @Published private(set) var currentLayoutID: UUID?
    /// Layout editing: pictures can be dragged and resized.
    @Published var isEditing = false
    @Published var selectedID: UUID?
    /// Counts cameras being plugged in and out, so menus that list them are drawn again.
    @Published private(set) var deviceRevision = 0
    @Published private var cameraNames = CameraNames()
    /// The control bar is in a floating window of its own instead of on the Stage, so people
    /// watching the Stage don't see it.
    @Published private(set) var controlsPoppedOut: Bool
    @Published private(set) var isOnStandby: Bool
    @Published private(set) var standbyPicture: String?
    /// The Stage's background, for scenes that don't have their own. Nil for plain black.
    @Published private(set) var defaultBackground: StageBackground?

    /// The Stage's size in points, as its window last drew it, for placing new items.
    var areaSize = CGSize(width: 1600, height: 900)

    private weak var store: SlotStore?
    private var windowSources: [String: StageWindowSource] = [:]
    /// What each window on the Stage was (app and title), by its key, so it can be found again after
    /// a launch. Kept as long as a scene or the Stage has an item with that key.
    private var windowMemory: [String: RememberedWindow] = [:]
    private var searchTimer: Timer?
    private var isSearching = false
    private var presenterLookup: Task<Void, Never>?
    @Published private var presenterWindows: StagePresenterWindows.Snapshot?
    private var memorySavePending = false
    private var cameraSources: [String: StageCameraSource] = [:]
    private var slotsWatcher: AnyCancellable?
    private var slotWatchers: [AnyCancellable] = []
    private var sourceWatchers: [String: AnyCancellable] = [:]
    private var restoredPhones = false
    /// Phones taken off the Stage by their slot's switch, with where they were, so one that comes
    /// back goes back to the same place (and the same place in line) instead of the end.
    private var parkedPhones: [String: (index: Int, item: StageItem)] = [:]
    /// Whether the Stage window is open, which is when cameras and window captures run.
    private var isVisible = false

    private let defaults = UserDefaults.standard
    private static let arrangementKey = "stageArrangement"
    private static let savedLayoutsKey = "stageSavedLayouts"
    private static let currentLayoutKey = "stageCurrentLayout"
    private static let controlsPoppedOutKey = "stageControlsPoppedOut"
    private static let standbyKey = "stageOnStandby"
    private static let standbyPictureKey = "stageStandbyPicture"
    private static let backgroundKey = "stageBackground"
    private static let windowMemoryKey = "stageWindowMemory"
    private static let cameraNamesKey = "stageCameraNames"
    private var backgroundImages: [String: NSImage] = [:]
    /// Where Mirror Wall before layouts kept the automatic layout.
    private static let legacyLayoutKey = "stageLayout"

    init() {
        let defaults = UserDefaults.standard
        if let data = defaults.data(forKey: Self.arrangementKey), let loaded = try? JSONDecoder().decode(StageArrangement.self, from: data) {
            arrangement = loaded
        } else {
            arrangement = StageArrangement(automatic: defaults.string(forKey: Self.legacyLayoutKey).flatMap(StageLayout.init(rawValue:)) ?? .sideBySide)
        }
        savedLayouts = defaults.data(forKey: Self.savedLayoutsKey).flatMap { try? JSONDecoder().decode([SavedStageLayout].self, from: $0) } ?? []
        currentLayoutID = defaults.string(forKey: Self.currentLayoutKey).flatMap(UUID.init(uuidString:))
        controlsPoppedOut = defaults.bool(forKey: Self.controlsPoppedOutKey)
        isOnStandby = defaults.bool(forKey: Self.standbyKey)
        standbyPicture = defaults.string(forKey: Self.standbyPictureKey)
        defaultBackground = defaults.data(forKey: Self.backgroundKey).flatMap { try? JSONDecoder().decode(StageBackground.self, from: $0) }
        windowMemory = defaults.data(forKey: Self.windowMemoryKey).flatMap { try? JSONDecoder().decode([String: RememberedWindow].self, from: $0) } ?? [:]
        let loadedNames = defaults.data(forKey: Self.cameraNamesKey).flatMap { try? JSONDecoder().decode(CameraNames.self, from: $0) } ?? CameraNames()
        var migratedNames = loadedNames
        var migratedArrangement = arrangement
        var migratedLayouts = savedLayouts
        migratedNames.migrate(arrangement: &migratedArrangement, scenes: &migratedLayouts)
        cameraNames = migratedNames
        if migratedNames != loadedNames || migratedArrangement != arrangement || migratedLayouts != savedLayouts {
            arrangement = migratedArrangement
            savedLayouts = migratedLayouts
            persistCameraNames()
        }
        // Back from System Settings, where Screen Recording access may have been given.
        NotificationCenter.default.addObserver(forName: NSApplication.didBecomeActiveNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.becameActive() }
        }
        for name in [AVCaptureDevice.wasConnectedNotification, AVCaptureDevice.wasDisconnectedNotification] {
            NotificationCenter.default.addObserver(forName: name, object: nil, queue: .main) { [weak self] _ in
                MainActor.assumeIsolated { self?.camerasChanged() }
            }
        }
    }

    /// Starts following the slots, which decide which phones are on the Stage.
    func attach(_ store: SlotStore) {
        self.store = store
        followCameraNames()
        // Deferred to the next turn of the main queue, because @Published sends before the
        // property changes.
        slotsWatcher = store.$slots
            .receive(on: DispatchQueue.main)
            .sink { [weak self] slots in
                MainActor.assumeIsolated { self?.slotsChanged(slots) }
            }
    }

    // MARK: - Phones

    private func slotsChanged(_ slots: [Slot]) {
        slotWatchers = slots.map { slot in
            slot.objectWillChange
                .receive(on: DispatchQueue.main)
                .sink { [weak self] _ in
                    MainActor.assumeIsolated { self?.slotChanged() }
                }
        }
        if !restoredPhones {
            restoredPhones = true
            restorePhones()
        }
        syncPhones()
        objectWillChange.send()
    }

    private func slotChanged() {
        syncPhones()
        objectWillChange.send()
    }

    /// At launch, the phones that were on the Stage come back onto it, each where it was: always
    /// for a free arrangement or a scene, which say where each phone goes. (An automatic layout
    /// without scenes follows Settings › Wall › Stage › Phones on the Stage, as before layouts.)
    private func restorePhones() {
        guard arrangement.isFree || currentLayoutID != nil else { return }
        setScenePhones(turnOffOthers: false)
    }

    /// Changes the slots together so syncing can't park phones from a scene that's only half applied.
    private func setScenePhones(turnOffOthers: Bool) {
        guard let store else { return }
        let wanted = Set(arrangement.items.filter { $0.kind == .phone }.map(\.key))
        let changes: [(Slot, Bool)] = store.slots.compactMap { slot in
            let on = wanted.contains(String(slot.id))
            guard on != slot.showsOnStage, on || turnOffOthers else { return nil }
            return (slot, on)
        }
        store.setShowsOnStage(changes, syncStage: false)
    }

    /// Makes the phone items match the slots that are on the Stage: one each, in the order they
    /// were put on, and none for a slot that's off the Stage or gone.
    func syncPhones(persistChanges: Bool = true) {
        guard let store else { return }
        var items = arrangement.items
        var changed = false
        for index in items.indices.reversed() {
            let item = items[index]
            guard item.kind == .phone, !(store.slots.first { String($0.id) == item.key }?.showsOnStage ?? false) else { continue }
            parkedPhones[item.key] = (index, item)
            items.remove(at: index)
            changed = true
        }
        for slot in store.slots where slot.showsOnStage {
            let key = String(slot.id)
            if let index = items.firstIndex(where: { $0.kind == .phone && $0.key == key }) {
                if items[index].label != slot.name {
                    items[index].label = slot.name
                    items[index].name = nil
                    changed = true
                }
            } else if let parked = parkedPhones.removeValue(forKey: key) {
                // Back where it was.
                var item = parked.item
                if item.label != slot.name {
                    item.label = slot.name
                    item.name = nil
                }
                if arrangement.isFree, item.frame == nil { item.frame = stageDefaultFrame(index: items.count) }
                items.insert(item, at: min(parked.index, items.count))
                changed = true
            } else {
                items.append(StageItem(kind: .phone, key: key, label: slot.name, frame: arrangement.isFree ? stageDefaultFrame(index: items.count) : nil))
                changed = true
            }
        }
        guard changed else { return }
        arrangement.items = items
        if let selectedID, !items.contains(where: { $0.id == selectedID }) { self.selectedID = nil }
        if persistChanges { persist() }
    }

    func slot(for item: StageItem) -> Slot? {
        store?.slots.first { String($0.id) == item.key }
    }

    // MARK: - What each item shows

    func windowSource(for item: StageItem) -> StageWindowSource? {
        windowSources[item.key]
    }

    func cameraSource(for item: StageItem) -> StageCameraSource? {
        cameraSources[item.key]
    }

    /// Whether there's a picture to draw for this item now.
    func hasPicture(_ item: StageItem) -> Bool {
        switch item.kind {
        case .phone:
            return slot(for: item)?.showsPicture ?? false
        case .window:
            guard let source = windowSources[item.key], source.pixelSize.width > 0 else { return false }
            if case .stopped = source.status { return false }
            return true
        case .camera:
            guard let source = cameraSources[item.key] else { return false }
            return source.status == .live && source.pixelSize.width > 0
        }
    }

    /// The shape of the item's picture (width over height) as the Stage draws it, a phone's with
    /// its frame if it has one; nil while there's no picture.
    func aspect(of item: StageItem) -> Double? {
        guard hasPicture(item) else { return nil }
        switch item.kind {
        case .phone:
            guard let phone = slot(for: item) else { return nil }
            let size = phoneSize(phone)
            return size.width / size.height
        case .window:
            guard let size = windowSources[item.key]?.pixelSize, size.height > 0 else { return nil }
            return item.turnedAspect(Double(size.width / size.height))
        case .camera:
            guard let size = cameraSources[item.key]?.pixelSize, size.height > 0 else { return nil }
            return item.turnedAspect(Double(size.width / size.height))
        }
    }

    /// A phone's size in the units of `stageFrames`: its true size relative to other phones.
    private func phoneSize(_ slot: Slot) -> (width: Double, height: Double) {
        let picture = slot.videoSize.flatMap { $0.width > 0 && $0.height > 0 ? $0 : nil } ?? CGSize(width: 9, height: 19.5)
        return stagePhoneSize(modelCode: slot.config.lastPhoneModel, pictureWidth: picture.width, pictureHeight: picture.height, bezel: slot.showsBezel)
    }

    // MARK: - Placing items

    /// One item as the Stage draws it.
    struct PlacedItem: Identifiable {
        let item: StageItem
        /// The picture's place on the Stage, in points, y pointing down.
        let rect: StageRect
        let hasPicture: Bool

        var id: UUID { item.id }
    }

    /// The items to draw on a Stage of this size, back to front. A phone that isn't mirroring
    /// isn't drawn, even while editing (its outline there was confusing); it keeps its place for
    /// when it connects.
    func placedItems(area: CGSize) -> [PlacedItem] {
        guard area.width > 0, area.height > 0 else { return [] }
        var shown: [(item: StageItem, picture: Bool, aspect: Double?)] = []
        for item in arrangement.items {
            let picture = hasPicture(item)
            if item.isHidden { continue }
            if item.kind == .phone, !picture { continue }
            shown.append((item, picture, aspect(of: item)))
        }

        if let layout = arrangement.automatic {
            let sizes: [(width: Double, height: Double)] = shown.map { entry in
                if entry.item.kind == .phone, entry.picture, let phone = slot(for: entry.item) { return phoneSize(phone) }
                return stageSourceSize(aspect: entry.aspect ?? 16.0 / 9.0)
            }
            let frames = stageFrames(sizes: sizes, layout: layout, areaWidth: area.width, areaHeight: area.height)
            return zip(shown, frames).map { PlacedItem(item: $0.item, rect: $1, hasPicture: $0.picture) }
        }

        var placed: [PlacedItem] = []
        for (index, entry) in shown.enumerated() {
            let box = (entry.item.frame ?? stageDefaultFrame(index: index)).scaled(x: area.width, y: area.height)
            let rect = entry.aspect.map { stageFit(aspect: $0, in: box) } ?? box
            placed.append(PlacedItem(item: entry.item, rect: rect, hasPicture: entry.picture))
        }
        return placed
    }

    // MARK: - Choosing the arrangement

    func setAutomatic(_ layout: StageLayout) {
        guard !isLocked, arrangement.automatic != layout else { return }
        arrangement.automatic = layout
        persist()
    }

    /// Free placement: each picture stays where it is now, and can be dragged anywhere.
    func makeFree() {
        beginFreeArrangement(area: areaSize)
    }

    /// Switches to a free arrangement, keeping every picture where it is now.
    func beginFreeArrangement(area: CGSize) {
        guard !isLocked, arrangement.automatic != nil, area.width > 0, area.height > 0 else { return }
        var items = arrangement.items
        for entry in placedItems(area: area) {
            if let index = items.firstIndex(where: { $0.id == entry.item.id }) {
                items[index].frame = entry.rect.scaled(x: 1 / area.width, y: 1 / area.height)
            }
        }
        // What isn't on the Stage now (a phone that isn't mirroring) gets a box of its own.
        for index in items.indices where items[index].frame == nil {
            items[index].frame = stageDefaultFrame(index: index)
        }
        arrangement.items = items
        arrangement.automatic = nil
        persist()
    }

    /// Edit and Done, the Stage's one way to arrange it. Done also locks the scene showing, which
    /// keeps its arrangement as it is now; Edit on a locked scene unlocks it, and starts editing.
    func toggleEditing() {
        guard !isOnStandby else { return }
        if isEditing {
            if let current = currentLayout, !current.isLocked {
                setLocked(true)
                return
            }
            isEditing = false
            selectedID = nil
        } else if isLocked {
            setLocked(false)
        } else {
            isEditing = true
        }
    }

    /// Whether the scene showing is locked, so its arrangement can't be changed.
    var isLocked: Bool { currentLayout?.isLocked ?? false }

    /// Locks the current scene, keeping its arrangement as it is now, or unlocks it to change it
    /// again (which starts editing).
    func setLocked(_ locked: Bool) {
        guard let index = savedLayouts.firstIndex(where: { $0.id == currentLayoutID }) else { return }
        if locked {
            savedLayouts[index].arrangement = arrangement
            savedLayouts[index].locked = true
            isEditing = false
            selectedID = nil
        } else {
            savedLayouts[index].locked = nil
            isEditing = true
        }
        persistSavedLayouts()
        persist()
    }

    /// Whether what's on the Stage now differs from the locked scene it's showing (a picture
    /// hidden for now, say), so choosing the scene again puts it back.
    var differsFromLockedScene: Bool {
        guard let current = currentLayout, current.isLocked else { return false }
        return !current.arrangement.matchesIgnoringCameraNames(arrangement)
    }

    func select(_ id: UUID?) {
        if selectedID != id { selectedID = id }
    }

    /// Puts a picture, as it's drawn, at this place on a Stage of this size. Call `commitChange`
    /// when the dragging is over.
    func setPicture(_ id: UUID, rect: StageRect, area: CGSize) {
        guard !isLocked, area.width > 0, area.height > 0, let index = arrangement.items.firstIndex(where: { $0.id == id }) else { return }
        arrangement.items[index].frame = rect.scaled(x: 1 / area.width, y: 1 / area.height)
    }

    func commitChange() {
        persist()
    }

    /// Moves an item one place earlier (-1) or later (+1) among those on view: left or right in
    /// an automatic layout, behind or in front in a free one.
    func moveItem(_ id: UUID, by step: Int) {
        guard !isLocked, step != 0, var index = arrangement.items.firstIndex(where: { $0.id == id }) else { return }
        var target = index + step
        while arrangement.items.indices.contains(target), !isOnView(arrangement.items[target]) { target += step }
        guard arrangement.items.indices.contains(target) else { return }
        var items = arrangement.items
        let moving = items.remove(at: index)
        index = target
        items.insert(moving, at: index)
        arrangement.items = items
        persist()
    }

    func canMoveItem(_ id: UUID, by step: Int) -> Bool {
        guard !isLocked, let index = arrangement.items.firstIndex(where: { $0.id == id }) else { return false }
        var target = index + step
        while arrangement.items.indices.contains(target), !isOnView(arrangement.items[target]) { target += step }
        return arrangement.items.indices.contains(target)
    }

    /// Phones that aren't mirroring have nothing to draw, so moving past them changes nothing.
    private func isOnView(_ item: StageItem) -> Bool {
        item.kind != .phone || hasPicture(item)
    }

    // MARK: - Adding and removing

    private func newFrame() -> StageRect? {
        arrangement.isFree ? stageDefaultFrame(index: arrangement.items.count) : nil
    }

    /// Puts a phone's slot on the Stage, where it waits for the phone.
    func addPhone(_ slot: Slot) {
        store?.setShowsOnStage(slot, on: true)
        syncPhones()
    }

    /// Opens Mirror Wall's window list (or macOS's picker); the chosen window goes on the Stage.
    func addWindow() {
        guard !isLocked else { return }
        pickWindow(replacing: nil)
    }

    /// Picks the window again for an item: one that wasn't found at launch, was closed, or is the
    /// wrong one.
    func chooseWindow(for item: StageItem) {
        pickWindow(replacing: item.id)
    }

    private func pickWindow(replacing: UUID?) {
        let sceneID = currentLayoutID
        WindowFeedStore.shared.pickWindowForStage { [weak self] picked in
            self?.windowPicked(picked, replacing: replacing, in: sceneID)
        }
    }

    private func windowPicked(_ picked: PickedMacWindow, replacing: UUID?, in sceneID: UUID?, open: [WindowCandidate]? = nil) {
        // A replacement belongs to the scene it was asked for in (copies share item IDs); a new window
        // goes on whatever the Stage shows by now.
        guard replacing != nil ? sceneID == currentLayoutID : !isLocked else { return }
        let index = replacing.flatMap { id in arrangement.items.firstIndex { $0.id == id && $0.kind == .window } }
        guard replacing == nil || index != nil else { return }
        let here = Set(arrangement.items.filter { $0.kind == .window && $0.id != replacing }.map(\.key))
        let elsewhere = Set(savedLayouts.filter { $0.id != currentLayoutID || $0.isLocked }
            .flatMap(\.arrangement.items).filter { $0.kind == .window }.map(\.key))
        let remembered = picked.remembered
        let filling = index.map { arrangement.items[$0].key.hasPrefix(ScenePreset.unassignedSourcePrefix) } ?? false
        let (key, needsCatalog) = windowKey(for: picked, here: here, elsewhere: elsewhere, open: open, reuseCapture: filling)
        if needsCatalog, !elsewhere.contains(key), MacWindowCatalog.hasAccess {
            // The arrangement and its sources may change while macOS lists windows. Choose again
            // against the current state before installing the pick.
            Task { [weak self] in
                let open = await MacWindowCatalog.windows().map(\.candidate)
                self?.windowPicked(picked, replacing: replacing, in: sceneID, open: open)
            }
            return
        }
        // Remembered first: saving what's on the Stage forgets what no item names.
        if let remembered {
            windowMemory[key] = remembered
        } else if !elsewhere.contains(key) {
            windowMemory[key] = nil
        }
        var items = arrangement.items
        let id: UUID
        if let index {
            id = items[index].id
            if let updated = fillUnassignedSource(items[index], key: key, label: key) {
                items = updated
            } else {
                items[index].key = key
                items[index].label = key
            }
        } else {
            let item = StageItem(kind: .window, key: key, label: key, frame: newFrame())
            id = item.id
            items.append(item)
        }
        if !filling || !hasWindowCapture(key, for: picked) {
            let source = StageWindowSource(filter: picked.filter, key: key, appName: picked.appName, windowID: picked.windowID, title: picked.title)
            attach(source: source, key: key)
        }
        arrangement.items = items
        selectedID = id
        persist()
        reconcileSources()
    }

    private func hasWindowCapture(_ key: String, for picked: PickedMacWindow) -> Bool {
        guard let id = picked.windowID, let source = windowSources[key] else { return false }
        return source.windowID == id && source.windowExists
    }

    private func windowKey(for picked: PickedMacWindow, here: Set<String>, elsewhere: Set<String>,
                           open: [WindowCandidate]?, reuseCapture: Bool) -> (key: String, needsCatalog: Bool) {
        if reuseCapture, let key = windowSources.keys.first(where: { !here.contains($0) && hasWindowCapture($0, for: picked) }) {
            return (key, false)
        }
        let candidate = picked.windowID.flatMap { id in
            picked.remembered.map { WindowCandidate(id: String(id), program: $0.program, title: picked.title ?? "") }
        }
        var needsCatalog = false
        let key = WindowFeedName.choose(WindowFeedName.make(app: picked.appName, title: picked.title), here: here, elsewhere: elsewhere) { key in
            if let source = windowSources[key], source.windowExists {
                return source.windowID != nil && source.windowID == picked.windowID
            }
            guard let candidate, let memory = windowMemory[key], WindowMatcher.isStrongMatch(memory, candidate) else { return false }
            guard let open else {
                needsCatalog = true
                return false
            }
            return WindowMatcher.isOnlyStrongMatch(memory, picked: candidate, in: open)
        }
        return (key, needsCatalog)
    }

    /// Takes a window's capture into use for an item, replacing any it had.
    private func attach(source: StageWindowSource, key: String) {
        windowSources[key]?.stop()
        windowSources[key] = source
        watch(source: source, as: "window " + key)
        source.onTitleChange = { [weak self] title in
            self?.rememberTitle(title, for: key)
        }
        source.onWindowGone = { [weak self, weak source] in
            self?.windowGone(key, source: source)
        }
    }

    /// The window's title changed: remembered, saved a few seconds later.
    private func rememberTitle(_ title: String, for key: String) {
        guard let memory = windowMemory[key] else { return }
        windowMemory[key] = memory.withTitle(title)
        guard !memorySavePending else { return }
        memorySavePending = true
        DispatchQueue.main.asyncAfter(deadline: .now() + 5) { [weak self] in
            MainActor.assumeIsolated { self?.saveWindowMemory() }
        }
    }

    private func saveWindowMemory() {
        memorySavePending = false
        if let data = try? JSONEncoder().encode(windowMemory) { defaults.set(data, forKey: Self.windowMemoryKey) }
    }

    /// A window on the Stage went away (closed, or its app quit). If it's remembered, it's looked for
    /// again, and comes back when it opens.
    private func windowGone(_ key: String, source: StageWindowSource?) {
        guard let source, windowSources[key] === source, windowMemory[key] != nil else { return }
        dropWindowSource(key)
        reconcileSources()
        objectWillChange.send()
    }

    private func dropWindowSource(_ key: String) {
        sourceWatchers["window " + key] = nil
        windowSources.removeValue(forKey: key)?.stop()
    }

    /// What a window on the Stage was, when it's remembered, for saying what's being looked for.
    func remembered(for item: StageItem) -> RememberedWindow? {
        windowMemory[item.key]
    }

    /// Asks macOS for Screen Recording access, which finding a window again needs.
    func requestWindowAccess() {
        MacWindowCatalog.allowAccess()
    }

    private func becameActive() {
        objectWillChange.send()
        ensureSearch()
    }

    /// Puts a camera on the Stage.
    func addCamera(_ device: AVCaptureDevice) {
        let item = StageItem(kind: .camera, key: device.uniqueID, label: device.localizedName, frame: newFrame(),
                             name: cameraNames.name(for: device.uniqueID))
        arrangement.items.append(item)
        selectedID = item.id
        reconcileSources()
        persist()
    }

    func chooseCamera(_ device: AVCaptureDevice, for item: StageItem) {
        guard let index = arrangement.items.firstIndex(where: { $0.id == item.id }) else { return }
        let name = cameraName(for: device.uniqueID)
        if let updated = fillUnassignedSource(arrangement.items[index], key: device.uniqueID, label: device.localizedName, cameraName: name) {
            arrangement.items = updated
        } else {
            arrangement.items[index].key = device.uniqueID
            arrangement.items[index].label = device.localizedName
            arrangement.items[index].name = name
        }
        reconcileSources()
        persist()
    }

    private func fillUnassignedSource(_ item: StageItem, key: String, label: String, cameraName: String? = nil) -> [StageItem]? {
        guard let updated = ScenePreset.fillUnassignedSource(kind: item.kind, oldKey: item.key, key: key, label: label,
                                                             cameraName: cameraName, arrangement: arrangement,
                                                             scenes: savedLayouts) else { return nil }
        if updated.scenes != savedLayouts {
            savedLayouts = updated.scenes
            persistSavedLayouts()
        }
        return updated.arrangement.items
    }

    func cameraName(for id: String) -> String? {
        cameraNames.name(for: id)
    }

    func cameraDisplayName(_ device: AVCaptureDevice) -> String {
        cameraName(for: device.uniqueID) ?? device.localizedName
    }

    func promptRenameCamera(_ device: AVCaptureDevice) {
        guard let name = askCameraName(initial: cameraDisplayName(device)), device.isConnected else { return }
        renameCamera(device.uniqueID, to: name)
    }

    private func askCameraName(initial: String) -> String? {
        StagePrompt.ask(title: "Rename this camera", message: "This name stays with the camera in every scene.",
                        initial: initial, button: "Rename", allowBlank: true)
    }

    private func renameCamera(_ key: String, to name: String?, followsItem: Bool = false) {
        let unassigned = key.hasPrefix(ScenePreset.unassignedSourcePrefix)
        let connected = unassigned ? [] : StageCameraSource.connectedIdentities()
        let moves = unassigned ? [:] : followCameraNames(connected: connected)
        let key = followsItem ? moves[key] ?? key : key
        let savedName = cameraNames.rename(key, to: name, connected: connected)
        arrangement.nameCamera(key, to: savedName)
        for index in savedLayouts.indices {
            savedLayouts[index].arrangement.nameCamera(key, to: savedName)
        }
        persistCameraNames()
    }

    /// Shows or hides a picture, keeping its place in the scene (the control bar's chips).
    func setHidden(_ item: StageItem, _ hidden: Bool) {
        guard let index = arrangement.items.firstIndex(where: { $0.id == item.id }) else { return }
        arrangement.items[index].hidden = hidden ? true : nil
        if hidden, selectedID == item.id { selectedID = nil }
        reconcileSources()
        persist()
    }

    /// A phone's chip: shows or hides its picture, putting the phone on the Stage first if it
    /// isn't.
    func togglePhone(_ slot: Slot) {
        if let item = arrangement.items.first(where: { $0.kind == .phone && $0.key == String(slot.id) }) {
            setHidden(item, !item.isHidden)
        } else {
            addPhone(slot)
        }
    }

    /// Whether a phone's picture is on the Stage now (on, and not hidden).
    func phoneIsShown(_ slot: Slot) -> Bool {
        arrangement.items.contains { $0.kind == .phone && $0.key == String(slot.id) && !$0.isHidden }
    }

    /// Turns a window's or camera's picture a quarter turn: 1 clockwise, -1 counterclockwise.
    func rotate(_ item: StageItem, by step: Int) {
        guard !isLocked, let index = arrangement.items.firstIndex(where: { $0.id == item.id }) else { return }
        let turns = ((arrangement.items[index].quarterTurns + step) % 4 + 4) % 4
        arrangement.items[index].turns = turns == 0 ? nil : turns
        persist()
    }

    /// Gives a window or camera on the Stage a name of its own, or (nil) takes it back to its own.
    func rename(_ item: StageItem, to name: String?) {
        guard let index = arrangement.items.firstIndex(where: { $0.id == item.id }) else { return }
        if item.kind == .camera {
            renameCamera(arrangement.items[index].key, to: name, followsItem: true)
            return
        }
        let given = name?.trimmingCharacters(in: .whitespacesAndNewlines)
        arrangement.items[index].name = (given?.isEmpty ?? true) ? nil : given
        persist()
    }

    func promptRename(_ item: StageItem) {
        let name = item.kind == .camera
            ? askCameraName(initial: item.displayName)
            : StagePrompt.ask(title: "Rename this window", message: "A short name for its chip and its place on the Stage.", initial: item.displayName, button: "Rename")
        guard let name else { return }
        rename(item, to: name)
    }

    /// Takes an item off the Stage. A phone's slot stays; it's just off the Stage.
    func remove(_ item: StageItem) {
        if item.kind == .phone, let phone = slot(for: item) {
            store?.setShowsOnStage(phone, on: false)
        }
        arrangement.items.removeAll { $0.id == item.id }
        // Taken off on purpose: it doesn't keep its place for coming back.
        if item.kind == .phone { parkedPhones[item.key] = nil }
        if selectedID == item.id { selectedID = nil }
        persist()
        reconcileSources()
        syncPhones()
    }

    // MARK: - Sources

    private func watch(source: StageWindowSource, as name: String) {
        sourceWatchers[name] = source.objectWillChange
            .receive(on: DispatchQueue.main)
            .sink { [weak self] _ in
                MainActor.assumeIsolated { self?.objectWillChange.send() }
            }
    }

    private func watch(source: StageCameraSource, as name: String) {
        sourceWatchers[name] = source.objectWillChange
            .receive(on: DispatchQueue.main)
            .sink { [weak self] _ in
                MainActor.assumeIsolated { self?.objectWillChange.send() }
            }
    }

    /// Makes the running sources match the items: a camera for each camera item, and while the
    /// Stage is open, every window and camera in use running, the rest stopped.
    private func reconcileSources() {
        // A hidden camera is let go, so its light goes off.
        let cameraKeys = Set(arrangement.items.filter { $0.kind == .camera && !$0.isHidden }.map(\.key))
        for key in cameraKeys where cameraSources[key] == nil {
            let source = StageCameraSource(deviceID: key)
            cameraSources[key] = source
            watch(source: source, as: "camera " + key)
        }
        for key in Array(cameraSources.keys) where !cameraKeys.contains(key) {
            cameraSources[key]?.stop()
            cameraSources[key] = nil
            sourceWatchers["camera " + key] = nil
        }
        for source in cameraSources.values {
            if isVisible { source.start() } else { source.stop() }
        }

        let windowKeys = Set(arrangement.items.filter { $0.kind == .window && !$0.isHidden }.map(\.key))
        for (key, source) in windowSources {
            if isVisible, windowKeys.contains(key) {
                // A retained capture may have lost its window while another scene was showing.
                if !source.isRunning, windowMemory[key] != nil, !source.windowExists {
                    dropWindowSource(key)
                } else {
                    source.start()
                }
            } else {
                source.stop()
            }
        }
        ensureSearch()
    }

    // MARK: - Finding remembered windows

    /// Windows on the Stage with nothing to capture yet: remembered, shown, and not found.
    private func windowsToFind() -> [String] {
        var keys: [String] = []
        for item in arrangement.items where item.kind == .window && !item.isHidden && windowSources[item.key] == nil && windowMemory[item.key] != nil {
            if !keys.contains(item.key) { keys.append(item.key) }
        }
        return keys
    }

    /// While the Stage is open and a remembered window hasn't been found, looks for it: now, and every
    /// couple of seconds (its app may start after Mirror Wall does). Needs Screen Recording access.
    private func ensureSearch() {
        let needed = isVisible && MacWindowCatalog.hasAccess && !windowsToFind().isEmpty
        if needed, searchTimer == nil {
            searchTimer = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] _ in
                MainActor.assumeIsolated { self?.searchForWindows() }
            }
            DispatchQueue.main.async { [weak self] in
                MainActor.assumeIsolated { self?.searchForWindows() }
            }
        } else if !needed, let timer = searchTimer {
            timer.invalidate()
            searchTimer = nil
        }
    }

    private func searchForWindows() {
        guard isVisible, !isSearching else { return }
        guard !windowsToFind().isEmpty else {
            ensureSearch()
            return
        }
        isSearching = true
        Task {
            let open = await MacWindowCatalog.windows()
            isSearching = false
            assignWindows(from: open)
        }
    }

    /// Gives each open window to the remembered window it fits best.
    private func assignWindows(from open: [MacOpenWindow]) {
        guard isVisible else { return }
        let taken = Set(windowSources.values.compactMap(\.windowID))
        let free = open.filter { !taken.contains($0.id) }
        let matches = WindowMatcher.matches(for: windowsToFind(), memory: windowMemory, candidates: free.map(\.candidate))
        guard !matches.isEmpty else { return }
        for (key, candidate) in matches {
            guard let window = free.first(where: { String($0.id) == candidate.id }) else { continue }
            WindowFeedLog.shared.write("stage: found \"\(key)\" again as \"\(window.title)\" (\(window.program))")
            windowMemory[key] = windowMemory[key]?.withTitle(window.title)
            let source = StageWindowSource(
                filter: SCContentFilter(desktopIndependentWindow: window.window),
                key: key,
                appName: window.appName,
                windowID: window.id,
                title: window.title
            )
            attach(source: source, key: key)
        }
        saveWindowMemory()
        reconcileSources()
        objectWillChange.send()
    }

    func setPresenterVisible(_ visible: Bool) {
        if visible {
            guard presenterLookup == nil else { return }
            presenterLookup = Task { [weak self] in
                while !Task.isCancelled, self != nil {
                    await self?.refreshPresenterWindows()
                    try? await Task.sleep(for: .seconds(2))
                }
            }
        } else {
            presenterLookup?.cancel()
            presenterLookup = nil
        }
    }

    private func refreshPresenterWindows() async {
        let scenes = savedLayouts.map { scene in
            let items = (scene.id == currentLayoutID ? arrangement : scene.arrangement).items
            return (scene.id, items.filter { $0.kind == .window && !$0.isHidden }.map(\.key))
        }
        let lookup = StagePresenterWindows(
            scenes: Dictionary(scenes, uniquingKeysWith: { first, _ in first }),
            attached: windowSources.compactMapValues(\.windowID),
            memory: windowMemory
        )
        let snapshot = await lookup.read()
        guard !Task.isCancelled, snapshot != presenterWindows else { return }
        presenterWindows = snapshot
    }

    func readiness(for scene: SavedStageLayout) -> StageReadiness {
        StageReadiness.summarize(scene: scene, currentID: currentLayoutID, current: arrangement) { item in
            switch item.kind {
            case .phone:
                let slot = slot(for: item)
                return .phone(slotExists: slot != nil, hasPicture: slot?.showsPicture == true)
            case .window:
                let hasAccess = presenterWindows?.hasAccess ?? MacWindowCatalog.hasAccess
                let status = presenterWindows?.scenes[scene.id]?[item.key]
                if let source = windowSources[item.key] {
                    if case .stopped = source.status { return .window(hasAccess: true, .notOpen) }
                    // macOS's own picker gives a capture without Screen Recording access.
                    if source.windowID == nil || !hasAccess || status == nil {
                        return .window(hasAccess: true, source.onScreen == false ? .minimized : .drawn)
                    }
                }
                return .window(hasAccess: hasAccess, status ?? (windowMemory[item.key] == nil ? .notChosen : .notOpen))
            case .camera:
                let status = scene.id == currentLayoutID ? cameraSources[item.key]?.status : nil
                return .camera(
                    isConnected: AVCaptureDevice(uniqueID: item.key)?.isConnected == true,
                    hasAccess: AVCaptureDevice.authorizationStatus(for: .video) == .authorized && status != .noPermission,
                    hasFailed: status == .notFound
                )
            }
        }
    }

    /// The Stage window opened: cameras and windows start.
    func resume() {
        followCameraNames()
        isVisible = true
        reconcileSources()
    }

    /// The Stage window closed: cameras (and their lights) and window captures stop, and start
    /// again when it opens. A chosen window stays chosen.
    func suspend() {
        isVisible = false
        isEditing = false
        selectedID = nil
        reconcileSources()
    }

    private func camerasChanged() {
        followCameraNames()
        deviceRevision += 1
        for source in cameraSources.values { source.devicesChanged() }
    }

    /// The cameras this Mac has, for the Add menu.
    var cameraDevices: [AVCaptureDevice] {
        _ = deviceRevision
        return StageCameraSource.devices()
    }

    @discardableResult
    private func followCameraNames(connected: [CameraNames.ConnectedCamera]? = nil) -> [String: String] {
        guard cameraNames.hasIdentities else { return [:] }
        var updated = cameraNames
        let moves = updated.follow(connected: connected ?? StageCameraSource.connectedIdentities())
        guard updated != cameraNames else { return [:] }
        cameraNames = updated
        if !moves.isEmpty {
            updated.apply(moves, to: &arrangement)
            for index in savedLayouts.indices { updated.apply(moves, to: &savedLayouts[index].arrangement) }
            for key in Set(moves.keys).union(moves.values) {
                cameraSources.removeValue(forKey: key)?.stop()
                sourceWatchers["camera " + key] = nil
            }
        }
        persistCameraNames()
        if !moves.isEmpty { reconcileSources() }
        return moves
    }

    // MARK: - Scenes

    func exportScenes() {
        ScenePresetPanel.exportScenes { imageData in
            let scenes = savedLayouts.isEmpty ? [SavedStageLayout(name: "Stage", arrangement: arrangement)] : savedLayouts
            return ScenePreset.export(scenes: scenes, defaultBackground: defaultBackground, slots: store?.slots.map(\.config) ?? [],
                                      windowMemory: windowMemory, imageData: imageData)
        }
    }

    func importScenes() {
        guard let store else { return }
        ScenePresetPanel.importScenes(stage: self, store: store)
    }

    func appendImportedScenes(_ preset: ScenePreset, phones: [String: Int], slots: [SlotConfig],
                              windows: [String: MacOpenWindow], open: [WindowCandidate],
                              cameras: [String: ScenePreset.ResolvedSource], images: [String: String]) {
        let items = arrangement.items + savedLayouts.flatMap(\.arrangement.items)
        let taken = Set(items.map(\.key)).union(windowMemory.keys).union(windowSources.keys).union(cameraSources.keys)
        var used = Set<String>()
        var choices: [String: ScenePreset.ResolvedSource] = [:]
        for window in preset.windows {
            if let picked = windows[window.id]?.picked {
                let (key, _) = windowKey(for: picked, here: used, elsewhere: taken, open: open, reuseCapture: true)
                windowMemory[key] = picked.remembered
                if !hasWindowCapture(key, for: picked) {
                    let source = StageWindowSource(filter: picked.filter, key: key, appName: picked.appName,
                                                   windowID: picked.windowID, title: picked.title)
                    attach(source: source, key: key)
                }
                choices[window.id] = .chosen(key: key, label: key)
                used.insert(key)
            }
        }
        let slotNames = Dictionary(uniqueKeysWithValues: slots.map { ($0.id, $0.name) })
        var imported = preset.buildScenes(phones: phones, slotNames: slotNames, windows: choices, cameras: cameras,
                                          images: images, hostHasDefaultBackground: defaultBackground != nil)
        var names = savedLayouts.map(\.name)
        for index in imported.indices {
            imported[index].name = WindowFeedName.unique(imported[index].name, among: names)
            names.append(imported[index].name)
        }
        savedLayouts.append(contentsOf: imported)
        persistSavedLayouts()
        persist()
        reconcileSources()
    }

    /// The scene the Stage is showing, which every change is saved into. Nil until a scene has
    /// been made.
    var currentLayout: SavedStageLayout? {
        currentLayoutID.flatMap { id in savedLayouts.first { $0.id == id } }
    }

    /// Switches the Stage to a scene: its pictures where it put them, and its phones on the
    /// Stage (others off).
    func apply(_ scene: SavedStageLayout) {
        guard let layout = savedLayouts.first(where: { $0.id == scene.id }) else { return }
        // Choosing the scene showing again puts a locked one back as it was kept.
        guard layout.id != currentLayoutID || (layout.isLocked && !layout.arrangement.matchesIgnoringCameraNames(arrangement)) else { return }
        arrangement = layout.arrangement
        currentLayoutID = layout.id
        selectedID = nil
        // The scene says where its phones go.
        parkedPhones = [:]
        if layout.isLocked { isEditing = false }
        setScenePhones(turnOffOthers: true)
        syncPhones(persistChanges: false)
        persist()
        reconcileSources()
    }

    private func uniqueName(_ name: String, excluding id: UUID? = nil) -> String {
        WindowFeedName.unique(name, among: savedLayouts.filter { $0.id != id }.map(\.name))
    }

    /// Makes a new scene, starting as a copy of what's on the Stage now, and switches to it,
    /// ready to arrange: it's kept as you change it until you lock it.
    func promptNewScene() {
        let suggestion = uniqueName("Scene \(savedLayouts.count + 1)")
        let message = savedLayouts.isEmpty
            ? "Scenes are setups you can switch between from the Stage's controls. This one starts as what's on the Stage now, ready to arrange. When it's how you want it, press Done to keep it that way."
            : "It starts as a copy of what's on the Stage now, ready to arrange. When it's how you want it, press Done to keep it that way."
        guard let name = StagePrompt.ask(title: "New scene", message: message, initial: suggestion, button: "Create") else { return }
        var copy = arrangement
        // A background the scene showing has for itself stays with that scene.
        copy.background = nil
        let layout = SavedStageLayout(name: uniqueName(name), arrangement: copy)
        savedLayouts.append(layout)
        arrangement = copy
        currentLayoutID = layout.id
        isEditing = true
        persistSavedLayouts()
        persist()
    }

    func promptRename() {
        guard let current = currentLayout,
              let name = StagePrompt.ask(title: "Rename “\(current.name)”", message: "", initial: current.name, button: "Rename"),
              let index = savedLayouts.firstIndex(where: { $0.id == current.id }) else { return }
        savedLayouts[index].name = uniqueName(name, excluding: current.id)
        persistSavedLayouts()
    }

    func promptDelete() {
        guard let current = currentLayout,
              StagePrompt.confirm(title: "Delete the scene “\(current.name)”?", message: "The Stage keeps showing what's on it now.", button: "Delete"),
              let index = savedLayouts.firstIndex(where: { $0.id == current.id }) else { return }
        savedLayouts.remove(at: index)
        if currentLayoutID == current.id {
            currentLayoutID = nil
            // Its own background went with it.
            arrangement.background = nil
        }
        persistSavedLayouts()
        persist()
        forgetUnusedBackgroundImages()
    }

    /// Moves the current scene one place earlier (-1) or later (+1) in the scene buttons.
    func moveCurrentScene(by step: Int) {
        guard let index = savedLayouts.firstIndex(where: { $0.id == currentLayoutID }),
              savedLayouts.indices.contains(index + step) else { return }
        savedLayouts.swapAt(index, index + step)
        persistSavedLayouts()
    }

    // MARK: - Control bar

    /// Moves the control bar into a floating window of its own, or back onto the Stage.
    func setControlsPoppedOut(_ out: Bool) {
        guard controlsPoppedOut != out else { return }
        controlsPoppedOut = out
        defaults.set(out, forKey: Self.controlsPoppedOutKey)
    }

    func setStandby(_ on: Bool) {
        guard isOnStandby != on else { return }
        isOnStandby = on
        defaults.set(on, forKey: Self.standbyKey)
    }

    func setStandbyPicture(_ name: String?) {
        guard standbyPicture != name else { return }
        standbyPicture = name
        defaults.set(name, forKey: Self.standbyPictureKey)
        forgetUnusedBackgroundImages()
    }

    // MARK: - Background

    /// What's behind the pictures now: the scene's own background, else the Stage's.
    var background: StageBackground? {
        arrangement.background ?? defaultBackground
    }

    /// Whether the scene showing has a background of its own.
    var sceneHasOwnBackground: Bool { arrangement.background != nil }

    /// Sets the Stage's background, for every scene without its own (nil for plain black).
    func setDefaultBackground(_ background: StageBackground?) {
        defaultBackground = background
        if let background, let data = try? JSONEncoder().encode(background) {
            defaults.set(data, forKey: Self.backgroundKey)
        } else {
            defaults.removeObject(forKey: Self.backgroundKey)
        }
        if currentLayoutID == nil, arrangement.background != nil {
            arrangement.background = nil
            persist()
        }
        forgetUnusedBackgroundImages()
    }

    /// Gives the current scene a background of its own, or (nil) the Stage's again. Kept in the
    /// scene even when it's locked.
    func setSceneBackground(_ background: StageBackground?) {
        arrangement.background = background
        if let index = savedLayouts.firstIndex(where: { $0.id == currentLayoutID }) {
            savedLayouts[index].arrangement.background = background
            persistSavedLayouts()
        }
        persist()
        forgetUnusedBackgroundImages()
    }

    /// Asks for a picture and copies it into Mirror Wall's Stage backgrounds folder, so it stays
    /// even if the original moves. Nil if none was chosen or it couldn't be copied.
    func chooseBackgroundPicture(message: String = "Choose a picture for behind the Stage") -> StageBackground? {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.image]
        panel.allowsMultipleSelection = false
        panel.message = message
        panel.prompt = "Use Picture"
        NSApp.activate(ignoringOtherApps: true)
        guard panel.runModal() == .OK, let url = panel.url, NSImage(contentsOf: url) != nil, let folder = Self.backgroundsFolder() else { return nil }
        let name = UUID().uuidString + (url.pathExtension.isEmpty ? "" : "." + url.pathExtension.lowercased())
        do {
            try FileManager.default.copyItem(at: url, to: folder.appendingPathComponent(name))
        } catch {
            return nil
        }
        return StageBackground(image: name)
    }

    /// A background picture, loaded once.
    func backgroundImage(named name: String) -> NSImage? {
        if let image = backgroundImages[name] { return image }
        var url: URL?
        if StageBuiltInBackgrounds.isBuiltIn(name) {
            guard let slug = StageBuiltInBackgrounds.slug(for: name) else { return nil }
            url = Bundle.main.url(forResource: slug, withExtension: "png", subdirectory: "Backgrounds")
            if url == nil, Bundle.main.bundleURL.pathExtension != "app" {
                url = Bundle.module.url(forResource: slug, withExtension: "png", subdirectory: "Backgrounds")
            }
        } else {
            url = Self.backgroundsFolder()?.appendingPathComponent(name)
        }
        guard let url, let image = NSImage(contentsOf: url) else { return nil }
        backgroundImages[name] = image
        return image
    }

    static func backgroundsFolder() -> URL? {
        guard let support = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first else { return nil }
        let folder = support.appendingPathComponent("Mirror Wall/Stage Backgrounds", isDirectory: true)
        try? FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
        return folder
    }

    /// Deletes copied pictures the Stage no longer uses.
    private func forgetUnusedBackgroundImages() {
        var used = Set([defaultBackground?.image, arrangement.background?.image, standbyPicture].compactMap { $0 })
        for layout in savedLayouts { if let name = layout.arrangement.background?.image { used.insert(name) } }
        backgroundImages = backgroundImages.filter { used.contains($0.key) }
        guard let folder = Self.backgroundsFolder(),
              let names = try? FileManager.default.contentsOfDirectory(atPath: folder.path) else { return }
        for name in names where !used.contains(name) && !name.hasPrefix(".") {
            try? FileManager.default.removeItem(at: folder.appendingPathComponent(name))
        }
    }

    // MARK: - Saving

    /// Saves what's on the Stage, into the current scene too unless it's locked.
    private func persist() {
        if let index = savedLayouts.firstIndex(where: { $0.id == currentLayoutID }), !savedLayouts[index].isLocked, savedLayouts[index].arrangement != arrangement {
            savedLayouts[index].arrangement = arrangement
            persistSavedLayouts()
        }
        // Keep the memory and capture for windows still named by another scene.
        let used = Set((arrangement.items + savedLayouts.flatMap(\.arrangement.items)).filter { $0.kind == .window }.map(\.key))
        windowMemory = windowMemory.filter { used.contains($0.key) }
        for key in Array(windowSources.keys) where !used.contains(key) { dropWindowSource(key) }
        saveWindowMemory()
        persistArrangement()
    }

    private func persistArrangement() {
        if let data = try? JSONEncoder().encode(arrangement) { defaults.set(data, forKey: Self.arrangementKey) }
        if let id = currentLayoutID { defaults.set(id.uuidString, forKey: Self.currentLayoutKey) } else { defaults.removeObject(forKey: Self.currentLayoutKey) }
    }

    private func persistCameraNames() {
        if let data = try? JSONEncoder().encode(cameraNames) { defaults.set(data, forKey: Self.cameraNamesKey) }
        persistSavedLayouts()
        persistArrangement()
    }

    private func persistSavedLayouts() {
        if let data = try? JSONEncoder().encode(savedLayouts) { defaults.set(data, forKey: Self.savedLayoutsKey) }
    }
}

/// The small questions the Stage asks: a layout's name, and whether to delete one.
@MainActor
enum StagePrompt {
    static func ask(title: String, message: String, initial: String, button: String, allowBlank: Bool = false) -> String? {
        let alert = NSAlert()
        alert.messageText = title
        alert.informativeText = message
        alert.addButton(withTitle: button)
        alert.addButton(withTitle: "Cancel")
        let field = NSTextField(frame: NSRect(x: 0, y: 0, width: 260, height: 24))
        field.stringValue = initial
        alert.accessoryView = field
        alert.window.initialFirstResponder = field
        NSApp.activate(ignoringOtherApps: true)
        guard alert.runModal() == .alertFirstButtonReturn else { return nil }
        let name = field.stringValue.trimmingCharacters(in: .whitespacesAndNewlines)
        return name.isEmpty && !allowBlank ? nil : name
    }

    static func confirm(title: String, message: String, button: String) -> Bool {
        let alert = NSAlert()
        alert.messageText = title
        alert.informativeText = message
        alert.alertStyle = .warning
        alert.addButton(withTitle: button)
        alert.addButton(withTitle: "Cancel")
        NSApp.activate(ignoringOtherApps: true)
        return alert.runModal() == .alertFirstButtonReturn
    }
}
