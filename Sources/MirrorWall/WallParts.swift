import AppKit
import Combine
import MirrorCore
import SwiftUI

// The wall's pieces beside the tiles themselves (Views.swift): the status strip, the Free slots
// column, status dots and badges, and the tiles' buttons.

extension Slot {
    /// A phone is connecting, mirroring or has its screen off: the slot is a tile on the wall
    /// rather than in the Free slots column.
    var hasPhone: Bool { carriesPhoneFrames }
}

/// Sends a change whenever the slots, or anything about one of them, change, so the wall can
/// move a slot between its tiles and the Free slots column.
@MainActor
final class SlotsWatch: ObservableObject {
    private var store: SlotStore?
    private var listWatcher: AnyCancellable?
    private var slotWatchers: [AnyCancellable] = []

    func attach(_ store: SlotStore) {
        guard self.store !== store else { return }
        self.store = store
        listWatcher = store.$slots
            .receive(on: DispatchQueue.main)
            .sink { [weak self] slots in
                MainActor.assumeIsolated { self?.watch(slots) }
            }
    }

    private func watch(_ slots: [Slot]) {
        slotWatchers = slots.map { slot in
            slot.objectWillChange
                .receive(on: DispatchQueue.main)
                .sink { [weak self] _ in
                    MainActor.assumeIsolated { self?.objectWillChange.send() }
                }
        }
        objectWillChange.send()
    }
}

// MARK: - Wall | Stage switch

/// Two segments at the top of the wall: Wall (this window) and Stage. Picking Stage brings the
/// Stage window forward, opening it if needed. The Stage stays its own window so OBS, Teams or
/// Zoom can keep showing it while you look at the wall.
struct WallStageSwitch: View {
    let store: SlotStore

    private enum Place: Hashable { case wall, stage }

    var body: some View {
        Picker("Show", selection: Binding<Place>(
            get: { .wall },
            set: { place in
                if place == .stage { DispatchQueue.main.async { store.showStage() } }
            }
        )) {
            Text("Wall").tag(Place.wall)
            Text("Stage").tag(Place.stage)
        }
        .pickerStyle(.segmented)
        .labelsHidden()
        .fixedSize()
        .help("Stage: phones, windows and cameras in one window, for sharing in Teams, Zoom or OBS (⌘1)")
    }
}

// MARK: - Status strip

/// Along the top of the wall: the Wall | Stage switch, how many phones are in each state, then
/// the buttons used every session (record all, screenshot all).
struct WallStatusStrip: View {
    let store: SlotStore
    /// Redraws the strip when any slot changes state. The slots are objects, so a list of them
    /// alone looks unchanged to SwiftUI and the counts would go stale.
    @ObservedObject var watch: SlotsWatch

    private var slots: [Slot] { store.slots }
    private var recording: Bool { store.isAnyRecording }

    var body: some View {
        HStack(spacing: 8) {
            WallStageSwitch(store: store)
            ViewThatFits(in: .horizontal) {
                chips(compact: false)
                chips(compact: true)
            }
            .layoutPriority(-1)
            Spacer(minLength: 8)
            Button {
                if recording { store.stopAllRecordings() } else { store.startAllRecordings() }
            } label: {
                Label {
                    Text(recording ? "Stop All Recordings" : "Record All")
                } icon: {
                    Image(systemName: recording ? "stop.circle.fill" : "record.circle")
                        .foregroundStyle(.red)
                }
            }
            .help(recording ? "Stop every recording" : "Record every phone; empty slots start when a phone connects")
            Button {
                store.screenshotAll()
            } label: {
                Label("Screenshot All", systemImage: "camera.viewfinder")
            }
            .disabled(!slots.contains(where: \.showsPicture))
            .help("Save a screenshot of every phone that's showing a picture")
        }
        .buttonStyle(.bordered)
        .labelStyle(.titleAndIcon)
        .padding(.horizontal, 16)
        .padding(.vertical, 8)
    }

    private struct Count: Identifiable {
        let id: String
        let count: Int
        let color: Color
        let ring: Bool
        let label: String
    }

