import AppKit
import AVFoundation
import Combine
import MirrorCore
import SwiftUI

/// One window showing every phone that's mirroring, and any Mac windows and cameras added to it,
/// arranged by one of the automatic layouts or freely, for sharing a single window in Teams, Zoom
/// or OBS, or for filling a second screen. Titled "MacMirror-Stage" so OBS finds it again by name,
/// like the slots' own windows. What's on it is StageController's.
@MainActor
final class StageWindow: NSObject, NSWindowDelegate {
    static let title = "MacMirror-Stage"

    let window: NSWindow
    var onClose: (() -> Void)?
    private let stage: StageController
    /// The control bar's own window, while it's popped out of the Stage.
    private let controlsPanel: StageControlsPanel
    private var poppedOutWatcher: AnyCancellable?
    private var menuTrackingWatcher: AnyCancellable?
    private var trackedPopupMenus: Set<NSMenu> = []

    init(store: SlotStore) {
        stage = store.stage
        controlsPanel = StageControlsPanel(store: store)
        window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 1280, height: 720),
            // Not minimizable, for the same reason as slots' own windows: a minimized window only
            // gives capture apps a frozen thumbnail.
            styleMask: [.titled, .closable, .resizable, .fullSizeContentView],
            backing: .buffered,
            defer: false
        )
        super.init()
        window.isReleasedWhenClosed = false
        window.title = Self.title
        window.titlebarAppearsTransparent = true
        window.titleVisibility = .hidden
        window.isMovableByWindowBackground = true
        window.backgroundColor = Theme.current.stageWindowColor
        window.minSize = NSSize(width: 320, height: 180)
        window.collectionBehavior.insert(.fullScreenPrimary)
        window.contentView = NSHostingView(rootView: StageView(stage: store.stage, store: store, onClose: { [weak self] in self?.close() }))
        window.delegate = self
        window.center()
        window.setFrameAutosaveName("MacMirror stage")
        controlsPanel.onUserClose = { [weak self] in self?.stage.setControlsPoppedOut(false) }
        controlsPanel.onVisibilityChange = { [weak self] visible in self?.stage.setPresenterVisible(visible) }
        poppedOutWatcher = stage.$controlsPoppedOut
            .receive(on: DispatchQueue.main)
            .sink { [weak self] _ in
                MainActor.assumeIsolated { self?.updateControlsPanel() }
            }
        let notifications = NotificationCenter.default
        menuTrackingWatcher = notifications.publisher(for: NSMenu.didBeginTrackingNotification)
            .merge(with: notifications.publisher(for: NSMenu.didEndTrackingNotification),
                   notifications.publisher(for: NSMenu.willSendActionNotification))
            .sink { [weak self] notification in
                MainActor.assumeIsolated { self?.trackMenu(notification) }
            }
    }

    private func trackMenu(_ notification: Notification) {
        guard var menu = notification.object as? NSMenu else { return }
        while let parent = menu.supermenu { menu = parent }
        guard menu !== NSApp.mainMenu else { return }
        if notification.name == NSMenu.didBeginTrackingNotification {
            trackedPopupMenus.insert(menu)
        } else {
            // Once a menu sends an action, let AppKit finish dismissing it.
            trackedPopupMenus.remove(menu)
        }
    }

    func dismissPopupMenus() {
        for menu in trackedPopupMenus { menu.cancelTrackingWithoutAnimation() }
    }

    func show() {
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
        updateControlsPanel()
    }

    /// The control bar's own window is open while it's popped out and the Stage is open.
    private func updateControlsPanel() {
        if stage.controlsPoppedOut, window.isVisible {
            controlsPanel.show(near: window)
        } else {
            controlsPanel.hide()
        }
    }

    func close() {
        window.close()
    }

    func windowWillClose(_ notification: Notification) {
        controlsPanel.hide()
        onClose?()
    }
}

/// The Stage's control bar in a small floating window of its own, so scenes can be switched
/// without the people watching the Stage seeing the controls. Closing it puts the control bar
/// back on the Stage.
@MainActor
final class StageControlsPanel: NSObject, NSWindowDelegate {
    private let panel: NSPanel
    var onUserClose: (() -> Void)?
    var onVisibilityChange: ((Bool) -> Void)?
    private var closingForStage = false
    private var placed = false
    private static let autosaveName = "MacMirror stage controls"

    init(store: SlotStore) {
        let controller = NSHostingController(rootView: StageControlsHost(stage: store.stage, store: store, docked: false))
        controller.sizingOptions = [.preferredContentSize]
        panel = NSPanel(contentRect: NSRect(x: 0, y: 0, width: 600, height: 60), styleMask: [.titled, .closable, .utilityWindow], backing: .buffered, defer: true)
        super.init()
        panel.contentViewController = controller
        panel.title = "Presenter View"
        panel.appearance = NSAppearance(named: .darkAqua)
        panel.isFloatingPanel = true
        panel.hidesOnDeactivate = false
        panel.isReleasedWhenClosed = false
        // Kept out of screen sharing and recordings where macOS allows it.
        panel.sharingType = .none
        panel.collectionBehavior.insert(.fullScreenAuxiliary)
        panel.delegate = self
        placed = panel.setFrameUsingName(Self.autosaveName)
        panel.setFrameAutosaveName(Self.autosaveName)
    }

    func show(near stageWindow: NSWindow) {
        if !placed {
            // The first time: just above the Stage's top left corner, or inside it if there's
            // no room above.
            placed = true
            let frame = stageWindow.frame
            var origin = NSPoint(x: frame.minX + 20, y: frame.maxY + 8)
            if let visible = stageWindow.screen?.visibleFrame, origin.y + panel.frame.height > visible.maxY {
                origin.y = frame.maxY - panel.frame.height - 40
            }
            panel.setFrameOrigin(origin)
        }
        panel.orderFront(nil)
        reportVisibility()
    }

    func hide() {
        guard panel.isVisible else {
            onVisibilityChange?(false)
            return
        }
        closingForStage = true
        panel.close()
        closingForStage = false
    }

    func windowWillClose(_ notification: Notification) {
        onVisibilityChange?(false)
        if !closingForStage { onUserClose?() }
    }

    func windowDidChangeOcclusionState(_ notification: Notification) {
        reportVisibility()
    }

    private func reportVisibility() {
        onVisibilityChange?(panel.isVisible && panel.occlusionState.contains(.visible))
    }
}

struct StageView: View {
    @ObservedObject var stage: StageController
    @ObservedObject var store: SlotStore
    let onClose: () -> Void
    @CurrentTheme private var theme
    /// The "Live demo" strip along the bottom.
    @StageCaptionSetting private var showsCaption
    /// Stage-first: the controls fade in while the mouse moves over the Stage and fade out again
    /// a couple of seconds after it stops, so the shared picture stays clean. While editing the
    /// layout they stay.
    @State private var controlsVisible = false
    @State private var overControls = false
    @State private var hideTask: Task<Void, Never>?

