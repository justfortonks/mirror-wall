import AppKit
import AVFoundation
import MirrorCore
import SwiftUI

/// The wall: a status strip, then a tile per phone that's mirroring, sized so they all fit the
/// window, and beside them a narrow Free slots column for slots with no phone. With no phone
/// mirroring, or with Settings › Wall & Stage › "Keep empty slots in the wall", every slot is a tile.
struct ContentView: View {
    @EnvironmentObject private var store: SlotStore
    /// Redraws the wall when any slot changes, so a slot moves between the wall and the Free
    /// slots column as its phone comes and goes.
    @StateObject private var watch = SlotsWatch()
    @State private var focusedSlotID: Int?
    @AppStorage(SlotStore.emptySlotsInWallKey) private var emptySlotsInWall = false

    var body: some View {
        Group {
            if store.uxplayURL == nil {
                SetupView()
            } else {
                VStack(spacing: 0) {
                    WallStatusStrip(store: store, watch: watch)
                    Divider()
                    wall
                }
            }
        }
        .frame(minWidth: 560, minHeight: 420)
        .background(Color(nsColor: .windowBackgroundColor))
        // The wall is a video surface, like the Stage: dark in light mode too.
        .preferredColorScheme(.dark)
        .onAppear { watch.attach(store) }
        .toolbar {
            ToolbarItem {
                Button {
                    store.addSlot()
                } label: {
                    Label("Add Slot", systemImage: "plus")
                        .labelStyle(.titleAndIcon)
                }
                .disabled(!store.canAddSlot || store.uxplayURL == nil)
                .help("Add a slot another phone can mirror to")
            }
            ToolbarItem {
                Menu {
                    SavedFilesItems(store: store)
                } label: {
                    Label("Saved Files", systemImage: "folder")
                        .labelStyle(.titleAndIcon)
                }
                .help("Open the folder screenshots, recordings or logs are saved to")
            }
            ToolbarItem {
                SettingsLink {
                    Label("Settings", systemImage: "gearshape")
                        .labelStyle(.titleAndIcon)
                }
                .help("Settings: who can mirror, standby pictures, the Stage, OBS and updates")
            }
        }
    }

    /// The focused slot, if it still exists.
    private var focusedSlot: Slot? {
        focusedSlotID.flatMap { id in store.slots.first { $0.id == id } }
    }

    /// Which slots are tiles and which wait in the Free slots column.
    private var placement: (wall: [Slot], free: [Slot]) {
        if let focused = focusedSlot { return ([focused], []) }
        let onWall = store.slots.filter(\.hasPhone)
        let free = store.slots.filter { !$0.hasPhone }
        // With no phone mirroring the wall would be empty, so every slot stays a tile.
        if emptySlotsInWall || onWall.isEmpty || free.isEmpty { return (store.slots, []) }
        return (onWall, free)
    }

    private var wall: some View {
        GeometryReader { geometry in
            let placed = placement
            let onWall = placed.wall
            let free = placed.free
            let railWidth: CGFloat = free.isEmpty ? 0 : FreeSlotsRail.width + 16
            let fit = WallFit.best(
                count: onWall.count,
                width: Double(geometry.size.width - 32 - railWidth),
                height: Double(geometry.size.height - 32),
                footer: Double(SlotTile.footerHeight)
            )
            HStack(alignment: .top, spacing: 16) {
                ScrollView {
                    LazyVGrid(
                        columns: Array(repeating: GridItem(.flexible(), spacing: 16, alignment: .top), count: fit.columns),
                        spacing: 16
                    ) {
                        ForEach(onWall) { slot in
                            SlotTile(
                                slot: slot,
                                isFocused: focusedSlot != nil,
                                maxVideoHeight: CGFloat(fit.pictureHeight)
                            ) {
                                focusedSlotID = focusedSlot == nil ? slot.id : nil
                            }
                        }
                    }
                    .padding(.vertical, 16)
                    // Fills the space, so right-clicking anywhere between or below the tiles offers
                    // a new slot. Tiles keep their own menus.
                    .frame(maxWidth: .infinity, minHeight: geometry.size.height, alignment: .top)
                    .contentShape(Rectangle())
                    .contextMenu { wallMenu }
                }
                if !free.isEmpty {
                    FreeSlotsRail(store: store, slots: free)
                        .padding(.vertical, 16)
                }
            }
            .padding(.horizontal, 16)
        }
    }