    private var counts: [Count] {
        let theme = Theme.current
        func count(_ test: (Slot) -> Bool) -> Int { slots.filter(test).count }
        let live = count { $0.state == .live && !$0.isPictureStuck }
        let screenOff = count { $0.state == .paused }
        let connecting = count { $0.state == .connecting }
        let waiting = count { $0.state == .waiting }
        let disconnected = count { $0.state == .disconnected }
        let trouble = count { slot in
            if slot.isPictureStuck { return true }
            if case .failed = slot.state { return true }
            return false
        }
        let recordings = count { $0.recordingSince != nil }
        return [
            Count(id: "live", count: live, color: theme.statusColor(.live), ring: false, label: "live"),
            Count(id: "connecting", count: connecting, color: theme.statusColor(.connecting), ring: false, label: "connecting"),
            Count(id: "off", count: screenOff, color: theme.statusColor(.paused), ring: false, label: "screen off"),
            Count(id: "disconnected", count: disconnected, color: theme.statusColor(.disconnected), ring: false, label: "disconnected"),
            Count(id: "trouble", count: trouble, color: theme.red, ring: false, label: trouble == 1 ? "has a problem" : "have a problem"),
            Count(id: "waiting", count: waiting, color: theme.statusColor(.waiting), ring: true, label: "waiting"),
            Count(id: "recording", count: recordings, color: theme.red, ring: false, label: "recording"),
        ].filter { $0.count > 0 }
    }

    private func chips(compact: Bool) -> some View {
        HStack(spacing: 6) {
            if counts.isEmpty {
                Text("No slots").foregroundStyle(.secondary)
            }
            ForEach(counts) { item in
                HStack(spacing: 5) {
                    Group {
                        if item.ring {
                            Circle().strokeBorder(item.color, lineWidth: 1.6)
                        } else {
                            Circle().fill(item.color)
                        }
                    }
                    .frame(width: 8, height: 8)
                    Text(compact ? "\(item.count)" : "\(item.count) \(item.label)")
                        .monospacedDigit()
                }
                .font(.callout)
                .padding(.horizontal, 9)
                .padding(.vertical, 3)
                .background(
                    Capsule().fill(item.id == "recording" ? AnyShapeStyle(Color.red.opacity(0.18)) : AnyShapeStyle(.quaternary))
                )
                .help("\(item.count) \(item.label)")
            }
        }
        .fixedSize()
    }
}

// MARK: - Free slots column

/// Beside the wall: slots with no phone, each small, with its QR code for Android phones, and
/// a button to add another. A slot moves onto the wall as its phone connects.
struct FreeSlotsRail: View {
    static let width: CGFloat = 170

    let store: SlotStore
    let slots: [Slot]

    var body: some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 10) {
                Text("FREE SLOTS")
                    .font(.system(size: 10, weight: .semibold))
                    .tracking(0.6)
                    .foregroundStyle(.secondary)
                ForEach(slots) { slot in
                    FreeSlotCard(slot: slot)
                }
                if store.canAddSlot {
                    Button {
                        store.addSlot()
                    } label: {
                        Label("Add Slot", systemImage: "plus")
                            .frame(maxWidth: .infinity)
                            .padding(.vertical, 8)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(.plain)
                    .foregroundStyle(.secondary)
                    .background(
                        RoundedRectangle(cornerRadius: 10, style: .continuous)
                            .strokeBorder(.white.opacity(0.18), style: StrokeStyle(lineWidth: 1, dash: [4, 3]))
                    )
                    .help("Add a slot another phone can mirror to")
                }
            }
        }
        .frame(width: Self.width)
    }
}

