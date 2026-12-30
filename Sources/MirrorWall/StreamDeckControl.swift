import Combine
import CoreFoundation
import Foundation
import MirrorCore

@MainActor
final class StreamDeckControl: ObservableObject {
    @Published private(set) var enabled = false
    @Published private(set) var failed = false

    private weak var store: SlotStore?
    private var server: StreamDeckServer?
    private var runID: UUID?
    private var stateWatcher: AnyCancellable?
    private var statePushPending = false

    var isStageOpen: Bool { store?.isStageOpen == true }

    func attach(_ store: SlotStore) {
        self.store = store
        if UserDefaults.standard.bool(forKey: SlotStore.streamDeckKey) { start() }
    }

    func setEnabled(_ enabled: Bool) {
        guard self.enabled != enabled else { return }
        UserDefaults.standard.set(enabled, forKey: SlotStore.streamDeckKey)
        if enabled { start() } else { stop() }
    }

    func stop() {
        runID = nil
        stateWatcher = nil
        statePushPending = false
        server?.stop()
        server = nil
        enabled = false
        failed = false
    }

    private func start() {
        guard let store else { return }
        enabled = true
        let runID = UUID()
        self.runID = runID
        let server = StreamDeckServer(
            discoveryURL: MirrorWallStorage.applicationSupportFolder.appendingPathComponent("stream-deck.json"),
            onCommand: { [weak self] command, reply in
                performInMainRunLoop { [weak self] in
                    guard let self, self.runID == runID else { return }
                    self.handle(command, reply: reply)
                }
            },
            onStatus: { [weak self] status in
                DispatchQueue.main.async {
                    guard let self, self.runID == runID else { return }
                    switch status {
                    case .listening: self.failed = false
                    case .failed: self.failed = true
                    }
                }
            }
        )
        self.server = server
        let slotChanges = store.$slots.map { slots in
            Publishers.MergeMany(slots.map { slot in
                slot.$state.map { $0 == .live || $0 == .paused }
                    .combineLatest(slot.$hasPicture)
                    .map { $0 && $1 }
                    .removeDuplicates()
                    .map { _ in () }
                    .merge(with: slot.$recordingSince.map { $0 != nil }.removeDuplicates().map { _ in () },
                           slot.$recordingError.map { $0 != nil }.removeDuplicates().map { _ in () })
            }).prepend(())
        }.switchToLatest()
        stateWatcher = store.stage.$savedLayouts.map { _ in () }
            .merge(with: store.stage.$currentLayoutID.map { _ in () }, store.stage.$isOnStandby.map { _ in () })
            .merge(with: slotChanges)
            .sink { [weak self] _ in self?.scheduleStatePush() }
        pushState()
        server.start()
    }

    func scheduleStatePush() {
        guard let runID, !statePushPending else { return }
        statePushPending = true
        performInMainRunLoop { [weak self] in
            guard let self, self.runID == runID else { return }
            self.statePushPending = false
            self.pushState()
        }
    }

    func pushState() {
        guard let server, let store else { return }
        server.update(StreamDeckProtocol.State(
            scenes: store.stage.savedLayouts.map { StreamDeckProtocol.Scene(id: $0.id, name: $0.name) },
            current: store.stage.currentLayoutID,
            stageOpen: store.isStageOpen,
            standby: store.stage.isOnStandby,
            slots: store.slots.map {
                let recording = $0.recordingSince != nil
                return .init(id: $0.id, name: $0.name, showing: $0.showsPicture,
                             recording: recording, problem: recording && $0.recordingError != nil)
            }
        ))
    }

    private func handle(_ command: StreamDeckProtocol.Command, reply: @escaping StreamDeckServer.Reply) {
        guard let store else { reply(.error(.failed)); return }
        switch command {
        case .standby(let on):
            store.setStageStandby(on)
            pushState()
            reply(.ok)
        case .switchScene(let id):
            guard let scene = store.stage.savedLayouts.first(where: { $0.id == id }) else {
                reply(.error(.unknownScene))
                return
            }
            store.stage.apply(scene)
            if !store.isStageOpen { store.showStage() }
            pushState()
            reply(.ok)
        case .record(.all, let on):
            if on { store.startAllRecordings() } else { store.stopAllRecordings() }
            pushState()
            reply(.ok)
        case .record(.one(let id), let on):
            guard let slot = store.slots.first(where: { $0.id == id }) else { reply(.error(.unknownSlot)); return }
            if on { slot.startRecording() } else { slot.stopRecording() }
            pushState()
            reply(.ok)
        case .screenshot(.one(let id)):
            guard let slot = store.slots.first(where: { $0.id == id }) else { reply(.error(.unknownSlot)); return }
            slot.takeScreenshot { outcome in
                switch outcome {
                case .saved: reply(.ok)
                case .noPicture: reply(.error(.noPicture))
                case .failed: reply(.error(.failed))
                }
            }
        case .screenshot(.all):
            let showing = store.slots.filter(\.showsPicture)
            guard !showing.isEmpty else { reply(.error(.noPicture)); return }
            var remaining = showing.count
            var saved = 0
            var failed = false
            for slot in showing {
                slot.takeScreenshot { outcome in
                    if outcome == .saved { saved += 1 }
                    if outcome == .failed { failed = true }
                    remaining -= 1
                    guard remaining == 0 else { return }
                    if failed { reply(.error(.failed)) }
                    else if saved == 0 { reply(.error(.noPicture)) }
                    else { reply(saved == showing.count ? .ok : .error(.failed)) }
                }
            }
        }
    }
}

func performInMainRunLoop(_ work: @escaping @MainActor @Sendable () -> Void) {
    // DispatchQueue.main doesn't drain during a dialog run from a main-queue block.
    let mainLoop = CFRunLoopGetMain()
    let modes = [RunLoop.Mode.common.rawValue, RunLoop.Mode.modalPanel.rawValue]
    CFRunLoopPerformBlock(mainLoop, modes as CFArray) {
        MainActor.assumeIsolated { work() }
    }
    CFRunLoopWakeUp(mainLoop)
}