    @ViewBuilder private var wallMenu: some View {
        Button("Add Slot") { store.addSlot() }
            .disabled(!store.canAddSlot)
        Button("Open Stage") { store.showStage() }
        WindowFeedItems(feeds: .shared)
        Divider()
        SavedFilesItems(store: store)
    }
}

/// Opens the screenshots, recordings or logs folder in Finder: for the toolbar, the wall's
/// right-click menu and the menu bar icon.
struct SavedFilesItems: View {
    let store: SlotStore

    var body: some View {
        Button("Open Screenshots Folder") { Screenshots.showInFinder() }
        Button("Open Recordings Folder") { store.showRecordings() }
        Button("Open Logs Folder") { SaveFolders.showLogsInFinder() }
        Button("Collect Logs…") { store.collectLogs() }
    }
}

/// Shown when uxplay can't be found.
struct SetupView: View {
    @EnvironmentObject private var store: SlotStore

    var body: some View {
        VStack(spacing: 14) {
            Image(systemName: "rectangle.on.rectangle.slash")
                .font(.system(size: 40))
                .foregroundStyle(.secondary)
            Text("Mirror Wall needs uxplay")
                .font(.title2.bold())
            Text("It looks in /opt/homebrew/bin, /usr/local/bin and the casting app folder. Point it at the uxplay you built.")
                .multilineTextAlignment(.center)
                .foregroundStyle(.secondary)
                .frame(maxWidth: 380)
            Button("Choose uxplay…") { store.chooseUxPlay() }
                .keyboardShortcut(.defaultAction)
        }
        .padding(40)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}

struct SlotTile: View {
    @EnvironmentObject private var store: SlotStore
    @ObservedObject var slot: Slot
    let isFocused: Bool
    /// Keeps the picture within the window: the wall sizes tiles so they all fit.
    var maxVideoHeight: CGFloat? = nil
    let toggleFocus: () -> Void

    /// Room the footer takes under the picture, for sizing the wall.
    static let footerHeight: CGFloat = 52

    @State private var showingLog = false
    @State private var renaming = false
    @State private var newName = ""
    @State private var hovering = false
    @AppStorage(StatsSetting.key) private var showStats = false
    @AppStorage(SlotStore.androidQRKey) private var showsAndroidQR = true

    var body: some View {
        VStack(spacing: 8) {
            framedPicture
                .onTapGesture(count: 2, perform: toggleFocus)
                .onHover { hovering = $0 }
                .frame(maxHeight: maxVideoHeight ?? .infinity)

            footer
        }
        .contextMenu { menuItems }
        .slotDialogs(slot: slot, showingLog: $showingLog, renaming: $renaming, newName: $newName)
    }

    private var menuItems: some View {
        SlotMenuItems(store: store, slot: slot, focus: (isFocused: isFocused, toggle: toggleFocus), showLog: { showingLog = true }, rename: {
            newName = slot.name
            renaming = true
        })
    }

    /// The picture and what goes over it, in a phone frame when the slot has one.
    @ViewBuilder
    private var framedPicture: some View {
        let recording = slot.recordingSince != nil && showsPicture
        let picture = ZStack {
            if !showsPicture, case .image(let fileName) = store.standby(for: slot) {
                // Shown as the slot's own window shows it; the footer still gives the status.
                StandbyImage(fileName: fileName)
            }
            VideoLayerView(renderer: slot.renderer, isShowing: showsPicture)
            if !showsPicture {
                if !hasStandbyImage { placeholder }
                // Only here, on the wall: never in the slot's own window, on the Stage or in the OBS feed.
                if showsAndroidQR, slot.state == .waiting || slot.state == .disconnected {
                    AndroidQRCode(slot: slot)
                }
            } else if slot.state == .paused {
                pausedBanner
            }
            if showStats {
                StatsOverlay(slot: slot, stats: slot.stats)
            }
        }
        .overlay(alignment: .topTrailing) { popOutButton }
        .overlay(alignment: .top) {
            // On the wall only: recordings, the Stage, own windows and OBS never show it.
            if recording { RecordingBadge(slot: slot).padding(8) }
        }
        if slot.drawsBezel {
            PhoneBezel(geometry: slot.bezel(for: pictureShape), picture: pictureShape) {
                picture.background(Color.black)
            }
        } else {
            picture
                .aspectRatio(pictureShape.width / pictureShape.height, contentMode: .fit)
                .background(Color.black)
                .clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
                .overlay(
                    RoundedRectangle(cornerRadius: 12, style: .continuous)
                        .strokeBorder(recording ? AnyShapeStyle(Color.red) : AnyShapeStyle(.quaternary), lineWidth: recording ? 2 : 1)
                )
        }
    }

