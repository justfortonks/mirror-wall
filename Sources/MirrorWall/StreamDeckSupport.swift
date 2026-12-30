import AppKit
import Combine
import MirrorCore

@MainActor
final class StreamDeckSupport: ObservableObject {
    private static let declinedUpdateKey = "streamDeckDeclinedUpdate"
    @Published private(set) var install = StreamDeckSetup.InstallWait.idle
    @Published private(set) var prompting = false

    private let control: StreamDeckControl
    private var attempt: UUID?
    private var launchTask: Task<Void, Never>?
    private var pollTask: Task<Void, Never>?

    init(control: StreamDeckControl) {
        self.control = control
    }

    func offerLaunchUpdate(when canPrompt: @escaping @MainActor () -> Bool) {
        guard control.enabled, launchTask == nil else { return }
        launchTask = Task { [weak self] in
            while !Task.isCancelled {
                guard let self, self.control.enabled else { return }
                if canPrompt(), self.canShowDialog, !self.install.isWaiting {
                    // From a task, the pop-up would hold up the main queue, phones connecting included, until it's answered.
                    let done = await withCheckedContinuation { answer in
                        performInMainRunLoop { answer.resume(returning: self.tryLaunchUpdate(when: canPrompt)) }
                    }
                    if done {
                        self.launchTask = nil
                        return
                    }
                }
                do { try await Task.sleep(for: .seconds(1)) }
                catch { return }
            }
        }
    }

    private var hasModalDialog: Bool {
        prompting || NSApp.modalWindow != nil || NSApp.windows.contains { $0.attachedSheet != nil }
    }

    private var canShowDialog: Bool {
        NSApp.isActive && !hasModalDialog && !BetaNotesWindow.isOpen
            && NSWorkspace.shared.frontmostApplication?.processIdentifier == ProcessInfo.processInfo.processIdentifier
            && !NSApp.windows.contains { window in
                window.isVisible && (window.delegate is MacWindowPickerController ||
                    (window is NSPanel && !window.styleMask.contains(.nonactivatingPanel)))
            }
    }

    // False if the pop-up has to wait.
    private func tryLaunchUpdate(when canPrompt: @MainActor () -> Bool) -> Bool {
        let (decision, appURL, _, plugin, bundled, content) = Self.findSetup()
        let defaults = UserDefaults.standard
        guard let id = StreamDeckSetup.launchUpdateID(enabled: control.enabled, decision: decision,
                  bundledPlugin: bundled, bundledContent: content, declined: defaults.string(forKey: Self.declinedUpdateKey)),
              let appURL, let plugin, let bundled else { return true }
        guard canPrompt(), canShowDialog, !install.isWaiting else { return false }

        prompting = true
        defer { prompting = false }
        let alert = NSAlert()
        alert.alertStyle = .warning
        alert.messageText = "Update the Stream Deck plugin?"
        alert.informativeText = "This version of Mirror Wall comes with a newer Stream Deck plugin. Do you want to update it now?\n\nThe Stream Deck app may ask you to confirm."
        alert.addButton(withTitle: "Update")
        let later = alert.addButton(withTitle: "Not Now")
        later.keyEquivalent = "\u{1b}"
        if alert.runModal() == .alertFirstButtonReturn {
            open(plugin, with: appURL, version: bundled, updating: true, atLaunch: true)
        } else {
            defaults.set(id, forKey: Self.declinedUpdateKey)
        }
        return true
    }

    func setEnabled(_ on: Bool) {
        guard on else {
            cancel()
            control.setEnabled(false)
            return
        }
        guard !control.enabled, !prompting, !install.isWaiting else { return }
        install.cancel()
        prompting = true
        defer { prompting = false }

        let workspace = NSWorkspace.shared
        let (decision, appURL, appVersion, plugin, bundled, _) = Self.findSetup()
        switch decision {
        case .appMissing, .appTooOld:
            let missing = decision == .appMissing
            let title = missing ? "Stream Deck app needed" : "Stream Deck app needs an update"
            let text = missing
                ? "Stream Deck support needs Elgato's Stream Deck app, version 7.1 or later, and it isn't installed on this Mac."
                : "Stream Deck support needs Elgato's Stream Deck app, version 7.1 or later. This Mac has version \(appVersion ?? "")."
            let hint = missing
                ? "Install it from Elgato's site, then turn this on again. Mirror Wall will then offer to install its plugin."
                : "Update it from Elgato's site, then turn this on again."
            if StagePrompt.confirm(title: title, message: text + "\n\n" + hint, button: "Open Elgato's Site") {
                workspace.open(StreamDeckSetup.downloadsURL)
            }
        case .installPlugin, .updatePlugin:
            let update = decision == .updatePlugin
            let title = update ? "Update the Stream Deck plugin?" : "Install the Stream Deck plugin?"
            let text = update
                ? "Stream Deck support needs a newer version of the Mirror Wall plugin. Do you want to update it now?"
                : "Stream Deck support needs the Mirror Wall plugin in Elgato's Stream Deck app. Do you want to install it now?"
            let button = bundled == nil ? "Get the Plugin" : (update ? "Update" : "Install")
            guard StagePrompt.confirm(title: title, message: text + "\n\nThe Stream Deck app may ask you to confirm.", button: button)
            else { return }
            if let plugin, let bundled, let appURL {
                open(plugin, with: appURL, version: bundled, updating: update)
            } else {
                workspace.open(LatestRelease.pageURL)
            }
        case .ready:
            control.setEnabled(true)
        }
    }