    private var liveContent: some View {
        GeometryReader { proxy in
            let captionHeight = showsCaption ? min(64, max(34, proxy.size.height * 0.085)) : 0
            let area = CGSize(width: proxy.size.width, height: max(0, proxy.size.height - captionHeight))
            let placed = stage.placedItems(area: area)
            let showsControls = (controlsVisible || stage.isEditing) && !stage.controlsPoppedOut
            ZStack(alignment: .topLeading) {
                StageBackdrop(stage: stage, size: proxy.size)
                if placed.isEmpty {
                    StageEmptyState(slots: store.slots)
                        .frame(width: area.width, height: area.height)
                }
                ForEach(placed) { entry in
                    StageItemContent(stage: stage, entry: entry)
                        .frame(width: entry.rect.width, height: entry.rect.height)
                        .offset(x: entry.rect.x, y: entry.rect.y)
                }
                // Where a title bar would be: double-click to fill the screen, drag to move.
                StageTitleBarArea()
                    .frame(width: proxy.size.width, height: 28)
                if stage.isEditing {
                    StageEditLayer(stage: stage, placed: placed, area: area)
                }
                if showsCaption {
                    StageCaption(phones: placed.compactMap { stage.slot(for: $0.item) }, height: captionHeight)
                        .frame(width: proxy.size.width, height: captionHeight)
                        .offset(y: proxy.size.height - captionHeight)
                }
                // Down the left side, stacked in sections like the controls' own window; scrolls when
                // the Stage window is too short for all of it.
                StageControlsHost(stage: stage, store: store, docked: true)
                    .environment(\.hoverLabelsEnabled, showsControls)
                    .onHover(perform: controlsHover)
                    .frame(maxHeight: max(120, area.height - 36 - 12), alignment: .top)
                    .offset(x: 12, y: 36)
                    .opacity(showsControls ? 1 : 0)
                    .allowsHitTesting(showsControls)
            }
            .onAppear { stage.areaSize = area }
            .onChange(of: area) { _, newArea in stage.areaSize = newArea }
        }
    }

    var body: some View {
        Group {
            if stage.isOnStandby {
                StageStandby(stage: stage, store: store, controlsVisible: controlsVisible, controlsHover: controlsHover)
                    .transition(.identity)
            } else {
                liveContent.transition(.identity)
            }
        }
        .ignoresSafeArea()
        .onChange(of: stage.isOnStandby) {
            overControls = false
            scheduleHide()
        }
        .onContinuousHover { phase in
            switch phase {
            case .active: showControls()
            case .ended: scheduleHide()
            }
        }
        .contextMenu {
            StageStandbyToggle(stage: stage, store: store)
            if !stage.isOnStandby {
                StageAddMenu(stage: stage, store: store)
                StageLayoutMenu(title: "Layout", stage: stage)
                Menu("Scenes") { StageSceneItems(stage: stage) }
                Menu("Background") { StageBackgroundItems(stage: stage) }
            }
            StageStandbyScreenMenu(stage: stage)
            if !stage.isOnStandby {
                Button(stage.isEditing ? "Done Editing" : "Edit Layout") { stage.toggleEditing() }
                Toggle("Show Caption Bar", isOn: $showsCaption)
            }
            StagePresenterToggle(stage: stage, store: store)
            if !stage.isOnStandby {
                Divider()
                Menu("Phones on Stage") { StageSlotItems(store: store) }
                Divider()
            }
            Button("Show Wall") { MainWindow.show() }
            Button("Close Stage", action: onClose)
        }
    }

    private func controlsHover(_ inside: Bool) {
        overControls = inside
        if inside { showControls() } else { scheduleHide() }
    }

    private func showControls() {
        if !controlsVisible {
            withAnimation(.easeOut(duration: 0.15)) { controlsVisible = true }
        }
        scheduleHide()
    }

    private func scheduleHide() {
        hideTask?.cancel()
        hideTask = Task { @MainActor in
            try? await Task.sleep(for: .seconds(2.2))
            guard !Task.isCancelled, !overControls else { return }
            withAnimation(.easeIn(duration: 0.4)) { controlsVisible = false }
        }
    }
}

// MARK: - The control bar

/// The controls, down the Stage's left side (`docked`) or in their own window.
struct StageControlsHost: View {
    @ObservedObject var stage: StageController
    @ObservedObject var store: SlotStore
    let docked: Bool

    var body: some View {
        // The Stage controller sends a change whenever any slot changes, so this is redrawn then.
        StageControls(stage: stage, store: store, connected: store.slots.filter(\.showsPicture), recording: store.isAnyRecording, docked: docked)
    }
}

/// The Stage's controls, stacked in sections (Scenes, On the Stage, Arrange, Phones): a chip per
/// connected phone, window and camera (its menu has that picture's options), then add slot, add
/// to the Stage, layout, edit, bezels, record and more. Down the Stage's left side they
/// fade with the mouse (see StageView); they can also be in a window of their own.
private struct StageControls: View {
    @ObservedObject var stage: StageController
    @ObservedObject var store: SlotStore
    /// Passed in by the Stage, which redraws whenever any slot changes.
    let connected: [Slot]
    let recording: Bool
    /// Down the Stage's left side, on a card, rather than in a window of their own.
    var docked = false
    @CurrentTheme private var theme
    @StageCaptionSetting private var showsCaption
    @Environment(\.openSettings) private var openSettings

    private var sources: [StageItem] { stage.arrangement.items.filter { $0.kind != .phone } }

    var body: some View {
        if docked {
            // Too tall for a short Stage window: the same stack, scrolling.
            ViewThatFits(in: .vertical) {
                card(panel)
                card(ScrollView(.vertical, showsIndicators: false) { panel })
            }
        } else {
            panel
        }
    }

    private func card<Content: View>(_ content: Content) -> some View {
        content
            .background(theme.panel.opacity(0.85), in: RoundedRectangle(cornerRadius: 13, style: .continuous))
            .overlay(RoundedRectangle(cornerRadius: 13, style: .continuous).strokeBorder(.white.opacity(0.06)))
            .shadow(color: .black.opacity(0.35), radius: 14, y: 6)
    }

    /// Scenes, then what's on the Stage, then the tools, each in its own section, wrapping onto
    /// more rows instead of growing wider.
    private var panel: some View {
        VStack(alignment: .leading, spacing: 14) {
            StageStandbyButton(stage: stage, store: store)
            if docked {
                section("Scenes") {
                    StageFlow(spacing: 4) {
                        if stage.savedLayouts.isEmpty {
                            Text("None yet. Make one to switch setups with one click.")
                                .font(theme.font(12))
                                .foregroundStyle(.white.opacity(0.6))
                        } else {
                            StageSceneButtons(stage: stage, wraps: true)
                        }
                        scenesMenu(title: stage.savedLayouts.isEmpty ? "New Scene" : nil)
                    }
                }
            } else {
                VStack(alignment: .leading, spacing: 6) {
                    StagePresenterScenes(stage: stage)
                    scenesMenu(title: nil)
                }
            }
            section("On the Stage") {
                if connected.isEmpty && sources.isEmpty {
                    Text("No phones connected, and no windows or cameras added.")
                        .font(theme.font(12))
                        .foregroundStyle(.white.opacity(0.6))
                } else {
                    StageFlow(spacing: 4) { chips }
                }
            }
            section("Arrange") {
                StageFlow(spacing: 4) {
                    addMenu
                    layoutMenu
                    editButton
                    addSlotButton
                }
            }
            section("Phones") {
                StageFlow(spacing: 4) {
                    bezelsButton
                    recordButton
                    moreMenu
                }
            }
        }
        .buttonStyle(.plain)
        .padding(14)
        .frame(width: docked ? 300 : 340, alignment: .leading)
        .background(docked ? Color.clear : theme.panel)
        .environment(\.colorScheme, .dark)
    }

