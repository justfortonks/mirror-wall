import AppKit
import MirrorCore
import SwiftUI

@main
struct MirrorWallApp: App {
    @NSApplicationDelegateAdaptor(AppDelegate.self) private var appDelegate
    @AppStorage(SlotStore.menuBarIconKey) private var showsMenuBarIcon = true

    var body: some Scene {
        Window("Mirror Wall", id: "main") {
            ContentView()
                .environmentObject(appDelegate.store)
                .modifier(MainWindowOpener())
        }
        .commands {
            CommandGroup(replacing: .appInfo) {
                Button("About Mirror Wall") { AboutPanel.show() }
                Button("Check for Update…") { Updater.check() }
            }
            CommandGroup(after: .newItem) {
                Button("Add Slot") { appDelegate.store.addSlot() }
                    .keyboardShortcut("n", modifiers: [.command, .shift])
                Button("Choose uxplay…") { appDelegate.store.chooseUxPlay() }
                Divider()
                Button("Record All") { appDelegate.store.startAllRecordings() }
                    .keyboardShortcut("r", modifiers: [.command, .shift])
                Button("Stop All Recordings") { appDelegate.store.stopAllRecordings() }
                    .keyboardShortcut(".", modifiers: [.command, .shift])
                Button("Open Recordings Folder") { appDelegate.store.showRecordings() }
                Divider()
                Button("Screenshot All") { appDelegate.store.screenshotAll() }
                Button("Open Screenshots Folder") { Screenshots.showInFinder() }
                Button("Open Logs Folder") { SaveFolders.showLogsInFinder() }
                Button("Collect Logs…") { appDelegate.store.collectLogs() }
                if WindowFeedStore.isAvailable {
                    Divider()
                    WindowFeedItems(feeds: .shared)
                }
            }
            CommandGroup(before: .windowList) {
                ShowMainWindowButton()
                Divider()
            }
            StatsCommands()
            FrameRateCommands(store: appDelegate.store)
            SmoothMotionCommands(store: appDelegate.store)
            PopOutSizeCommands(store: appDelegate.store)
            StageCommands(store: appDelegate.store)
        }

        Settings {
            SettingsView()
                .environmentObject(appDelegate.store)
        }
        .windowResizability(.contentMinSize)

        MenuBarExtra(isInserted: $showsMenuBarIcon) {
            MenuBarMenu(store: appDelegate.store)
        } label: {
            MenuBarLabel(store: appDelegate.store)
        }
    }
}

/// The menu bar icon: filled while a phone is mirroring or a slot is recording.
struct MenuBarLabel: View {
    @ObservedObject var store: SlotStore

    var body: some View {
        Image(systemName: store.anySlotInUse ? "rectangle.grid.2x2.fill" : "rectangle.grid.2x2")
            .accessibilityLabel("Mirror Wall")
    }
}

/// The menu bar icon's menu: every slot and how it's doing, and ways back to the wall. With the
/// icon there, closing the wall's window leaves Mirror Wall running, so phones keep mirroring
/// to their own windows and OBS.
struct MenuBarMenu: View {
    @ObservedObject var store: SlotStore
    @Environment(\.openWindow) private var openWindow
    @Environment(\.openSettings) private var openSettings

    var body: some View {
        ForEach(store.slots) { slot in
            MenuBarSlotItem(slot: slot, store: store)
        }
        Divider()
        Button("Show Stage") { store.showStage() }
        StageStandbyToggle(stage: store.stage, store: store)
        Button("Show Wall") {
            MainWindow.open = openWindow
            MainWindow.show()
        }
        if store.isAnyRecording {
            Button("Stop All Recordings") { store.stopAllRecordings() }
        } else {
            Button("Record All") { store.startAllRecordings() }
        }
        WindowFeedItems(feeds: .shared)
        SavedFilesItems(store: store)
        Button("Settings…") {
            NSApp.activate(ignoringOtherApps: true)
            openSettings()
        }
        Button("Check for Update…") { Updater.check() }
        Divider()
        Button("Quit Mirror Wall") { NSApp.terminate(nil) }
    }
}

/// One slot in the menu bar icon's menu, e.g. "● Mirror Wall 1: Live, Alex's iPhone". Choosing it
/// opens the slot's own window, or brings it forward.
struct MenuBarSlotItem: View {
    @ObservedObject var slot: Slot
    let store: SlotStore

    var body: some View {
        Button("\(dot) \(slot.name): \(status)") { store.openOwnWindow(slot) }
    }

    /// The same colours as the wall's status dots (Theme.statusColor).
    private var dot: String {
        if slot.isPictureStuck { return "🔴" }
        switch slot.state {
        case .live: return "🟢"
        case .connecting, .paused: return "🟡"
        case .disconnected: return "🟠"
        case .waiting, .stopped: return "⚪️"
        case .failed: return "🔴"
        }
    }