    func cancel() {
        launchTask?.cancel()
        launchTask = nil
        pollTask?.cancel()
        pollTask = nil
        attempt = nil
        install.cancel()
    }

    private func open(_ plugin: URL, with app: URL, version: StreamDeckSetup.Version, updating: Bool, atLaunch: Bool = false) {
        let id = UUID()
        attempt = id
        install.begin(version: version, now: ProcessInfo.processInfo.systemUptime, updating: atLaunch)
        NSWorkspace.shared.open([plugin], withApplicationAt: app, configuration: .init()) { [weak self] app, error in
            let opened = app != nil && error == nil
            DispatchQueue.main.async { [weak self] in
                guard let self, self.attempt == id, !opened else { return }
                self.pollTask?.cancel()
                self.install.cancel()
                self.pollTask = Task { [weak self] in
                    while !Task.isCancelled {
                        guard let self, self.attempt == id else { return }
                        let done = await withCheckedContinuation { answer in
                            performInMainRunLoop {
                                guard self.attempt == id else { answer.resume(returning: true); return }
                                guard atLaunch ? self.canShowDialog : !self.hasModalDialog,
                                      !updating || !self.control.isStageOpen else {
                                    answer.resume(returning: false)
                                    return
                                }
                                self.attempt = nil
                                self.pollTask = nil
                                self.showOpenFailure(activate: !atLaunch)
                                answer.resume(returning: true)
                            }
                        }
                        if done { return }
                        do { try await Task.sleep(for: .seconds(1)) }
                        catch { return }
                    }
                }
            }
        }
        pollTask = Task { [weak self] in
            while !Task.isCancelled {
                do { try await Task.sleep(for: .seconds(1)) }
                catch { return }
                guard let self, self.attempt == id else { return }
                var next = self.install
                let enable = next.enablesSupportOnSuccess
                let ready = next.poll(installed: Self.pluginVersion(in: Self.installedFolder),
                                      now: ProcessInfo.processInfo.systemUptime)
                if ready && enable { self.control.setEnabled(true) }
                if next != self.install { self.install = next }
                if !next.isWaiting {
                    self.attempt = nil
                    self.pollTask = nil
                    return
                }
            }
        }
    }

    private func showOpenFailure(activate: Bool) {
        prompting = true
        defer { prompting = false }
        let alert = NSAlert()
        alert.messageText = "Mirror Wall couldn't open the Stream Deck plugin."
        alert.alertStyle = .warning
        alert.addButton(withTitle: "OK")
        if activate { NSApp.activate(ignoringOtherApps: true) }
        alert.runModal()
    }

    private static var installedFolder: URL {
        FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Application Support/com.elgato.StreamDeck/Plugins")
            .appendingPathComponent(StreamDeckSetup.pluginFolder)
    }

    private static func findSetup() -> (StreamDeckSetup.Decision, URL?, String?, URL?, StreamDeckSetup.Version?, String?) {
        let appURL = NSWorkspace.shared.urlForApplication(withBundleIdentifier: "com.elgato.StreamDeck")
        let appVersion = appURL.flatMap { url -> String? in
            guard let data = try? Data(contentsOf: url.appendingPathComponent("Contents/Info.plist")),
                  let plist = try? PropertyListSerialization.propertyList(from: data, format: nil),
                  let info = plist as? [String: Any] else { return nil }
            return info["CFBundleShortVersionString"] as? String
        }
        let app: StreamDeckSetup.App = appURL == nil ? .notInstalled : .installed(appVersion.flatMap(StreamDeckSetup.Version.init))
        let folder = Bundle.main.resourceURL?.appendingPathComponent("stream-deck")
        let plugin = folder?.appendingPathComponent(StreamDeckSetup.pluginFile)
        let bundled = plugin.flatMap { url -> StreamDeckSetup.Version? in
            guard (try? url.resourceValues(forKeys: [.isRegularFileKey]).isRegularFile) == true else { return nil }
            return pluginVersion(in: url.deletingLastPathComponent())
        }
        let content = folder.flatMap { contentID(in: $0) }
        let decision = StreamDeckSetup.decide(app: app, installedPlugin: pluginVersion(in: installedFolder),
                                              bundledPlugin: bundled, installedContent: contentID(in: installedFolder),
                                              bundledContent: content)
        return (decision, appURL, appVersion, plugin, bundled, content)
    }

    private static func contentID(in folder: URL) -> String? {
        let id = try? String(contentsOf: folder.appendingPathComponent("content.txt"), encoding: .utf8)
            .trimmingCharacters(in: .whitespacesAndNewlines)
        return id?.isEmpty == false ? id : nil
    }

    private static func pluginVersion(in folder: URL) -> StreamDeckSetup.Version? {
        guard let data = try? Data(contentsOf: folder.appendingPathComponent("manifest.json")) else { return nil }
        return StreamDeckSetup.manifestVersion(data)
    }
}