    private var pictureShape: CGSize {
        if let size = slot.videoSize, size.width > 0, size.height > 0 { return size }
        return CGSize(width: 9, height: 19.5) // a portrait iPhone until the first picture arrives
    }

    /// The last picture stays up while live or paused; a disconnected phone's stale frame is hidden.
    private var showsPicture: Bool {
        slot.showsPicture
    }

    private var hasStandbyImage: Bool {
        if case .image = store.standby(for: slot) { return true }
        return false
    }

    /// Opens the slot's own window, or closes it if open. Shows while the mouse is over the
    /// picture, in its top right corner, clear of Stats for Nerds in the top left.
    private var popOutButton: some View {
        let isOpen = store.poppedOutIDs.contains(slot.id)
        return Button {
            if isOpen { store.closeOwnWindow(slot) } else { store.openOwnWindow(slot) }
        } label: {
            Image(systemName: isOpen ? "arrow.down.left" : "arrow.up.right")
                .font(.system(size: 12, weight: .semibold))
                .foregroundStyle(.white)
                .frame(width: 26, height: 26)
                .background(.black.opacity(0.55), in: RoundedRectangle(cornerRadius: 7, style: .continuous))
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .padding(8)
        .opacity(hovering ? 1 : 0)
        .animation(.easeOut(duration: 0.12), value: hovering)
        .help(isOpen ? "Close this slot's own window" : "Open this slot in its own window, for OBS")
    }

    private var pausedBanner: some View {
        VStack {
            Spacer()
            Label("Screen off. Turn it on within about a minute, or an iPhone stops mirroring.", systemImage: "moon.fill")
                .font(.caption)
                .padding(8)
                .frame(maxWidth: .infinity)
                .background(.black.opacity(0.7))
                .foregroundStyle(.white)
        }
    }

    @ViewBuilder
    private var placeholder: some View {
        if slot.state == .waiting {
            WaitingMessage(slot: slot)
        } else {
            VStack(spacing: 10) {
                Image(systemName: placeholderIcon)
                    .font(.system(size: 28))
                Text(placeholderText)
                    .font(.callout)
                    .multilineTextAlignment(.center)
                DirectLinkPIN(slot: slot)
            }
            .foregroundStyle(.white.opacity(0.75))
            .padding()
        }
    }

    private var placeholderIcon: String {
        switch slot.state {
        case .failed: return "exclamationmark.triangle"
        case .stopped: return "pause.circle"
        case .disconnected: return "iphone.slash"
        default: return "iphone"
        }
    }

    private var placeholderText: String {
        switch slot.state {
        case .waiting: return "Waiting for a phone"
        case .live, .paused: return "Waiting for \(slot.phoneName ?? "the phone")'s picture…"
        case .connecting: return "Connecting to \(slot.phoneName ?? "the phone")…"
        case .disconnected:
            return "\(slot.phoneName ?? "The phone") stopped mirroring. To reconnect, pick “\(slot.name)” again in Screen Mirroring or Mirror Wall Cast."
        case .stopped: return "Stopped"
        case .failed(let message): return message
        }
    }

    private var footer: some View {
        VStack(alignment: .leading, spacing: 1) {
            HStack(spacing: 6) {
                StatusDot(slot: slot)
                Text(slot.name)
                    .font(.headline)
                    .lineLimit(1)
                if let feedName = slot.obsFeedName {
                    Image(systemName: "dot.radiowaves.left.and.right")
                        .foregroundStyle(.secondary)
                        .help("Sending to OBS: add a Syphon Client source and pick \"[Mirror Wall] \(feedName)\"")
                }
                Spacer(minLength: 4)
                HStack(spacing: 2) {
                    Button {
                        if slot.recordingSince == nil { slot.startRecording() } else { slot.stopRecording() }
                    } label: {
                        Image(systemName: slot.recordingSince == nil ? "record.circle" : "stop.circle.fill")
                            .foregroundStyle(slot.recordingSince == nil ? Color.secondary : Color.red)
                    }
                    .buttonStyle(TileButtonStyle(isOn: slot.recordingSince != nil))
                    .help(slot.recordingSince == nil
                        ? (showsPicture ? "Start recording to \(SaveFolders.recordings.lastPathComponent)" : "Record to \(SaveFolders.recordings.lastPathComponent) when a phone connects")
                        : "Stop recording")
                    Button {
                        slot.takeScreenshot()
                    } label: {
                        Image(systemName: "camera")
                    }
                    .buttonStyle(TileButtonStyle())
                    .disabled(!showsPicture)
                    .help("Save a screenshot to \(SaveFolders.screenshots.lastPathComponent)")
                    SlotMoreMenu { menuItems }
                }
            }
            HStack(spacing: 6) {
                // The phone's name gives way when space is short; the status never does.
                Text(slot.state == .disconnected ? "" : slot.phoneName ?? "")
                    .lineLimit(1)
                    .truncationMode(.tail)
                if slot.hasPhone {
                    ConnectionBadge(slot: slot)
                }
                Spacer(minLength: 4)
                TimelineView(.periodic(from: .now, by: 1)) { context in
                    HStack(spacing: 6) {
                        if let saved = slot.screenshotSavedAt, context.date.timeIntervalSince(saved) < 2 {
                            Text("Screenshot saved")
                        }
                        // The picture's REC badge shows a recording; the footer only speaks up
                        // when there's no picture to badge, or the recording isn't saving.
                        if let since = slot.recordingSince, !showsPicture || slot.recordingError != nil {
                            Text("\(slot.recordingError == nil ? "●" : "⚠︎") REC \(SlotTime.format(context.date.timeIntervalSince(since)))\(slot.recordingError == nil ? "" : " · not saving")")
                                .foregroundStyle(slot.recordingError == nil ? .red : .orange)
                                .help(slot.recordingError ?? "Recording to \(SaveFolders.recordings.path)")
                        }
                        SlotStatusText(slot: slot, now: context.date)
                    }
                    .lineLimit(1)
                    .fixedSize()
                }
            }
            .font(.caption)
            .foregroundStyle(.secondary)
            .padding(.leading, 14)
        }
        .frame(height: Self.footerHeight - 8, alignment: .top)
    }
}

/// The slot's own menu, in groups: viewing, capturing, the picture and how phones reach it,
/// the slot itself. App-wide items (the saved files folders, Stats for Nerds) live in the
/// toolbar and the menu bar's File and View menus.
struct SlotMenuItems: View {
    let store: SlotStore
    @ObservedObject var slot: Slot
    /// Whether the wall shows only this slot, and how to switch; nil in the Free slots column.
    var focus: (isFocused: Bool, toggle: () -> Void)?
    let showLog: () -> Void
    let rename: () -> Void