    private func section<Content: View>(_ title: String, @ViewBuilder content: () -> Content) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(title.uppercased())
                .font(theme.font(10, .bold))
                .tracking(0.6)
                .foregroundStyle(.white.opacity(0.5))
            content()
        }
    }

    @ViewBuilder private var chips: some View {
        ForEach(connected) { slot in
            StageSlotChip(slot: slot, store: store, stage: stage)
        }
        ForEach(sources) { item in
            StageSourceChip(stage: stage, item: item)
        }
    }

    private var addSlotButton: some View {
        Button { store.addSlot() } label: {
            HUDLabel(title: "Slot", systemImage: "plus")
        }
        .disabled(!store.canAddSlot)
        .hoverLabel("Add a slot another phone can mirror to")
    }

    private var addMenu: some View {
        Menu { StageAddItems(stage: stage, store: store) } label: {
            HUDLabel(title: "Add", systemImage: "plus.rectangle.on.rectangle")
        }
        .menuStyle(.button)
        .menuIndicator(.hidden)
        .fixedSize()
        .disabled(stage.isLocked || stage.isOnStandby)
        .hoverLabel(stage.isOnStandby ? "End standby first"
                    : stage.isLocked ? "Press Edit to add to this scene" : "Put a Mac window, a camera or a phone on the Stage")
    }

    private var layoutMenu: some View {
        Menu { StageLayoutItems(stage: stage) } label: {
            HUDLabel(title: "Layout", systemImage: "rectangle.split.3x1")
        }
        .menuStyle(.button)
        .menuIndicator(.hidden)
        .fixedSize()
        .disabled(stage.isLocked || stage.isOnStandby)
        .hoverLabel(stage.isOnStandby ? "End standby first"
                    : stage.isLocked ? "Press Edit to change how this scene is arranged" : "How the pictures are arranged")
    }

    private func scenesMenu(title: String?) -> some View {
        Menu {
            if docked { StageSceneItems(stage: stage) }
            else { StageSceneManagementItems(stage: stage) }
        } label: {
            HUDLabel(title: title, systemImage: title == "New Scene" ? "plus" : "square.stack.3d.up")
        }
        .menuStyle(.button)
        .menuIndicator(.hidden)
        .fixedSize()
        .hoverLabel("Scenes: setups you can switch between")
    }

    private var editButton: some View {
        Button { stage.toggleEditing() } label: {
            HUDLabel(title: stage.isEditing ? "Done" : "Edit", systemImage: stage.isEditing ? "checkmark" : "arrow.up.left.and.arrow.down.right", isOn: stage.isEditing)
        }
        .disabled(stage.isOnStandby)
        .hoverLabel(stage.isOnStandby ? "End standby first"
                    : stage.isEditing ? (stage.currentLayout != nil ? "Finish arranging. The scene keeps this arrangement until you press Edit again" : "Finish arranging")
              : stage.isLocked ? "Change this scene: Done keeps it as you leave it" : "Drag pictures to move them and their corners to resize them")
    }

    private var bezelsButton: some View {
        Button { store.setBezelsForAllSlots(!store.bezelsForAllSlots) } label: {
            HUDLabel(title: "Bezels", systemImage: "iphone", isOn: store.bezelsForAllSlots)
        }
        .hoverLabel("Phone frames around every phone")
    }

    private var recordButton: some View {
        Button { recording ? store.stopAllRecordings() : store.startAllRecordings() } label: {
            HUDLabel(title: recording ? "Stop" : "Record", systemImage: recording ? "stop.fill" : "record.circle", fill: theme.red)
        }
        .hoverLabel(recording ? "Stop all recordings" : "Record every phone")
    }

    private var moreMenu: some View {
        Menu {
            Toggle("Caption Bar", isOn: $showsCaption)
            Menu("Background") { StageBackgroundItems(stage: stage) }
            StageStandbyScreenMenu(stage: stage)
            StagePresenterToggle(stage: stage, store: store)
            Button("Screenshot All Phones") { store.screenshotAll() }
            Divider()
            Button("Show Wall") { MainWindow.show() }
            Button("Settings…") {
                NSApp.activate(ignoringOtherApps: true)
                openSettings()
            }
        } label: {
            HUDLabel(title: "More", systemImage: "gearshape")
        }
        .menuStyle(.button)
        .menuIndicator(.hidden)
        .fixedSize()
    }
}

/// Lays its views out in rows, left to right, starting a new row when the next one doesn't fit.
struct StageFlow: Layout {
    var spacing: CGFloat = 4

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let rows = arrange(width: proposal.width ?? .infinity, subviews: subviews)
        let width = rows.map(\.width).max() ?? 0
        let height = rows.map(\.height).reduce(0, +) + spacing * CGFloat(max(0, rows.count - 1))
        return CGSize(width: proposal.width.map { min($0, width) } ?? width, height: height)
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        var y = bounds.minY
        for row in arrange(width: bounds.width, subviews: subviews) {
            var x = bounds.minX
            for index in row.indices {
                let size = subviews[index].sizeThatFits(.unspecified)
                subviews[index].place(at: CGPoint(x: x, y: y + (row.height - size.height) / 2), proposal: ProposedViewSize(size))
                x += size.width + spacing
            }
            y += row.height + spacing
        }
    }

    private struct Row {
        var indices: [Int] = []
        var width: CGFloat = 0
        var height: CGFloat = 0
    }

    private func arrange(width: CGFloat, subviews: Subviews) -> [Row] {
        var rows: [Row] = []
        var row = Row()
        for index in subviews.indices {
            let size = subviews[index].sizeThatFits(.unspecified)
            let needed = row.indices.isEmpty ? size.width : row.width + spacing + size.width
            if !row.indices.isEmpty, needed > width {
                rows.append(row)
                row = Row()
            }
            row.width = row.indices.isEmpty ? size.width : row.width + spacing + size.width
            row.height = max(row.height, size.height)
            row.indices.append(index)
        }
        if !row.indices.isEmpty { rows.append(row) }
        return rows
    }
}

/// One item in the control bar.
private struct HUDLabel: View {
    let title: String?
    let systemImage: String
    var isOn = false
    var fill: Color? = nil
    @CurrentTheme private var theme

