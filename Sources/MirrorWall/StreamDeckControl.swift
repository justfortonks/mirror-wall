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
    private var stageWatcher: AnyCancellable?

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
        stageWatcher = nil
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
            switchScene: { [weak self] id, reply in
                // DispatchQueue.main doesn't drain during a dialog run from a main-queue block.
                let mainLoop = CFRunLoopGetMain()
                let modes = [RunLoop.Mode.common.rawValue, RunLoop.Mode.modalPanel.rawValue]
                CFRunLoopPerformBlock(mainLoop, modes as CFArray) { [weak self] in
                    MainActor.assumeIsolated {
                        guard let self, self.runID == runID else { reply(false); return }
                        reply(self.switchScene(id))
                    }
                }
                CFRunLoopWakeUp(mainLoop)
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
        stageWatcher = store.stage.$savedLayouts.map { _ in () }
            .merge(with: store.stage.$currentLayoutID.map { _ in () })
            .receive(on: DispatchQueue.main)
            .sink { [weak self] _ in self?.pushState() }
        pushState()
        server.start()
    }

    func pushState() {
        guard let server, let store else { return }
        server.update(StreamDeckProtocol.State(
            scenes: store.stage.savedLayouts.map { StreamDeckProtocol.Scene(id: $0.id, name: $0.name) },
            current: store.stage.currentLayoutID,
            stageOpen: store.isStageOpen
        ))
    }

    private func switchScene(_ id: UUID) -> Bool {
        guard let store, let scene = store.stage.savedLayouts.first(where: { $0.id == id }) else { return false }
        store.stage.apply(scene)
        if !store.isStageOpen { store.showStage() }
        pushState()
        return true
    }
}