    private var status: String {
        let phone = slot.phoneName.map { ", \($0)" } ?? ""
        let recording = slot.recordingSince == nil ? "" : ", recording"
        switch slot.state {
        case .stopped: return "Stopped"
        case .failed: return "Error"
        case .waiting: return "Waiting"
        case .connecting: return "Connecting" + phone
        case .disconnected: return "Disconnected"
        case .paused: return "Screen off" + phone + recording
        case .live: return (slot.isPictureStuck ? "Picture stuck" : "Live") + phone + recording
        }
    }
}

/// View › Own Window Size: the size of slots' own windows, and the Custom lock.
struct PopOutSizeCommands: Commands {
    @ObservedObject var store: SlotStore

    var body: some Commands {
        CommandGroup(after: .toolbar) {
            Menu("Own Window Size") {
                PopOutSizeItems(store: store)
            }
        }
    }
}

/// View › Smoother Motion: shows frames at the phone's pace, a moment late, instead of in
/// Wi-Fi's bursts. View › Sharper Picture: asks phones for H.265 at twice the size.
struct SmoothMotionCommands: Commands {
    @ObservedObject var store: SlotStore

    var body: some Commands {
        CommandGroup(after: .toolbar) {
            Toggle("Smoother Motion", isOn: Binding(
                get: { store.smoothMotion },
                set: { store.setSmoothMotion($0) }
            ))
            Toggle("Sharper Picture (H.265)", isOn: Binding(
                get: { store.sharpPicture },
                set: { on in DispatchQueue.main.async { store.confirmSharpPicture(on) } }
            ))
        }
    }
}

/// View › Frame Rate Limit: the most frames a second phones are asked to send.
struct FrameRateCommands: Commands {
    @ObservedObject var store: SlotStore

    var body: some Commands {
        CommandGroup(after: .toolbar) {
            Picker("Frame Rate Limit", selection: Binding(
                get: { store.maxFrameRate },
                set: { store.setMaxFrameRate($0) }
            )) {
                ForEach(SlotConfig.frameRates, id: \.self) { Text("\($0) frames a second").tag($0) }
            }
        }
    }
}

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    let store = SlotStore()

    private var signalSources: [DispatchSourceSignal] = []
    /// Keeps macOS from napping the app while its windows are hidden, e.g. behind a full-screen
    /// OBS projector: the pictures it draws are still being captured.
    private var noNap: NSObjectProtocol?

    func applicationDidFinishLaunching(_ notification: Notification) {
        // A second copy (say, one opened from the disk image while the installed one runs) would
        // fight the first over the slots' ports and names, so it shows the first and leaves.
        if let other = Self.otherRunningCopy() {
            other.activate()
            exit(0)
        }
        // Needed when launched with `swift run` rather than from an app bundle.
        NSApp.setActivationPolicy(.regular)
        showAppIcon()
        NSApp.activate(ignoringOtherApps: true)
        noNap = ProcessInfo.processInfo.beginActivity(
            options: [.userInitiatedAllowingIdleSystemSleep, .latencyCritical],
            reason: "Showing live iPhone screens that other apps may be capturing"
        )
        stopReceiversOnSignals()
        store.streamDeck.attach(store)
        SlotStore.stopLeftoverReceivers()
        store.startAll()
        store.restoreOwnWindows()
        // The one-time question about looking up newer iPhones' names, once the windows are up.
        DispatchQueue.main.asyncAfter(deadline: .now() + 1) { [store, streamDeckEnabled = store.streamDeck.enabled] in
            PhoneNamesPrompt.askIfNeeded()
            BetaNotesWindow.showIfNeeded()
            if streamDeckEnabled {
                store.streamDeckSetup.offerLaunchUpdate { [weak store] in
                    store?.isStageOpen == false && NSApp.windows.contains { window in
                        window.isVisible && !window.isMiniaturized && window.canBecomeMain
                    }
                }
            }
        }
        // Settings › General › "Open to the Stage": SwiftUI opens the wall on its own at
        // launch, so tuck it away once it's up; it's still in Window › Show Wall. The Stage opens
        // first: closing the only window would quit Mirror Wall when the menu bar icon is off.
        if Self.opensToStage {
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.2) { [store] in
                store.showStage()
                MainWindow.hide()
            }
        }
    }

    /// MirrorWall.app gets its icon from the bundle; run with `swift run`, the app sets it itself
    /// so the Dock and app switcher still show it.
    private func showAppIcon() {
        guard Bundle.main.bundleURL.pathExtension != "app",
              let url = Bundle.module.url(forResource: "AppIcon", withExtension: "png"),
              let icon = NSImage(contentsOf: url) else { return }
        NSApp.applicationIconImage = icon
    }

    /// Another Mirror Wall already running from any copy of the app, if there is one.
    private static func otherRunningCopy() -> NSRunningApplication? {
        guard let bundleID = Bundle.main.bundleIdentifier else { return nil }
        let me = ProcessInfo.processInfo.processIdentifier
        return NSRunningApplication.runningApplications(withBundleIdentifier: bundleID)
            .first { $0.processIdentifier != me && !$0.isTerminated }
    }

    /// Ctrl-C or kill would otherwise end the app without stopping its uxplay processes,
    /// leaving them holding the slots' ports and names, or finishing its recordings.
    private func stopReceiversOnSignals() {
        for signalNumber in [SIGINT, SIGTERM, SIGHUP] {
            signal(signalNumber, SIG_IGN)
            let source = DispatchSource.makeSignalSource(signal: signalNumber, queue: .main)
            source.setEventHandler { [weak self] in
                self?.shutDown()
                exit(0)
            }
            source.resume()
            signalSources.append(source)
        }
    }

    func applicationWillTerminate(_ notification: Notification) {
        shutDown()
    }

    /// Stops the receivers and feeds and gives all pending movie files time to finish.
    private func shutDown() {
        store.streamDeckSetup.cancel()
        store.streamDeck.stop()
        store.prepareForTermination()
        store.stopAllRecordings()
        store.stopAll()
        WindowFeedStore.shared.stopAll()
        ReceiverProcess.stops.waitForAll()
        SlotRecorder.waitForFinishes()
    }

    /// Clicking the Dock icon brings back the main window, even when it's minimized and slots'
    /// own windows are open. With "Open to the Stage" on, it brings back the Stage instead.
    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        if Self.opensToStage { store.showStage() } else { MainWindow.show() }
        return false
    }

    private static var opensToStage: Bool {
        UserDefaults.standard.bool(forKey: SlotStore.opensToStageKey)
    }

    /// Closing the wall quits Mirror Wall, unless its menu bar icon is there to bring it back.
    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool {
        !UserDefaults.standard.bool(forKey: SlotStore.menuBarIconKey)
    }
}