    var body: some View {
        HStack(spacing: 5) {
            Image(systemName: systemImage)
            if let title { Text(title) }
        }
        .font(theme.font(12, .semibold))
        .foregroundStyle(fill != nil || isOn ? Color.white : theme.controlText)
        .padding(.horizontal, 9)
        .frame(height: 28)
        .background(
            RoundedRectangle(cornerRadius: 8, style: .continuous)
                .fill(fill ?? (isOn ? Color.white.opacity(0.14) : Color.clear))
        )
        .contentShape(Rectangle())
    }
}

/// A connected phone in the control bar; its menu has what the wall tile's ⋯ menu had.
private struct StageSlotChip: View {
    @CurrentTheme private var theme
    @ObservedObject var slot: Slot
    let store: SlotStore
    @ObservedObject var stage: StageController

    var body: some View {
        let shown = stage.phoneIsShown(slot)
        StageChip(isOn: shown, help: shown ? "On the Stage. Click to take it off; the arrow has this phone's options." : "Off the Stage. Click to put it on.") {
            stage.togglePhone(slot)
        } label: {
            HStack(spacing: 6) {
                Circle().fill(theme.statusColor(slot)).frame(width: 8, height: 8)
                Text(slot.name).lineLimit(1)
                if slot.recordingSince != nil {
                    Text("REC").foregroundStyle(theme.red)
                }
            }
        } menu: {
            Toggle("Phone Bezel", isOn: Binding(
                get: { slot.showsBezel },
                set: { store.setBezel(slot, on: $0) }
            ))
            Divider()
            Button("Take Screenshot") { slot.takeScreenshot() }
            if slot.recordingSince == nil {
                Button("Start Recording") { slot.startRecording() }
            } else {
                Button("Stop Recording") { slot.stopRecording() }
            }
            Divider()
            if store.poppedOutIDs.contains(slot.id) {
                Button("Close Own Window") { store.closeOwnWindow(slot) }
            } else {
                Button("Open in Own Window") { store.openOwnWindow(slot) }
            }
            Button("More in the Wall…") { MainWindow.show() }
            if let item = stage.arrangement.items.first(where: { $0.kind == .phone && $0.key == String(slot.id) }) {
                Divider()
                StageItemMenuItems(stage: stage, item: item)
            }
        }
    }
}

/// A chip in the control bar: clicking it shows or hides that picture on the Stage, and its
/// arrow opens the picture's options.
private struct StageChip<Label: View, Items: View>: View {
    @CurrentTheme private var theme
    let isOn: Bool
    let help: String
    let toggle: () -> Void
    @ViewBuilder let label: () -> Label
    @ViewBuilder let menu: () -> Items

    var body: some View {
        HStack(spacing: 0) {
            Button(action: toggle) {
                label()
                    .padding(.leading, 10)
                    .padding(.trailing, 4)
                    .frame(height: 28)
                    .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            Menu { menu() } label: {
                Image(systemName: "chevron.down")
                    .font(.system(size: 9, weight: .bold))
                    .padding(.horizontal, 6)
                    .frame(height: 28)
                    .contentShape(Rectangle())
            }
            .menuStyle(.button)
            .menuIndicator(.hidden)
            .buttonStyle(.plain)
            .fixedSize()
        }
        .font(theme.font(12, .semibold))
        .foregroundStyle(.white)
        .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(.white.opacity(isOn ? 0.18 : 0.05)))
        .overlay(RoundedRectangle(cornerRadius: 8, style: .continuous).strokeBorder(.white.opacity(isOn ? 0 : 0.25), style: StrokeStyle(lineWidth: 1, dash: [3, 3])))
        .opacity(isOn ? 1 : 0.6)
        .fixedSize()
        .hoverLabel(help)
    }
}

/// A Mac window or camera on the Stage, in the control bar; its menu moves, changes or removes it.
private struct StageSourceChip: View {
    @CurrentTheme private var theme
    @ObservedObject var stage: StageController
    let item: StageItem

    var body: some View {
        StageChip(isOn: !item.isHidden, help: helpText) {
            stage.setHidden(item, !item.isHidden)
        } label: {
            HStack(spacing: 6) {
                Image(systemName: item.kind == .camera ? "video.fill" : "macwindow")
                Text(item.chipName).lineLimit(1)
                if hidden {
                    Image(systemName: "exclamationmark.triangle.fill").foregroundStyle(.orange)
                }
            }
        } menu: {
            StageItemMenuItems(stage: stage, item: item)
        }
    }

    /// The full name first, since the chip may have cut it short.
    private var helpText: String {
        let status: String
        if hidden { status = "macOS isn't drawing this window (it's minimized, hidden or on another desktop), so its picture is stuck. Restore it to update." }
        else { status = item.isHidden ? "Hidden. Click to show it on the Stage again." : "On the Stage. Click to hide it; the arrow has its options." }
        return item.label + "\n" + status
    }

    /// A window macOS isn't drawing, so its picture is stuck.
    private var hidden: Bool {
        item.kind == .window && stage.windowSource(for: item)?.onScreen == false
    }
}

/// The options for one picture on the Stage, for its chip and its right-click menu.
struct StageItemMenuItems: View {
    @ObservedObject var stage: StageController
    let item: StageItem

    var body: some View {
        switch item.kind {
        case .window:
            if let source = stage.windowSource(for: item) {
                StagePointerToggle(source: source)
            }
            Button("Choose Another Window…") { stage.chooseWindow(for: item) }
            Button("Rename…") { stage.promptRename(item) }
                .disabled(stage.isLocked)
            if item.name != nil {
                Button("Use the Window's Own Name") { stage.rename(item, to: nil) }
                    .disabled(stage.isLocked)
            }
            Divider()
        case .camera:
            Menu("Choose Another Camera") {
                let devices = stage.cameraDevices
                if devices.isEmpty {
                    Button("No cameras found") {}
                        .disabled(true)
                }
                ForEach(devices, id: \.uniqueID) { device in
                    Button(stage.cameraDisplayName(device)) { stage.chooseCamera(device, for: item) }
                }
            }
            Button("Rename…") { stage.promptRename(item) }
            if item.name != nil {
                Button("Use the Camera's Own Name") { stage.rename(item, to: nil) }
            }
            Divider()
        case .phone:
            EmptyView()
        }
        // A locked scene keeps its arrangement.
        let locked = stage.isLocked
        if item.kind != .phone {
            Button("Rotate Right") { stage.rotate(item, by: 1) }
                .disabled(locked)
            Button("Rotate Left") { stage.rotate(item, by: -1) }
                .disabled(locked)
            Divider()
        }
        Button(stage.arrangement.isFree ? "Send Backward" : "Move Left") { stage.moveItem(item.id, by: -1) }
            .disabled(locked || !stage.canMoveItem(item.id, by: -1))
        Button(stage.arrangement.isFree ? "Bring Forward" : "Move Right") { stage.moveItem(item.id, by: 1) }
            .disabled(locked || !stage.canMoveItem(item.id, by: 1))
        Divider()
        Button("Remove from Stage") { stage.remove(item) }
            .disabled(locked)
    }
}

