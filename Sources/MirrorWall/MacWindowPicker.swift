import AppKit
import CoreGraphics
import MirrorCore
import ScreenCaptureKit
import SwiftUI

/// Mirror Wall's own list of windows to put on the Stage or send to OBS, in place of macOS's window
/// picker when macOS lets Mirror Wall see the windows: it shows each window's picture and knows
/// which app and title each belongs to, so a window can be found again at the next launch. That
/// needs Screen Recording access, which macOS's picker doesn't (the person's choice there is the
/// permission) but which can't bring a window back after a restart. Without access the list says
/// so, and offers macOS's picker. The Windows app's WindowPickerWindow.cs.

// MARK: - What was chosen

/// A window the person chose, with what ScreenCaptureKit needs to capture it and what's needed to
/// remember it.
struct PickedMacWindow {
    let filter: SCContentFilter
    let appName: String?
    let bundleID: String?
    let title: String?
    let windowID: CGWindowID?

    /// What's remembered of it, for finding it again after a launch. Nil when macOS didn't say which
    /// app it belongs to (a Mac older than macOS 15.2 doesn't, for macOS's own picker).
    var remembered: RememberedWindow? {
        guard let program = bundleID ?? appName else { return nil }
        let trimmed = title?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        return RememberedWindow(program: program, programName: appName, titles: trimmed.isEmpty ? [] : [trimmed])
    }
}

// MARK: - The windows macOS has

/// One window that can be captured, as the list shows it and as the Stage looks for it after a launch.
struct MacOpenWindow: Identifiable {
    let window: SCWindow
    let id: CGWindowID
    let title: String
    let appName: String
    let bundleID: String
    let processID: pid_t
    /// False when it's minimized, hidden, or on another desktop.
    let isOnScreen: Bool

    /// What it's remembered by: its app's bundle ID, or the app's name.
    var program: String { bundleID.isEmpty ? appName : bundleID }

    var candidate: WindowCandidate { WindowCandidate(id: String(id), program: program, title: title) }

    var picked: PickedMacWindow {
        PickedMacWindow(
            filter: SCContentFilter(desktopIndependentWindow: window),
            appName: appName,
            bundleID: bundleID.isEmpty ? nil : bundleID,
            title: title,
            windowID: id
        )
    }
}

enum MacWindowCatalog {
    /// Whether Mirror Wall may see other apps' windows. Checking never asks.
    static var hasAccess: Bool { CGPreflightScreenCaptureAccess() }