    var body: some View {
        if let focus {
            Button(focus.isFocused ? "Back to All Slots" : "Show Only This Slot", action: focus.toggle)
        }
        if store.poppedOutIDs.contains(slot.id) {
            Button("Close Own Window") { store.closeOwnWindow(slot) }
        } else {
            Button("Open in Own Window") { store.openOwnWindow(slot) }
        }
        Toggle("Show on Stage", isOn: Binding(
            get: { slot.showsOnStage },
            set: { store.setShowsOnStage(slot, on: $0) }
        ))
        Divider()
        Button("Take Screenshot") { slot.takeScreenshot() }
            .disabled(!slot.showsPicture)
        if slot.recordingSince == nil {
            // With no phone yet, recording starts when one connects.
            Button(slot.showsPicture ? "Start Recording" : "Record When a Phone Connects") { slot.startRecording() }
        } else {
            Button("Stop Recording") { slot.stopRecording() }
        }
        Divider()
        if SyphonFeed.isAvailable {
            Toggle("Send to OBS (Syphon)", isOn: Binding(
                get: { slot.sendsToOBS },
                set: { store.setOBSFeed(slot, on: $0) }
            ))
        }
        Menu("Bezel") {
            Toggle("On the Wall and Own Window", isOn: Binding(
                get: { slot.showsBezel },
                set: { store.setBezel(slot, on: $0) }
            ))
            if SyphonFeed.isAvailable {
                Toggle("In the OBS Feed", isOn: Binding(
                    get: { slot.framesOBSFeed },
                    set: { store.setFramesOBSFeed(slot, on: $0) }
                ))
                .disabled(!slot.sendsToOBS)
            }
        }
        Menu("Standby Picture") {
            let current = StandbyChoice(slot.config.standby)
            standbyItem("Same as All Slots (Settings)", .allSlots, current: current) { store.setStandby(slot, nil) }
            standbyItem("Waiting Message", .message, current: current) { store.setStandby(slot, .message) }
            standbyItem("Blank", .blank, current: current) { store.setStandby(slot, .blank) }
            // Always offered, so a slot with an image can switch to another one.
            standbyItem("Image…", .image, current: current) {
                // Once the menu has closed: a file chooser opened from inside it is unreliable.
                DispatchQueue.main.async { store.chooseStandbyImage(for: slot) }
            }
        }
        Menu("Connection") {
            Toggle(slot.wantsDirectLink ? "Direct Connection (PIN \(String(format: "%04d", store.directLinkPIN)))" : "Direct Connection (No Shared Network)", isOn: Binding(
                get: { slot.wantsDirectLink },
                set: { _ in
                    // Once the menu has closed, in case it has to explain AirPlay Receiver. Flips
                    // the slot's setting as it is then, not as the menu last drew it: a menu
                    // drawn before the setting changed would otherwise turn it on again.
                    DispatchQueue.main.async { store.setDirectLink(slot, on: !slot.wantsDirectLink) }
                }
            ))
            Button("Android Address…") {
                // Once the menu has closed: an alert opened from inside it is unreliable.
                DispatchQueue.main.async { store.showAndroidAddress(for: slot) }
            }
        }
        Divider()
        Button("Rename…", action: rename)
        Menu("Troubleshooting") {
            Button("Show Log", action: showLog)
            Button("Restart Receiver") { store.restart(slot) }
            Divider()
            Button("Open Logs Folder") { SaveFolders.showLogsInFinder() }
            Button("Collect Logs…") { store.collectLogs() }
        }
        Divider()
        Button("Remove Slot", role: .destructive) { store.remove(slot) }
    }