/// A window's "Show Mouse Pointer" tick, which follows the source so the menu shows how it stands.
private struct StagePointerToggle: View {
    @ObservedObject var source: StageWindowSource

    var body: some View {
        Toggle("Show Mouse Pointer", isOn: $source.showsPointer)
    }
}

/// What can be added to the Stage: a Mac window, a camera, or a phone's slot.
struct StageAddItems: View {
    @ObservedObject var stage: StageController
    @ObservedObject var store: SlotStore

    var body: some View {
        Button("Mac Window…") { stage.addWindow() }
        Menu("Camera") {
            let devices = stage.cameraDevices
            if devices.isEmpty {
                Button("No cameras found") {}
                    .disabled(true)
            }
            ForEach(devices, id: \.uniqueID) { device in
                Button(stage.cameraDisplayName(device)) { stage.addCamera(device) }
            }
            if !devices.isEmpty {
                Divider()
                Menu("Rename") {
                    ForEach(devices, id: \.uniqueID) { device in
                        Button(stage.cameraDisplayName(device)) { stage.promptRenameCamera(device) }
                    }
                }
            }
        }
        let offStage = store.slots.filter { !$0.showsOnStage }
        if !offStage.isEmpty {
            Menu("Phone Slot") {
                ForEach(offStage) { slot in
                    Button(slot.name) { stage.addPhone(slot) }
                }
            }
        }
    }
}

// MARK: - Pictures on the Stage

/// What one item shows: a phone, a window or a camera, or a placeholder saying what's missing.
private struct StageItemContent: View {
    @ObservedObject var stage: StageController
    let entry: StageController.PlacedItem

    var body: some View {
        let item = entry.item
        switch item.kind {
        case .phone:
            if entry.hasPicture, let slot = stage.slot(for: item) {
                StagePhone(slot: slot)
            } else {
                StagePlaceholder(systemImage: "iphone", title: item.displayName, detail: "Waiting for a phone to mirror to it")
            }
        case .window:
            if let source = stage.windowSource(for: item) {
                StageWindowTile(source: source, stage: stage, item: item)
            } else if let remembered = stage.remembered(for: item) {
                if MacWindowCatalog.hasAccess {
                    StagePlaceholder(
                        systemImage: "macwindow",
                        title: item.displayName,
                        detail: "Looking for this window. When \(remembered.programName ?? remembered.program) has one like it open, it comes back here by itself.",
                        buttonTitle: "Choose Window…",
                        action: { stage.chooseWindow(for: item) }
                    )
                } else {
                    StagePlaceholder(
                        systemImage: "macwindow",
                        title: item.displayName,
                        detail: "To bring this window back after a restart, Mirror Wall needs Screen Recording access. macOS may ask again after Mirror Wall updates.",
                        buttonTitle: "Allow Access…",
                        action: { stage.requestWindowAccess() },
                        secondaryTitle: "Choose Window…",
                        secondaryAction: { stage.chooseWindow(for: item) }
                    )
                }
            } else {
                StagePlaceholder(systemImage: "macwindow", title: item.displayName, detail: "Choose the window to show here.", buttonTitle: "Choose Window…", action: {
                    stage.chooseWindow(for: item)
                })
            }
        case .camera:
            if let source = stage.cameraSource(for: item) {
                StageCameraTile(source: source, item: item)
            } else {
                StagePlaceholder(systemImage: "video", title: item.displayName, detail: "Starting…")
            }
        }
    }
}

/// A Mac window's picture, or why there isn't one.
private struct StageWindowTile: View {
    @ObservedObject var source: StageWindowSource
    let stage: StageController
    let item: StageItem

    var body: some View {
        if case .stopped(let reason) = source.status {
            StagePlaceholder(systemImage: "macwindow", title: item.displayName, detail: reason, buttonTitle: "Choose Another Window…", action: {
                stage.chooseWindow(for: item)
            })
        } else {
            ZStack(alignment: .bottom) {
                StageSurfaceView(relay: source.relay, turns: item.quarterTurns)
                    .background(Color.black)
                // macOS doesn't draw a minimized (or hidden) window, so its picture stops; this says why.
                if source.onScreen == false {
                    Text("Minimized or hidden. Restore it to update.")
                        .font(.system(size: 13, weight: .semibold))
                        .foregroundStyle(.white)
                        .multilineTextAlignment(.center)
                        .padding(.horizontal, 12)
                        .padding(.vertical, 7)
                        .background(Color.black.opacity(0.8), in: RoundedRectangle(cornerRadius: 8, style: .continuous))
                        .padding(12)
                        .allowsHitTesting(false)
                }
            }
            .clipShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
        }
    }
}

/// A camera's picture, or why there isn't one.
private struct StageCameraTile: View {
    @ObservedObject var source: StageCameraSource
    let item: StageItem

    var body: some View {
        switch source.status {
        case .live:
            StageCameraPreview(session: source.session, turns: item.quarterTurns)
                .background(Color.black)
        case .starting:
            StagePlaceholder(systemImage: "video", title: item.displayName, detail: "Starting the camera…")
        case .noPermission:
            StagePlaceholder(systemImage: "video.slash", title: item.displayName, detail: "Camera access is off for Mirror Wall. Turn it on in System Settings › Privacy & Security › Camera.", buttonTitle: "Open Camera Settings", action: {
                if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_Camera") {
                    NSWorkspace.shared.open(url)
                }
            })
        case .notFound:
            StagePlaceholder(systemImage: "video.slash", title: item.displayName, detail: "This camera isn't plugged in, or another app has it.")
        }
    }
}

/// A dashed box standing where a picture will be, saying why it isn't there yet.
private struct StagePlaceholder: View {
    @CurrentTheme private var theme
    let systemImage: String
    let title: String
    let detail: String
    var buttonTitle: String?
    var action: (() -> Void)?
    var secondaryTitle: String?
    var secondaryAction: (() -> Void)?

    init(systemImage: String, title: String, detail: String, buttonTitle: String? = nil, action: (() -> Void)? = nil, secondaryTitle: String? = nil, secondaryAction: (() -> Void)? = nil) {
        self.systemImage = systemImage
        self.title = title
        self.detail = detail
        self.buttonTitle = buttonTitle
        self.action = action
        self.secondaryTitle = secondaryTitle
        self.secondaryAction = secondaryAction
    }

    var body: some View {
        VStack(spacing: 8) {
            Image(systemName: systemImage)
                .font(.system(size: 26))
            Text(title)
                .font(theme.font(15, .semibold))
                .lineLimit(2)
            Text(detail)
                .font(theme.font(12))
                .opacity(0.7)
                .multilineTextAlignment(.center)
            if let buttonTitle, let action {
                Button(buttonTitle, action: action)
            }
            if let secondaryTitle, let secondaryAction {
                Button(secondaryTitle, action: secondaryAction)
            }
        }
        .foregroundStyle(.white)
        .padding(14)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .minimumScaleFactor(0.5)
        .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(theme.panel.opacity(0.55)))
        .overlay(
            RoundedRectangle(cornerRadius: 12, style: .continuous)
                .strokeBorder(.white.opacity(0.22), style: StrokeStyle(lineWidth: 1, dash: [6, 5]))
        )
    }
}