/// Mirror Wall › About Mirror Wall: the standard panel, plus which code the build came from
/// (linked), so two Macs' copies can be told apart, and what changed in it (CHANGELOG.md's
/// newest entry, which scripts/build-app.sh copies into the app).
@MainActor
enum AboutPanel {
    static let repository = "https://github.com/justfortonks/mirror-wall"

    static func show() {
        let info = Bundle.main.infoDictionary ?? [:]
        let small = NSFont.systemFont(ofSize: NSFont.smallSystemFontSize)
        let plain: [NSAttributedString.Key: Any] = [.font: small, .foregroundColor: NSColor.secondaryLabelColor]
        let credits = NSMutableAttributedString()
        func add(_ text: String, link: String? = nil, bold: Bool = false) {
            var attributes = plain
            if let link, let url = URL(string: link) { attributes[.link] = url }
            if bold { attributes[.font] = NSFont.boldSystemFont(ofSize: NSFont.smallSystemFontSize) }
            credits.append(NSAttributedString(string: text, attributes: attributes))
        }

        if let commit = info["MirrorWallCommit"] as? String, let built = info["MirrorWallBuilt"] as? String {
            add("Built \(built) from commit ")
            let full = info["MirrorWallCommitFull"] as? String
            add(commit, link: full.map { "\(repository)/commit/\($0)" })
            add(".")
        } else {
            add("Development build, run from the source folder.")
        }

        if let url = Bundle.main.url(forResource: "CHANGELOG", withExtension: "md"),
           let markdown = try? String(contentsOf: url, encoding: .utf8),
           let entry = ChangeLogEntry.latest(in: markdown) {
            add("\n\nWhat's new: \(entry.heading)\n", bold: true)
            for item in entry.items {
                add("• \(item)\n")
            }
            add("\n")
        } else {
            add("\n\n")
        }
        add("Full change log", link: "\(repository)/blob/main/CHANGELOG.md")

        NSApp.orderFrontStandardAboutPanel(options: [.credits: credits])
        NSApp.activate(ignoringOtherApps: true)
    }
}

/// Brings back the main window from anywhere: the Window menu, the Dock icon, or a slot's own window.
@MainActor
enum MainWindow {
    /// SwiftUI's action for reopening the main window if it was closed; set by the menu item.
    static var open: OpenWindowAction?

    static var window: NSWindow? {
        NSApp.windows.first { $0.identifier?.rawValue.hasPrefix("main") == true }
    }

    static func show() {
        if let window {
            if window.isMiniaturized { window.deminiaturize(nil) }
            window.makeKeyAndOrderFront(nil)
        } else {
            open?(id: "main")
        }
        NSApp.activate(ignoringOtherApps: true)
    }

    /// Closes the wall without quitting (the Stage stays open).
    static func hide() {
        window?.close()
    }
}

/// Hands SwiftUI's window opener to `MainWindow` as soon as the wall appears, so Show Wall on the
/// Stage or a slot's own window can reopen a closed wall even if the Window menu was never opened.
private struct MainWindowOpener: ViewModifier {
    @Environment(\.openWindow) private var openWindow

    func body(content: Content) -> some View {
        content.onAppear { MainWindow.open = openWindow }
    }
}

struct ShowMainWindowButton: View {
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        Button("Show Wall") {
            MainWindow.open = openWindow
            MainWindow.show()
        }
        .keyboardShortcut("0")
        .onAppear { MainWindow.open = openWindow }
    }
}