    /// The Allow Access button. macOS shows its own question only the first time (and not at all for
    /// some builds), so a plain request can do nothing. This also asks for the windows themselves,
    /// which makes macOS list Mirror Wall under Screen Recording, and opens that list a moment later
    /// unless access has been given by then.
    static func allowAccess() {
        if CGRequestScreenCaptureAccess() { return }
        Task { _ = try? await SCShareableContent.excludingDesktopWindows(true, onScreenWindowsOnly: false) }
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.2) {
            if !MacWindowCatalog.hasAccess { MacWindowCatalog.openSettings() }
        }
    }

    static func openSettings() {
        if let url = URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture") {
            NSWorkspace.shared.open(url)
        }
    }

    /// The windows a person would call windows: ordinary ones with a title, not Mirror Wall's own,
    /// on screen first. Empty without access. Never asks for it: that's up to the person.
    static func windows() async -> [MacOpenWindow] {
        guard hasAccess,
              let content = try? await SCShareableContent.excludingDesktopWindows(true, onScreenWindowsOnly: false) else { return [] }
        let own = Bundle.main.bundleIdentifier
        let found: [MacOpenWindow] = content.windows.compactMap { window in
            guard window.windowLayer == 0, window.frame.width >= 40, window.frame.height >= 40,
                  let app = window.owningApplication, app.bundleIdentifier != own,
                  // macOS's own permission questions are windows too, and never ones to show.
                  !app.bundleIdentifier.hasPrefix("com.apple.universalaccess") else { return nil }
            let title = (window.title ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            // Windows without a title (helpers, menu bar extras) aren't ones to pick.
            guard !title.isEmpty else { return nil }
            return MacOpenWindow(
                window: window,
                id: window.windowID,
                title: title,
                appName: app.applicationName,
                bundleID: app.bundleIdentifier,
                processID: app.processID,
                isOnScreen: window.isOnScreen
            )
        }
        return found.sorted {
            if $0.isOnScreen != $1.isOnScreen { return $0.isOnScreen }
            if $0.appName != $1.appName { return $0.appName.localizedCaseInsensitiveCompare($1.appName) == .orderedAscending }
            return $0.title.localizedCaseInsensitiveCompare($1.title) == .orderedAscending
        }
    }

    /// One small picture of a window, for the list. Nil for a window macOS isn't drawing.
    static func thumbnail(of window: SCWindow, maxWidth: CGFloat) async -> NSImage? {
        let filter = SCContentFilter(desktopIndependentWindow: window)
        let configuration = SCStreamConfiguration()
        let width = max(16, window.frame.width)
        let height = max(16, window.frame.height)
        let factor = min(2, maxWidth / width)
        configuration.width = max(16, Int(width * factor))
        configuration.height = max(16, Int(height * factor))
        configuration.showsCursor = false
        configuration.ignoreShadowsSingleWindow = true
        guard let image = try? await SCScreenshotManager.captureImage(contentFilter: filter, configuration: configuration) else { return nil }
        return NSImage(cgImage: image, size: NSSize(width: image.width, height: image.height))
    }

    static func icon(for processID: pid_t) -> NSImage? {
        NSRunningApplication(processIdentifier: processID)?.icon
    }
}

// MARK: - The list's model

@MainActor
final class MacWindowListModel: ObservableObject {
    @Published private(set) var windows: [MacOpenWindow] = []
    @Published private(set) var thumbnails: [CGWindowID: NSImage] = [:]
    @Published private(set) var hasAccess = MacWindowCatalog.hasAccess
    @Published private(set) var isLoading = false
    private var loadNumber = 0

    /// Lists the windows again, then gets their pictures a few at a time.
    func reload() {
        hasAccess = MacWindowCatalog.hasAccess
        guard hasAccess else {
            windows = []
            return
        }
        loadNumber += 1
        let mine = loadNumber
        isLoading = true
        Task {
            let found = await MacWindowCatalog.windows()
            guard mine == loadNumber else { return }
            windows = found
            isLoading = false
            await loadThumbnails(of: found, loadNumber: mine)
        }
    }

    private func loadThumbnails(of found: [MacOpenWindow], loadNumber mine: Int) async {
        // macOS draws nothing for a window that isn't on screen, so there's nothing to take.
        var waiting = found.filter(\.isOnScreen)[...]
        await withTaskGroup(of: (CGWindowID, NSImage?).self) { group in
            func addNext() {
                guard let next = waiting.popFirst() else { return }
                let window = next.window
                let id = next.id
                group.addTask { (id, await MacWindowCatalog.thumbnail(of: window, maxWidth: 360)) }
            }
            for _ in 0..<3 { addNext() }
            while let (id, image) = await group.next() {
                if mine == loadNumber, let image { thumbnails[id] = image }
                addNext()
            }
        }
    }
}

// MARK: - The list

struct MacWindowPickerView: View {
    @ObservedObject var model: MacWindowListModel
    let choose: (MacOpenWindow) -> Void
    let useSystemPicker: () -> Void
    let cancel: () -> Void
    @State private var selection: CGWindowID?
    @State private var filter = ""

    private var shown: [MacOpenWindow] {
        let text = filter.trimmingCharacters(in: .whitespacesAndNewlines)
        if text.isEmpty { return model.windows }
        return model.windows.filter { $0.title.localizedCaseInsensitiveContains(text) || $0.appName.localizedCaseInsensitiveContains(text) }
    }