// MARK: - Editing the layout

/// The coordinate space of the Stage's picture area, which dragging is measured in (a picture
/// being dragged moves, so its own coordinates wouldn't hold still).
private let stageEditSpace = "stageEditArea"

/// Over the pictures while editing: an outline on each, to drag it, and handles to resize the one
/// that's selected.
private struct StageEditLayer: View {
    @ObservedObject var stage: StageController
    let placed: [StageController.PlacedItem]
    let area: CGSize

    var body: some View {
        ZStack(alignment: .topLeading) {
            Color.clear
                .contentShape(Rectangle())
                .onTapGesture { stage.select(nil) }
            ForEach(placed) { entry in
                StageEditItem(stage: stage, entry: entry, area: area, others: placed.filter { $0.id != entry.id }.map(\.rect))
            }
        }
        .frame(width: area.width, height: area.height, alignment: .topLeading)
        .coordinateSpace(.named(stageEditSpace))
    }
}

private struct StageEditItem: View {
    @ObservedObject var stage: StageController
    let entry: StageController.PlacedItem
    let area: CGSize
    /// Where the other pictures are, for lining this one up with them.
    let others: [StageRect]
    @State private var moveStart: StageRect?
    @State private var resizeStart: StageRect?

    /// The dot drawn at each corner, and the square inside the corner that grabs it: big, and
    /// inside the picture, so one click is enough.
    private let handleSize: CGFloat = 14
    private let grabSize: CGFloat = 34

    var body: some View {
        let selected = stage.selectedID == entry.id
        Rectangle()
            .fill(Color.white.opacity(0.001))
            .frame(width: entry.rect.width, height: entry.rect.height)
            .overlay(
                Rectangle().strokeBorder(
                    selected ? Color.accentColor : Color.white.opacity(0.6),
                    style: StrokeStyle(lineWidth: selected ? 2 : 1, dash: selected ? [] : [6, 4])
                )
            )
            .overlay(alignment: .topLeading) {
                Text(entry.item.chipName)
                    .font(.system(size: 11, weight: .semibold))
                    .lineLimit(1)
                    .foregroundStyle(.white)
                    .padding(.horizontal, 7)
                    .padding(.vertical, 2)
                    .background(Color.black.opacity(0.65), in: Capsule())
                    .padding(6)
                    .allowsHitTesting(false)
            }
            .overlay(alignment: .topLeading) { handle(.topLeft, selected: selected) }
            .overlay(alignment: .topTrailing) { handle(.topRight, selected: selected) }
            .overlay(alignment: .bottomLeading) { handle(.bottomLeft, selected: selected) }
            .overlay(alignment: .bottomTrailing) { handle(.bottomRight, selected: selected) }
            .contentShape(Rectangle())
            .onTapGesture { stage.select(entry.id) }
            .gesture(moveGesture)
            .contextMenu { StageItemMenuItems(stage: stage, item: entry.item) }
            .offset(x: entry.rect.x, y: entry.rect.y)
    }

    private var bounds: StageRect {
        StageRect(x: 0, y: 0, width: area.width, height: area.height)
    }

    private func handle(_ corner: StageCorner, selected: Bool) -> some View {
        let alignment: Alignment
        switch corner {
        case .topLeft: alignment = .topLeading
        case .topRight: alignment = .topTrailing
        case .bottomLeft: alignment = .bottomLeading
        case .bottomRight: alignment = .bottomTrailing
        }
        return ZStack(alignment: alignment) {
            Color.white.opacity(0.001)
            Circle()
                .fill(selected ? Color.accentColor : Color.white)
                .overlay(Circle().strokeBorder(selected ? Color.white : Color.black.opacity(0.5), lineWidth: 2))
                .frame(width: handleSize, height: handleSize)
                .offset(x: corner.isLeft ? -handleSize / 3 : handleSize / 3, y: corner.isTop ? -handleSize / 3 : handleSize / 3)
        }
        .frame(width: grabSize, height: grabSize)
        .contentShape(Rectangle())
        .onHover { inside in
            if inside { NSCursor.crosshair.push() } else { NSCursor.pop() }
        }
        .highPriorityGesture(resizeGesture(corner))
    }

    private var moveGesture: some Gesture {
        DragGesture(minimumDistance: 3, coordinateSpace: .named(stageEditSpace))
            .onChanged { value in
                if moveStart == nil {
                    stage.select(entry.id)
                    stage.beginFreeArrangement(area: area)
                    moveStart = entry.rect
                }
                guard let start = moveStart else { return }
                var moved = start.offsetBy(dx: value.translation.width, dy: value.translation.height).clamped(inside: bounds)
                // Edges and middles line up with the Stage's and the other pictures', when close.
                var xTargets: [Double] = [0, bounds.midX, bounds.maxX]
                var yTargets: [Double] = [0, bounds.midY, bounds.maxY]
                for other in others {
                    xTargets += [other.x, other.midX, other.maxX]
                    yTargets += [other.y, other.midY, other.maxY]
                }
                let snap = stageSnapOffset(for: moved, xTargets: xTargets, yTargets: yTargets, threshold: 8)
                moved = moved.offsetBy(dx: snap.dx, dy: snap.dy).clamped(inside: bounds)
                stage.setPicture(entry.id, rect: moved, area: area)
            }
            .onEnded { _ in
                moveStart = nil
                stage.commitChange()
            }
    }

    private func resizeGesture(_ corner: StageCorner) -> some Gesture {
        DragGesture(minimumDistance: 1, coordinateSpace: .named(stageEditSpace))
            .onChanged { value in
                if resizeStart == nil {
                    stage.select(entry.id)
                    stage.beginFreeArrangement(area: area)
                    resizeStart = entry.rect
                }
                guard let start = resizeStart else { return }
                let resized = start.resizing(corner: corner, dx: value.translation.width, dy: value.translation.height, minWidth: 60, bounds: bounds)
                stage.setPicture(entry.id, rect: resized, area: area)
            }
            .onEnded { _ in
                resizeStart = nil
                stage.commitChange()
            }
    }
}

// MARK: - Empty state and caption

/// The Stage before anything is on it: how to connect a phone, slot by slot, and what else can go
/// on it. The meeting may see this, so it reads as a friendly "about to start" screen.
private struct StageEmptyState: View {
    @CurrentTheme private var theme
    let slots: [Slot]