    /// A menu item with a tick when it's the current choice. Choosing it again runs it again
    /// (so Image… can pick a different image).
    private func standbyItem(_ title: String, _ choice: StandbyChoice, current: StandbyChoice, action: @escaping () -> Void) -> some View {
        Toggle(title, isOn: Binding(get: { choice == current }, set: { _ in action() }))
    }
}

extension View {
    /// The slot's log sheet and Rename alert, opened from its menu.
    func slotDialogs(slot: Slot, showingLog: Binding<Bool>, renaming: Binding<Bool>, newName: Binding<String>) -> some View {
        modifier(SlotDialogs(slot: slot, showingLog: showingLog, renaming: renaming, newName: newName))
    }
}

private struct SlotDialogs: ViewModifier {
    @EnvironmentObject private var store: SlotStore
    let slot: Slot
    @Binding var showingLog: Bool
    @Binding var renaming: Bool
    @Binding var newName: String

    func body(content: Content) -> some View {
        content
            .sheet(isPresented: $showingLog) { LogView(slot: slot, log: slot.log) }
            .alert("Rename slot", isPresented: $renaming) {
                TextField("Name", text: $newName)
                Button("Rename") { store.rename(slot, to: newName) }
                Button("Use the Mac's Name") { store.resetName(slot) }
                Button("Cancel", role: .cancel) {}
            } message: {
                Text("This is the name iPhones show in Screen Mirroring and Android phones in Mirror Wall Cast, up to \(SlotConfig.maxNameLength) characters. The slot restarts, so a phone mirroring to it will need to reconnect.")
            }
    }
}

struct LogView: View {
    let slot: Slot
    @ObservedObject var log: SlotLog
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("\(slot.name) log")
                .font(.headline)
            ScrollView {
                Text(log.lines.joined(separator: "\n"))
                    .font(.system(.caption, design: .monospaced))
                    .textSelection(.enabled)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
            .frame(minWidth: 560, minHeight: 320)
            HStack {
                Button("Copy") {
                    NSPasteboard.general.clearContents()
                    NSPasteboard.general.setString(log.lines.joined(separator: "\n"), forType: .string)
                }
                Spacer()
                Button("Done") { dismiss() }
                    .keyboardShortcut(.defaultAction)
            }
        }
        .padding()
    }
}

/// Shows a slot's picture through a display layer of its own, so the same slot can be on screen
/// in several places (its tile and its own window).
struct VideoLayerView: NSViewRepresentable {
    let renderer: H264Renderer
    var isShowing = true

    func makeNSView(context: Context) -> LayerHostView {
        let view = LayerHostView(renderer: renderer)
        view.isShowing = isShowing
        return view
    }

    func updateNSView(_ view: LayerHostView, context: Context) {
        view.isShowing = isShowing
    }