    private var selected: MacOpenWindow? {
        shown.first { $0.id == selection }
    }

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 8) {
                Text("Choose a window to show")
                    .font(.headline)
                Spacer()
                if model.hasAccess {
                    TextField("Search windows", text: $filter)
                        .textFieldStyle(.roundedBorder)
                        .frame(width: 200)
                    Button("Refresh") { model.reload() }
                }
            }
            .padding(12)
            Divider()
            if model.hasAccess {
                list
            } else {
                accessNeeded
            }
            Divider()
            HStack {
                Text(model.hasAccess
                     ? "Mirror Wall remembers the window by its app and title, and finds it again the next time it opens. A minimized window can be chosen too, but its picture only moves while it's on screen."
                     : "macOS's own picker needs no access, but a window chosen there can't be found again after a restart.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                Spacer()
                Button("Use macOS's Picker…") { useSystemPicker() }
                Button("Cancel") { cancel() }
                    .keyboardShortcut(.cancelAction)
                Button("Choose") {
                    if let selected { choose(selected) }
                }
                .keyboardShortcut(.defaultAction)
                .disabled(selected == nil)
            }
            .padding(12)
        }
        .frame(minWidth: 560, minHeight: 380)
        .onAppear { model.reload() }
        // Back from System Settings: maybe access was given.
        .onReceive(NotificationCenter.default.publisher(for: NSApplication.didBecomeActiveNotification)) { _ in
            if model.hasAccess != MacWindowCatalog.hasAccess { model.reload() }
        }
    }

    @ViewBuilder
    private var list: some View {
        if model.windows.isEmpty {
            VStack {
                if model.isLoading {
                    ProgressView()
                } else {
                    Text("No windows are open.")
                        .foregroundStyle(.secondary)
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        } else {
            ScrollView {
                LazyVGrid(columns: [GridItem(.adaptive(minimum: 190, maximum: 240), spacing: 10)], spacing: 10) {
                    ForEach(shown) { window in
                        MacWindowCard(window: window, thumbnail: model.thumbnails[window.id], isSelected: window.id == selection)
                            .onTapGesture(count: 2) { choose(window) }
                            .onTapGesture { selection = window.id }
                    }
                }
                .padding(12)
            }
        }
    }

    private var accessNeeded: some View {
        VStack(spacing: 10) {
            Image(systemName: "macwindow")
                .font(.system(size: 34))
                .foregroundStyle(.secondary)
            Text("Mirror Wall needs Screen Recording access to list your windows")
                .font(.headline)
            Text("With it you pick from your open windows, and Mirror Wall finds them again after a restart. Allow Mirror Wall in System Settings › Privacy & Security › Screen & System Audio Recording, then quit and reopen Mirror Wall when macOS says to. After Mirror Wall updates, macOS may ask again.")
                .font(.callout)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
                .frame(maxWidth: 440)
            HStack {
                Button("Allow Access…") { MacWindowCatalog.allowAccess() }
                Button("Open System Settings") { MacWindowCatalog.openSettings() }
                Button("Check Again") { model.reload() }
            }
            .padding(.top, 4)
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .padding(16)
    }
}

private struct MacWindowCard: View {
    let window: MacOpenWindow
    let thumbnail: NSImage?
    let isSelected: Bool

    var body: some View {
        let icon = MacWindowCatalog.icon(for: window.processID)
        VStack(alignment: .leading, spacing: 5) {
            ZStack(alignment: .bottomLeading) {
                Rectangle().fill(Color.black.opacity(0.25))
                if let thumbnail {
                    Image(nsImage: thumbnail)
                        .resizable()
                        .scaledToFit()
                } else if let icon {
                    Image(nsImage: icon)
                        .resizable()
                        .frame(width: 40, height: 40)
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                } else {
                    Image(systemName: "macwindow")
                        .font(.system(size: 28))
                        .foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, maxHeight: .infinity)
                }
                if !window.isOnScreen {
                    Text("Minimized or hidden")
                        .font(.caption2)
                        .foregroundStyle(.white)
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(Color.black.opacity(0.75), in: RoundedRectangle(cornerRadius: 4))
                        .padding(6)
                }
            }
            .frame(height: 118)
            .clipShape(RoundedRectangle(cornerRadius: 6))
            HStack(spacing: 6) {
                if let icon {
                    Image(nsImage: icon)
                        .resizable()
                        .frame(width: 16, height: 16)
                }
                Text(window.title)
                    .lineLimit(1)
            }
            Text(window.appName)
                .font(.caption)
                .foregroundStyle(.secondary)
                .lineLimit(1)
        }
        .padding(6)
        .background(RoundedRectangle(cornerRadius: 10).fill(isSelected ? Color.accentColor.opacity(0.25) : Color.gray.opacity(0.08)))
        .overlay(RoundedRectangle(cornerRadius: 10).strokeBorder(isSelected ? Color.accentColor : Color.clear, lineWidth: 2))
        .contentShape(Rectangle())
        .help("\(window.title)\n\(window.appName)")
    }
}

// MARK: - The list's window

/// Shows the list in a window of its own and hands back the choice. Nothing comes back from a window
/// closed with its red button, or Cancel.
@MainActor
final class MacWindowPickerController: NSObject, NSWindowDelegate {
    private static var current: MacWindowPickerController?

    private let window: NSWindow
    private let model = MacWindowListModel()
    private var completion: ((PickedMacWindow?) -> Void)?
    private let systemPicker: (@escaping (PickedMacWindow?) -> Void) -> Void

    /// Opens the list. `systemPicker` opens macOS's own picker with the same completion, for the
    /// button that says so.
    static func present(
        systemPicker: @escaping (@escaping (PickedMacWindow?) -> Void) -> Void,
        completion: @escaping (PickedMacWindow?) -> Void
    ) {
        current?.finish(nil)
        let controller = MacWindowPickerController(systemPicker: systemPicker, completion: completion)
        current = controller
        controller.show()
    }

    private init(systemPicker: @escaping (@escaping (PickedMacWindow?) -> Void) -> Void, completion: @escaping (PickedMacWindow?) -> Void) {
        self.systemPicker = systemPicker
        self.completion = completion
        window = NSWindow(
            contentRect: NSRect(x: 0, y: 0, width: 820, height: 600),
            styleMask: [.titled, .closable, .resizable],
            backing: .buffered,
            defer: false
        )
        super.init()
        window.isReleasedWhenClosed = false
        window.title = "Choose a Window"
        window.minSize = NSSize(width: 560, height: 380)
        // An ordinary window level: a floating one hid macOS's own Screen Recording question under it.
        window.collectionBehavior = [.moveToActiveSpace, .fullScreenAuxiliary]
        window.delegate = self
        window.contentView = NSHostingView(rootView: MacWindowPickerView(
            model: model,
            choose: { [weak self] chosen in self?.finish(chosen.picked) },
            useSystemPicker: { [weak self] in self?.handOver() },
            cancel: { [weak self] in self?.finish(nil) }
        ))
        window.center()
        window.setFrameAutosaveName("Choose a window")
    }

    private func show() {
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
    }

    private func finish(_ picked: PickedMacWindow?) {
        let done = completion
        completion = nil
        close()
        done?(picked)
    }

    /// Closes the list and opens macOS's picker in its place, for the same completion.
    private func handOver() {
        let done = completion
        completion = nil
        close()
        if let done { systemPicker(done) }
    }

    private func close() {
        window.delegate = nil
        window.orderOut(nil)
        window.close()
        if Self.current === self { Self.current = nil }
    }

    func windowWillClose(_ notification: Notification) {
        // The red button: it's closing already.
        let done = completion
        completion = nil
        window.delegate = nil
        if Self.current === self { Self.current = nil }
        done?(nil)
    }
}
