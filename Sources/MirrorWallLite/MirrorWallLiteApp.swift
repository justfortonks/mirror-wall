import AppKit
import SwiftUI

@main
struct MirrorWallLiteApp {
    @MainActor
    static func main() {
        let arguments = CommandLine.arguments
        if arguments.count >= 3, arguments[1] == LiteReceiverSupervisor.flag {
            exit(LiteReceiverSupervisor.run(executable: arguments[2], arguments: Array(arguments.dropFirst(3))))
        }

        let run: LiteRun?
        do {
            run = try LiteRun.acquire()
            guard run != nil else {
                DistributedNotificationCenter.default().postNotificationName(
                    LiteRun.bringForward, object: nil, userInfo: nil, deliverImmediately: true
                )
                return
            }
        } catch {
            // The window can show the startup error and let the user try again.
            run = nil
        }
        let castTest = LiteCastTest.atLaunch(arguments: arguments, environment: ProcessInfo.processInfo.environment)
        // Run the same session and decoder in a test environment without WindowServer access.
        if let castTest, arguments.contains("--headless") {
            let session = LiteSession(run: run, castTest: castTest)
            castTest.quit = { [weak session] in
                session?.quit()
                exit(0)
            }
            session.tryAgain()
            withExtendedLifetime(session) { RunLoop.main.run() }
            return
        }
        let app = NSApplication.shared
        castTest?.quit = { app.terminate(nil) }
        let delegate = LiteAppDelegate(run: run, castTest: castTest)
        app.setActivationPolicy(.regular)
        app.appearance = NSAppearance(named: .darkAqua)
        app.delegate = delegate
        withExtendedLifetime(delegate) { app.run() }
    }
}

@MainActor
private final class LiteAppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
    private let session: LiteSession
    private var window: NSWindow?
    private var awake: NSObjectProtocol?
    private let screenshot = NSMenuItem(title: "Take Screenshot", action: #selector(takeScreenshot), keyEquivalent: "")
    private let record = NSMenuItem(title: "Record When a Phone Connects", action: #selector(toggleRecording), keyEquivalent: "")

    init(run: LiteRun?, castTest: LiteCastTest?) {
        session = LiteSession(run: run, castTest: castTest)
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        DistributedNotificationCenter.default().addObserver(
            self, selector: #selector(bringForward), name: LiteRun.bringForward, object: nil
        )
        buildMenu()

        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 420, height: 800),
                              styleMask: [.titled, .closable, .miniaturizable, .resizable],
                              backing: .buffered, defer: false)
        window.title = "Mirror Wall Lite"
        window.isRestorable = false
        window.setFrameAutosaveName("")
        window.isReleasedWhenClosed = false
        window.contentMinSize = NSSize(width: 370, height: 500)
        let host = NSHostingController(rootView: LiteView(session: session))
        host.sizingOptions = []
        window.contentViewController = host
        // Installing the controller sizes the window to its smallest content.
        window.setContentSize(NSSize(width: 420, height: 800))
        window.center()
        self.window = window
        session.window = window
        showWindow()
        awake = ProcessInfo.processInfo.beginActivity(options: .idleDisplaySleepDisabled, reason: "Keep mirroring visible")
        session.tryAgain()
    }

    func applicationShouldHandleReopen(_ sender: NSApplication, hasVisibleWindows flag: Bool) -> Bool {
        showWindow()
        return false
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }

    func applicationWillTerminate(_ notification: Notification) {
        session.quit()
        if let awake { ProcessInfo.processInfo.endActivity(awake) }
        DistributedNotificationCenter.default().removeObserver(self)
        if Bundle.main.bundleIdentifier == LiteRun.bundleID {
            UserDefaults.standard.removePersistentDomain(forName: LiteRun.bundleID)
            UserDefaults.standard.synchronize()
        }
    }

    func menuNeedsUpdate(_ menu: NSMenu) {
        screenshot.isEnabled = session.hasPicture && !session.choosingFolder
        record.title = session.recordTitle
        record.isEnabled = !session.choosingFolder
    }

    private func buildMenu() {
        let mainMenu = NSMenu()
        let appItem = NSMenuItem()
        let appMenu = NSMenu()
        appMenu.addItem(withTitle: "Quit Mirror Wall Lite", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "")
        appItem.submenu = appMenu
        mainMenu.addItem(appItem)

        let fileItem = NSMenuItem(title: "File", action: nil, keyEquivalent: "")
        let fileMenu = NSMenu(title: "File")
        fileMenu.autoenablesItems = false
        fileMenu.delegate = self
        screenshot.target = self
        record.target = self
        fileMenu.addItem(screenshot)
        fileMenu.addItem(record)
        fileItem.submenu = fileMenu
        mainMenu.addItem(fileItem)
        NSApp.mainMenu = mainMenu
    }

    @objc private func takeScreenshot() { session.takeScreenshot() }
    @objc private func toggleRecording() { session.toggleRecording() }
    @objc private func bringForward(_ notification: Notification) { showWindow() }

    private func showWindow() {
        if window?.isMiniaturized == true { window?.deminiaturize(nil) }
        window?.makeKeyAndOrderFront(nil)
        NSApp.activate()
    }
}