/// One slot in the Free slots column: its name and status, its QR code while it can take a
/// phone, and the same menu as a tile's.
struct FreeSlotCard: View {
    @EnvironmentObject private var store: SlotStore
    @ObservedObject var slot: Slot
    @AppStorage(SlotStore.androidQRKey) private var showsAndroidQR = true
    @State private var showingLog = false
    @State private var renaming = false
    @State private var newName = ""
    @State private var showingHelp = false

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 6) {
                StatusDot(slot: slot)
                Text(slot.name)
                    .font(.system(size: 12.5, weight: .semibold))
                    .lineLimit(2)
                    .truncationMode(.middle)
                    .help(slot.name)
                Spacer(minLength: 0)
                SlotMoreMenu { menuItems }
            }
            TimelineView(.periodic(from: .now, by: 1)) { context in
                SlotStatusText(slot: slot, now: context.date)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .lineLimit(2)
            }
            DirectLinkPIN(slot: slot)
                .frame(maxWidth: .infinity)
            if showsAndroidQR, slot.state == .waiting || slot.state == .disconnected {
                SlotQRCode(slot: slot, side: 96)
                    .frame(maxWidth: .infinity)
            }
            if slot.state == .waiting || slot.state == .disconnected {
                Button("How to connect") { showingHelp = true }
                    .buttonStyle(.link)
                    .font(.caption)
                    .frame(maxWidth: .infinity)
                    .popover(isPresented: $showingHelp, arrowEdge: .leading) { HowToConnect(slotName: slot.name) }
            }
        }
        .padding(10)
        .background(
            RoundedRectangle(cornerRadius: 10, style: .continuous)
                .strokeBorder(.white.opacity(0.2), style: StrokeStyle(lineWidth: 1, dash: [5, 4]))
        )
        .contentShape(Rectangle())
        .contextMenu { menuItems }
        .slotDialogs(slot: slot, showingLog: $showingLog, renaming: $renaming, newName: $newName)
    }

    private var menuItems: some View {
        SlotMenuItems(store: store, slot: slot, focus: nil, showLog: { showingLog = true }, rename: {
            newName = slot.name
            renaming = true
        })
    }
}

/// The steps for connecting a phone to a slot, from "How to connect" on an empty slot.
struct HowToConnect: View {
    let slotName: String

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            Text("Connect a phone to “\(slotName)”")
                .font(.headline)
            Label("iPhone: open Control Center, tap Screen Mirroring, then pick “\(slotName)”.", systemImage: "iphone")
            Label("Android: open Mirror Wall Cast and tap “\(slotName)”, or scan the slot's QR code.", systemImage: "qrcode")
            Label("Guest Wi-Fi that keeps devices apart: turn on Direct Connection in the slot's ⋯ menu › Connection.", systemImage: "wifi.exclamationmark")
        }
        .fixedSize(horizontal: false, vertical: true)
        .frame(width: 320, alignment: .leading)
        .padding(16)
    }
}

/// The message on an empty slot's tile: short, with the full steps a click away.
struct WaitingMessage: View {
    @ObservedObject var slot: Slot
    @State private var showingHelp = false

    var body: some View {
        VStack(spacing: 8) {
            Image(systemName: "iphone")
                .font(.system(size: 24))
            Text("Waiting for a phone")
                .font(.system(size: 13, weight: .semibold))
                .foregroundStyle(.white)
            Text("Pick “\(slot.name)” in Screen Mirroring or Mirror Wall Cast")
                .font(.caption)
                .multilineTextAlignment(.center)
            DirectLinkPIN(slot: slot)
            Button("How to connect") { showingHelp = true }
                .buttonStyle(.link)
                .font(.caption)
                .popover(isPresented: $showingHelp) { HowToConnect(slotName: slot.name) }
        }
        .foregroundStyle(.white.opacity(0.7))
        .padding(.horizontal, 12)
        .padding(.top, 36)
        .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .top)
    }
}

/// On a Direct Connection slot with no picture yet: the PIN the iPhone asks for, so it's on
/// screen when the phone asks. Only on the wall, never in own windows, the Stage or OBS.
struct DirectLinkPIN: View {
    @EnvironmentObject private var store: SlotStore
    @ObservedObject var slot: Slot

