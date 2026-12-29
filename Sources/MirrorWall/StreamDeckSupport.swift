import AppKit
import Combine
import MirrorCore

@MainActor
final class StreamDeckSupport: ObservableObject {
    @Published private(set) var install = StreamDeckSetup.InstallWait.idle
    @Published private(set) var prompting = false

    private let control: StreamDeckControl
    private var attempt: UUID?
    private var opening = false
    private var pollTask: Task<Void, Never>?

    init(control: StreamDeckControl) {
        self.control = control
    }

    func setEnabled(_ on: Bool) {
        guard on else {
            cancel()
            control.setEnabled(false)
            return
        }
        guard !control.enabled, !prompting, !opening, !install.isWaiting else { return }
        install.cancel()
        prompting = true
        defer { prompting = false }

        let workspace = NSWorkspace.shared
        let appURL = workspace.urlForApplication(withBundleIdentifier: "com.elgato.StreamDeck")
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
            return Self.pluginVersion(in: url.deletingLastPathComponent())
        }
        let decision = StreamDeckSetup.decide(app: app, installedPlugin: Self.installedPlugin(), bundledPlugin: bundled)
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
                open(plugin, with: appURL, version: bundled)
            } else {
                workspace.open(LatestRelease.pageURL)
            }
        case .ready:
            control.setEnabled(true)
        }
    }

    func cancel() {
        pollTask?.cancel()
        pollTask = nil
        attempt = nil
        install.cancel()
    }

    private func open(_ plugin: URL, with app: URL, version: StreamDeckSetup.Version) {
        let id = UUID()
        attempt = id
        opening = true
        install.begin(version: version, now: ProcessInfo.processInfo.systemUptime)
        NSWorkspace.shared.open([plugin], withApplicationAt: app, configuration: .init()) { [weak self] app, error in
            let opened = app != nil && error == nil
            DispatchQueue.main.async { [weak self] in
                guard let self else { return }
                self.opening = false
                guard self.attempt == id, !opened else { return }
                self.cancel()
                let alert = NSAlert()
                alert.messageText = "Mirror Wall couldn't open the Stream Deck plugin."
                alert.alertStyle = .warning
                alert.addButton(withTitle: "OK")
                NSApp.activate(ignoringOtherApps: true)
                alert.runModal()
            }
        }
        pollTask = Task { [weak self] in
            while !Task.isCancelled {
                do { try await Task.sleep(for: .seconds(1)) }
                catch { return }
                guard let self, self.attempt == id else { return }
                var next = self.install
                let installed = self.opening ? nil : Self.installedPlugin()
                let ready = next.poll(installed: installed, now: ProcessInfo.processInfo.systemUptime)
                if ready { self.control.setEnabled(true) }
                if next != self.install { self.install = next }
                if !next.isWaiting {
                    self.attempt = nil
                    self.pollTask = nil
                    return
                }
            }
        }
    }

    private static func installedPlugin() -> StreamDeckSetup.Version? {
        let folder = FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Application Support/com.elgato.StreamDeck/Plugins")
            .appendingPathComponent(StreamDeckSetup.pluginFolder)
        return pluginVersion(in: folder)
    }

    private static func pluginVersion(in folder: URL) -> StreamDeckSetup.Version? {
        guard let data = try? Data(contentsOf: folder.appendingPathComponent("manifest.json")) else { return nil }
        return StreamDeckSetup.manifestVersion(data)
    }
}