    static func dismantleNSView(_ view: LayerHostView, coordinator: ()) {
        view.detach()
    }

    final class LayerHostView: NSView {
        private let renderer: H264Renderer
        private let videoLayer: AVSampleBufferDisplayLayer

        init(renderer: H264Renderer) {
            self.renderer = renderer
            videoLayer = renderer.makeLayer()
            super.init(frame: .zero)
            let host = CALayer()
            host.addSublayer(videoLayer)
            layer = host
            wantsLayer = true
        }

        @available(*, unavailable)
        required init?(coder: NSCoder) { fatalError("not used") }

        /// Hidden while there's no current picture. When shown again (a phone reconnecting), the
        /// layer is re-laid out and given the latest picture, so it doesn't sit on a stale one.
        var isShowing = true {
            didSet {
                guard isShowing != oldValue else { return }
                CATransaction.begin()
                CATransaction.setDisableActions(true)
                videoLayer.isHidden = !isShowing
                videoLayer.frame = bounds
                CATransaction.commit()
                if isShowing { renderer.refresh(videoLayer) }
            }
        }

        func detach() {
            renderer.removeLayer(videoLayer)
        }

        // Let SwiftUI handle clicks (double-click to focus, context menu).
        override func hitTest(_ point: NSPoint) -> NSView? { nil }

        override func layout() {
            super.layout()
            CATransaction.begin()
            CATransaction.setDisableActions(true)
            videoLayer.frame = bounds
            CATransaction.commit()
        }
    }
}

/// The choices in a Standby Picture menu. `allSlots` only applies to a single slot.
enum StandbyChoice: Hashable {
    case allSlots, message, blank, image

    init(_ standby: StandbyPicture?) {
        switch standby {
        case nil: self = .allSlots
        case .message?: self = .message
        case .blank?: self = .blank
        case .image?: self = .image
        }
    }
}

/// A QR code for Android phones over an empty slot's tile on the wall, with the address under it:
/// scanning it in Mirror Wall Cast shares to this slot. It only says where the slot is; it adds no
/// security. Drawn by the wall's tile alone, so it never reaches a slot's own window, the Stage or
/// the OBS feed.
struct AndroidQRCode: View {
    @ObservedObject var slot: Slot
    @State private var image: NSImage?
    @State private var address = ""
    @State private var drawnFor = ""

    var body: some View {
        GeometryReader { proxy in
            // Left out when the tile is too small to scan from.
            let side = min(proxy.size.width * 0.55, proxy.size.height * 0.32, 170)
            if slot.androidProblem != nil || (image != nil && side >= 70) {
                VStack(spacing: 0) {
                    // Outside the dark backing, so it pushes the code down without darkening the tile above it.
                    Spacer(minLength: 0)
                    VStack(spacing: 4) {
                        if let problem = slot.androidProblem {
                            Text("Android phones can't connect\n\(problem)")
                                .font(.system(size: 10))
                                .multilineTextAlignment(.center)
                        } else if let image {
                            Image(nsImage: image)
                                .interpolation(.none)
                                .resizable()
                                .frame(width: side, height: side)
                                .clipShape(RoundedRectangle(cornerRadius: 6, style: .continuous))
                            Text("Android: scan with Mirror Wall Cast")
                                .font(.system(size: 10))
                            Text(address)
                                .font(.system(size: 10, design: .monospaced))
                        }
                    }
                    .foregroundStyle(.white)
                    .padding(.vertical, 5)
                    .padding(.horizontal, 8)
                    .background(.black.opacity(0.55), in: RoundedRectangle(cornerRadius: 8, style: .continuous))
                }
                .frame(maxWidth: .infinity)
                .padding(.bottom, 10)
            }
        }
        // Check every two seconds when Wi-Fi roams or a VPN changes. Redraw only for a new link.
        .task(id: slot.name) {
            while !Task.isCancelled {
                refresh()
                try? await Task.sleep(for: .seconds(2))
            }
        }
    }

    private func refresh() {
        let port = slot.config.castPort
        let hosts = ComputerAddress.ipv4()
        guard let first = hosts.first else {
            image = nil
            drawnFor = ""
            return
        }
        let link = ConnectLink.url(hosts: hosts, port: port, name: slot.name)
        guard link != drawnFor else { return }
        drawnFor = link
        address = "\(first):\(port)" + (hosts.count > 1 ? " (+\(hosts.count - 1) more)" : "")
        image = QRCodeImage.make(for: link)
    }
}