    var body: some View {
        if slot.wantsDirectLink, !store.directLinkWaitingForAirPlayReceiver, !slot.showsPicture {
            HStack(spacing: 6) {
                Image(systemName: "key.fill")
                    .foregroundStyle(.secondary)
                Text("PIN")
                    .foregroundStyle(.secondary)
                Text(String(format: "%04d", store.directLinkPIN))
                    .font(.system(size: 17, weight: .semibold, design: .monospaced))
                    .foregroundStyle(.white)
            }
            .font(.callout)
            .padding(.horizontal, 10)
            .padding(.vertical, 4)
            .background(Capsule().fill(.white.opacity(0.12)))
            .help("Direct Connection: type this PIN on the iPhone when it asks. Change it in Settings › Phones › Direct connection.")
        }
    }
}

// MARK: - Status

/// A slot's status dot: green while live; yellow while connecting (pulsing) or with the screen
/// off; orange once disconnected; red when it has a problem; a gray ring while it waits for a
/// phone. The text beside it always says the same, so the color is never the only sign.
struct StatusDot: View {
    @ObservedObject var slot: Slot
    @CurrentTheme private var theme
    @Environment(\.accessibilityReduceMotion) private var reduceMotion

    var body: some View {
        let color = theme.statusColor(slot)
        let dot = Group {
            if slot.state == .waiting {
                Circle().strokeBorder(color, lineWidth: 1.6)
            } else {
                Circle().fill(color)
            }
        }
        .frame(width: 8, height: 8)
        // The pulse is its own view, so it ends when the slot stops connecting. A repeating
        // animation on a dot that stays kept running after the pulse stopped, redrawing the
        // window nonstop, which left menus slow to open and close.
        if slot.state == .connecting && !reduceMotion {
            dot.modifier(Pulse())
        } else {
            dot
        }
    }

    private struct Pulse: ViewModifier {
        @State private var dim = false

        func body(content: Content) -> some View {
            content
                .opacity(dim ? 0.3 : 1)
                .onAppear {
                    withAnimation(.easeInOut(duration: 0.8).repeatForever(autoreverses: true)) { dim = true }
                }
        }
    }
}

/// The status beside a slot's name: the live timer, or the state and how long it's lasted.
struct SlotStatusText: View {
    @ObservedObject var slot: Slot
    let now: Date

    var body: some View {
        if slot.state == .live, !slot.isPictureStuck, let since = slot.connectedSince {
            Text(SlotTime.format(now.timeIntervalSince(since)))
                .font(.system(size: 13, weight: .medium, design: .monospaced))
                .foregroundStyle(.primary)
                .help("Live for \(SlotTime.format(now.timeIntervalSince(since)))")
        } else {
            Text(text)
        }
    }

    private var text: String {
        if slot.isPictureStuck, let since = slot.pictureStuckSince {
            return "Picture stuck \(SlotTime.format(now.timeIntervalSince(since)))"
        }
        switch slot.state {
        case .stopped: return "Stopped"
        case .failed: return "Error"
        case .waiting: return "Waiting"
        case .connecting: return "Connecting"
        case .disconnected:
            return slot.phoneName.map { "\($0) disconnected" } ?? "Disconnected"
        case .paused: return "Screen off \(SlotTime.format(now.timeIntervalSince(slot.stateSince)))"
        case .live: return "Live"
        }
    }
}

enum SlotTime {
    /// "0:42", "12:05" or "1:03:20".
    static func format(_ interval: TimeInterval) -> String {
        let total = max(0, Int(interval))
        let (hours, minutes, seconds) = (total / 3600, total / 60 % 60, total % 60)
        return hours > 0 ? String(format: "%d:%02d:%02d", hours, minutes, seconds) : String(format: "%d:%02d", minutes, seconds)
    }
}

/// How the phone reached the slot: Wi-Fi, the direct link, or Mirror Wall Cast on Android.
struct ConnectionBadge: View {
    @ObservedObject var slot: Slot

    var body: some View {
        Text(title)
            .font(.system(size: 10, weight: .medium))
            .padding(.horizontal, 5)
            .padding(.vertical, 1)
            .background(.quaternary, in: RoundedRectangle(cornerRadius: 4, style: .continuous))
            .fixedSize()
            .help(help)
    }