    var body: some View {
        VStack(spacing: 18) {
            VStack(spacing: 6) {
                Text("Ready for phones")
                    .font(theme.font(28, .bold))
                Text(SlotStore.StagePhones.current == .all
                     ? "Each phone appears here as it connects. Move the mouse and use Add to put a Mac window or a camera next to them."
                     : "Phones appear here once you add them: move the mouse, then click a phone's chip or use Add, which also puts a Mac window or a camera here.")
                    .font(theme.font(15))
                    .opacity(0.7)
                    .multilineTextAlignment(.center)
            }
            VStack(alignment: .leading, spacing: 10) {
                ForEach(slots) { slot in
                    HStack(alignment: .firstTextBaseline, spacing: 10) {
                        Circle().fill(theme.statusColor(slot)).frame(width: 8, height: 8)
                        VStack(alignment: .leading, spacing: 2) {
                            Text(slot.name).font(theme.font(14, .semibold))
                            Text("iPhone: Control Center › Screen Mirroring › “\(slot.name)”   ·   Android: Mirror Wall Cast")
                                .font(theme.font(12))
                                .opacity(0.65)
                        }
                    }
                }
            }
            .padding(16)
            .background(RoundedRectangle(cornerRadius: 12, style: .continuous).fill(theme.panel.opacity(0.45)))
        }
        .foregroundStyle(.white)
        .padding()
    }
}

/// The strip along the stage's bottom: "Live demo · Demo iPhone & Scanner", by slot name.
private struct StageCaption: View {
    @CurrentTheme private var theme
    let phones: [Slot]
    let height: CGFloat

    var body: some View {
        HStack(spacing: height * 0.3) {
            RoundedRectangle(cornerRadius: 2)
                .fill(theme.red)
                .frame(width: 4, height: height * 0.5)
            Text("Live demo")
                .font(theme.font(height * 0.36, .bold))
            if !names.isEmpty {
                Text("· \(names)")
                    .font(theme.font(height * 0.36))
                    .opacity(0.75)
                    .lineLimit(1)
                    .truncationMode(.tail)
            }
            Spacer(minLength: height)
        }
        .foregroundStyle(.white)
        .padding(.horizontal, height * 0.5)
        .frame(maxHeight: .infinity)
        .background(.black.opacity(0.18))
    }

    private var names: String {
        phones.map(\.name).formatted(.list(type: .and))
    }
}

/// One phone on the stage: its picture, in its phone frame when the slot has one on.
private struct StagePhone: View {
    @ObservedObject var slot: Slot

    var body: some View {
        let shape = slot.videoSize.flatMap { $0.width > 0 && $0.height > 0 ? $0 : nil } ?? CGSize(width: 9, height: 19.5)
        if slot.drawsBezel {
            PhoneBezel(geometry: slot.bezel(for: shape), picture: shape) { picture }
        } else {
            GeometryReader { proxy in
                picture.clipShape(RoundedRectangle(cornerRadius: min(proxy.size.width, proxy.size.height) * 0.04, style: .continuous))
            }
        }
    }

    private var picture: some View {
        ZStack {
            Color.black
            VideoLayerView(renderer: slot.renderer, isShowing: slot.showsPicture)
        }
    }
}

// MARK: - Menus

/// Observe the Stage here so the View menu updates when a scene is locked or unlocked.
private struct StageLayoutMenu: View {
    let title: String
    @ObservedObject var stage: StageController

    var body: some View {
        Menu(title) { StageLayoutItems(stage: stage) }
            .disabled(stage.isLocked || stage.isOnStandby)
            .help(stage.isOnStandby ? "End standby first" : "")
    }
}

private struct StageAddMenu: View {
    @ObservedObject var stage: StageController
    let store: SlotStore

    var body: some View {
        Menu("Add to Stage") { StageAddItems(stage: stage, store: store) }
            .disabled(stage.isLocked || stage.isOnStandby)
            .help(stage.isOnStandby ? "End standby first" : "")
    }
}

/// The Stage's layouts: the automatic ones, free placement, your saved layouts and how to save
/// them, ticked for the one in use. For the View menu, the Layout button and the Stage's own menu.
struct StageLayoutItems: View {
    @ObservedObject var stage: StageController

    var body: some View {
        ForEach(StageLayout.allCases) { layout in
            Toggle(layout.title, isOn: Binding(
                get: { stage.arrangement.automatic == layout },
                set: { _ in stage.setAutomatic(layout) }
            ))
        }
        Toggle("Free (Drag to Arrange)", isOn: Binding(
            get: { stage.arrangement.isFree },
            set: { _ in stage.makeFree() }
        ))
    }
}

/// The scenes, ticked for the one showing, and making, renaming and deleting them. For the
/// Scenes button, the View menu and the Stage's own menu.
struct StageSceneItems: View {
    @ObservedObject var stage: StageController

    var body: some View {
        ForEach(stage.savedLayouts) { scene in
            Toggle(scene.name, isOn: Binding(
                get: { stage.currentLayoutID == scene.id },
                set: { _ in stage.apply(scene) }
            ))
        }
        if !stage.savedLayouts.isEmpty { Divider() }
        StageSceneManagementItems(stage: stage, newTitle: stage.savedLayouts.isEmpty ? "Make a Scene of This Setup…" : "New Scene…")
    }
}

private struct StageSceneManagementItems: View {
    @ObservedObject var stage: StageController
    var newTitle = "New Scene…"

    var body: some View {
        Button(newTitle) { stage.promptNewScene() }
        if let current = stage.currentLayout {
            Button("Rename “\(current.name)”…") { stage.promptRename() }
            Button("Move “\(current.name)” Left") { stage.moveCurrentScene(by: -1) }
                .disabled(stage.savedLayouts.first?.id == current.id)
            Button("Move “\(current.name)” Right") { stage.moveCurrentScene(by: 1) }
                .disabled(stage.savedLayouts.last?.id == current.id)
            Button("Delete “\(current.name)”…") { stage.promptDelete() }
        }
        Divider()
        Button("Import Scenes…") { stage.importScenes() }
        Button("Export Scenes…") { stage.exportScenes() }
            .disabled(stage.savedLayouts.isEmpty && stage.arrangement.items.isEmpty)
    }
}

/// The scene selector in the control bar: a button per scene, lit for the one showing.
private struct StageSceneButtons: View {
    @ObservedObject var stage: StageController
    /// In the controls' own window: one button per scene, laid out as part of the caller's rows.
    var wraps = false
    @CurrentTheme private var theme

    var body: some View {
        if wraps {
            buttons
        } else {
            HStack(spacing: 2) { buttons }
        }
    }

    @ViewBuilder private var buttons: some View {
        ForEach(stage.savedLayouts) { scene in
            let current = stage.currentLayoutID == scene.id
            let name = StageSceneLabel(scene: scene, current: current, changed: current && stage.differsFromLockedScene)
            Button { stage.apply(scene) } label: {
                name
                .font(theme.font(12, .semibold))
                .foregroundStyle(current ? Color.black : Color.white.opacity(0.85))
                .padding(.horizontal, 10)
                .frame(height: 28)
                .background(RoundedRectangle(cornerRadius: 8, style: .continuous).fill(current ? Color.white : Color.white.opacity(0.08)))
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .hoverLabel(name.tooltip)
        }
    }
}

/// A tick for each slot, to choose which phones appear on the stage.
struct StageSlotItems: View {
    @ObservedObject var store: SlotStore