    private var title: String {
        if slot.viaAndroid { return "Android" }
        return slot.viaDirectLink ? "Direct" : "Wi-Fi"
    }

    private var help: String {
        if slot.viaAndroid { return "An Android phone, through Mirror Wall Cast" }
        return slot.viaDirectLink ? "An iPhone over Direct Connection" : "An iPhone over the network"
    }
}

/// Over a recording tile's picture, on the wall only: REC and how long.
struct RecordingBadge: View {
    @ObservedObject var slot: Slot

    var body: some View {
        TimelineView(.periodic(from: .now, by: 1)) { context in
            HStack(spacing: 5) {
                Circle().fill(slot.recordingError == nil ? Color.red : Color.orange).frame(width: 7, height: 7)
                Text("REC \(SlotTime.format(context.date.timeIntervalSince(slot.recordingSince ?? context.date)))")
                    .font(.system(size: 11, weight: .semibold, design: .monospaced))
            }
            .foregroundStyle(.white)
            .padding(.horizontal, 7)
            .padding(.vertical, 3)
            .background(.black.opacity(0.65), in: RoundedRectangle(cornerRadius: 6, style: .continuous))
            .help(slot.recordingError ?? "Recording to \(SaveFolders.recordings.path)")
        }
    }
}

// MARK: - Buttons

/// A tile's footer button: a 26 × 24 target with a background on hover or while on.
struct TileButtonStyle: ButtonStyle {
    var isOn = false

    func makeBody(configuration: Configuration) -> some View {
        TileButtonBody(configuration: configuration, isOn: isOn)
    }

    private struct TileButtonBody: View {
        let configuration: ButtonStyleConfiguration
        let isOn: Bool
        @State private var hovering = false
        @Environment(\.isEnabled) private var isEnabled

        var body: some View {
            configuration.label
                .font(.system(size: 13))
                .foregroundStyle(.secondary)
                .frame(width: 26, height: 24)
                .background(
                    RoundedRectangle(cornerRadius: 6, style: .continuous)
                        .fill(Color.primary.opacity(configuration.isPressed ? 0.2 : (hovering && isEnabled) || isOn ? 0.1 : 0))
                )
                .contentShape(Rectangle())
                .opacity(isEnabled ? 1 : 0.4)
                .onHover { hovering = $0 }
        }
    }
}

/// The ⋯ button that opens a slot's menu.
struct SlotMoreMenu<Items: View>: View {
    @ViewBuilder let items: () -> Items

    var body: some View {
        Menu {
            items()
        } label: {
            Image(systemName: "ellipsis.circle")
                .font(.system(size: 13))
                .frame(width: 26, height: 24)
                .contentShape(Rectangle())
        }
        .menuStyle(.button)
        .buttonStyle(.borderless)
        .menuIndicator(.hidden)
        .fixedSize()
        .help("More for this slot")
    }
}

// MARK: - QR code

/// A slot's QR code for Android phones at a set size, with its address under it: scanning it in
/// Mirror Wall Cast shares to this slot. It only says where the slot is; it adds no security.
struct SlotQRCode: View {
    @ObservedObject var slot: Slot
    let side: CGFloat
    @State private var image: NSImage?
    @State private var address = ""
    @State private var drawnFor = ""

    var body: some View {
        VStack(spacing: 4) {
            if let image {
                Image(nsImage: image)
                    .interpolation(.none)
                    .resizable()
                    .frame(width: side, height: side)
                    .clipShape(RoundedRectangle(cornerRadius: 5, style: .continuous))
                Text(address)
                    .font(.system(size: 9.5, design: .monospaced))
                    .foregroundStyle(.secondary)
                    .lineLimit(1)
                    .minimumScaleFactor(0.8)
            }
        }
        .help("Android: scan with Mirror Wall Cast to share to \(slot.name)")
        // The address can change (Wi-Fi roaming, VPN), so look again now and then.
        .task(id: slot.name) {
            while !Task.isCancelled {
                refresh()
                try? await Task.sleep(for: .seconds(15))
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
        address = "\(first):\(port)"
        image = QRCodeImage.make(for: link)
    }
}