    var body: some View {
        ForEach(store.slots) { slot in
            StageSlotToggle(slot: slot, store: store)
        }
    }
}

private struct StageSlotToggle: View {
    @ObservedObject var slot: Slot
    let store: SlotStore

    var body: some View {
        Toggle(slot.phoneName.map { "\(slot.name) (\($0))" } ?? slot.name, isOn: Binding(
            get: { slot.showsOnStage },
            set: { store.setShowsOnStage(slot, on: $0) }
        ))
    }
}

/// View › Show Stage, View › Stage Layout, View › Add to Stage and View › Phones on Stage.
struct StageCommands: Commands {
    @ObservedObject var store: SlotStore

    var body: some Commands {
        CommandGroup(after: .toolbar) {
            Divider()
            Button("Show Stage") { store.showStage() }
                .keyboardShortcut("1")
            StageStandbyToggle(stage: store.stage, store: store)
                .keyboardShortcut("1", modifiers: [.command, .shift])
            StagePresenterToggle(stage: store.stage, store: store)
            StageLayoutMenu(title: "Stage Layout", stage: store.stage)
            Menu("Stage Scenes") {
                StageSceneItems(stage: store.stage)
            }
            StageAddMenu(stage: store.stage, store: store)
            Menu("Phones on Stage") {
                StageSlotItems(store: store)
            }
        }
    }
}

// MARK: - Background

/// What's behind the pictures: the scene's background, or the Stage's, or plain black.
private struct StageBackdrop: View {
    @ObservedObject var stage: StageController
    let size: CGSize
    @CurrentTheme private var theme

    var body: some View {
        let background = stage.background
        ZStack {
            background?.color.flatMap(Color.init(stageHex:)) ?? theme.stageBackground
            if let name = background?.image, let image = stage.backgroundImage(named: name) {
                Image(nsImage: image)
                    .resizable()
                    .scaledToFill()
                    .frame(width: size.width, height: size.height)
                    .clipped()
            }
        }
        .frame(width: size.width, height: size.height)
        .allowsHitTesting(false)
    }
}

extension Color {
    /// A color from "#RRGGBB"; nil for anything else.
    init?(stageHex hex: String) {
        guard let parts = stageColorComponents(hex: hex) else { return nil }
        self.init(.sRGB, red: parts.red, green: parts.green, blue: parts.blue)
    }
}

/// The background choices: for the scene showing, and for every scene without its own.
struct StageBackgroundItems: View {
    @ObservedObject var stage: StageController

    var body: some View {
        if let current = stage.currentLayout {
            Section("“\(current.name)” only") {
                Toggle("Same as Other Scenes", isOn: Binding(
                    get: { !stage.sceneHasOwnBackground },
                    set: { _ in stage.setSceneBackground(nil) }
                ))
                StageBackgroundChoices(stage: stage, current: stage.arrangement.background) { stage.setSceneBackground($0) }
            }
            Divider()
            Menu("Other Scenes") {
                StageDefaultBackgroundItems(stage: stage)
            }
        } else {
            StageDefaultBackgroundItems(stage: stage)
        }
    }
}

private struct StageDefaultBackgroundItems: View {
    @ObservedObject var stage: StageController

    var body: some View {
        Toggle("Plain Black", isOn: Binding(
            get: { stage.defaultBackground == nil },
            set: { _ in stage.setDefaultBackground(nil) }
        ))
        StageBackgroundChoices(stage: stage, current: stage.defaultBackground) { stage.setDefaultBackground($0) }
    }
}

/// A color (a few ready-made, or any) or a picture.
private struct StageBackgroundChoices: View {
    let stage: StageController
    let current: StageBackground?
    let choose: (StageBackground?) -> Void

    private struct Swatch: Identifiable {
        let name: String
        let hex: String
        var id: String { hex }
    }

    private static let colors = [
        Swatch(name: "Black", hex: "#000000"),
        Swatch(name: "Charcoal", hex: "#1C1C1E"),
        Swatch(name: "Slate", hex: "#2E3440"),
        Swatch(name: "Navy", hex: "#0B1F3A"),
        Swatch(name: "Green Screen", hex: "#00B140"),
        Swatch(name: "White", hex: "#FFFFFF"),
    ]

    var body: some View {
        Menu("Color") {
            ForEach(Self.colors) { color in
                Toggle(color.name, isOn: Binding(
                    get: { current?.image == nil && current?.color == color.hex },
                    set: { _ in choose(StageBackground(color: color.hex)) }
                ))
            }
            Divider()
            Button("Other Color…") {
                StageColorPicker.shared.pick(initial: current?.color) { hex in choose(StageBackground(color: hex)) }
            }
        }
        StageBuiltInBackgroundMenu(current: current?.image) { choose(StageBackground(image: $0)) }
        Toggle("Picture…", isOn: Binding(
            get: { current?.image != nil && !StageBuiltInBackgrounds.isBuiltIn(current?.image) },
            set: { _ in
                if let picture = stage.chooseBackgroundPicture() { choose(picture) }
            }
        ))
    }
}

struct StageBuiltInBackgroundMenu: View {
    let current: String?
    let choose: (String) -> Void

    var body: some View {
        Menu("Built-In") {
            ForEach(StageBuiltInBackgrounds.choices, id: \.image) { choice in
                Toggle(choice.name, isOn: Binding(
                    get: { current == choice.image },
                    set: { _ in choose(choice.image) }
                ))
            }
        }
    }
}

/// macOS's color panel, handing each color picked to whoever asked last.
@MainActor
final class StageColorPicker: NSObject {
    static let shared = StageColorPicker()
    private var apply: ((String) -> Void)?

    func pick(initial: String?, apply: @escaping (String) -> Void) {
        let panel = NSColorPanel.shared
        // Set before taking over the panel, so it doesn't count as a pick.
        self.apply = nil
        panel.showsAlpha = false
        if let initial, let parts = stageColorComponents(hex: initial) {
            panel.color = NSColor(srgbRed: parts.red, green: parts.green, blue: parts.blue, alpha: 1)
        }
        self.apply = apply
        panel.setTarget(self)
        panel.setAction(#selector(colorChanged(_:)))
        panel.isContinuous = true
        NSApp.activate(ignoringOtherApps: true)
        panel.orderFront(nil)
    }

    @objc private func colorChanged(_ sender: NSColorPanel) {
        guard let color = sender.color.usingColorSpace(.sRGB) else { return }
        apply?(stageHexColor(red: Double(color.redComponent), green: Double(color.greenComponent), blue: Double(color.blueComponent)))
    }
}

// MARK: - Title bar

/// The strip along the Stage's top, where a title bar would be: double-click it to fill the
/// screen (or go back), drag it to move the window.
struct StageTitleBarArea: NSViewRepresentable {
    func makeNSView(context: Context) -> NSView { TitleBarView() }
    func updateNSView(_ nsView: NSView, context: Context) {}

    final class TitleBarView: NSView {
        override func mouseDown(with event: NSEvent) {
            if event.clickCount == 2 {
                window?.zoom(nil)
            } else {
                window?.performDrag(with: event)
            }
        }
    }
}
