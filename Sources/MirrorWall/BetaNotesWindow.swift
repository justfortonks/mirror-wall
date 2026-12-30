import AppKit
import MirrorCore
import SwiftUI

@MainActor
final class BetaNotesWindow: NSPanel {
    private static let lastShownKey = "lastShownBetaNotes"
    private static var openWindow: BetaNotesWindow?

    static var isOpen: Bool { openWindow != nil }

    static func showIfNeeded() {
        guard let build = Updater.current, build.beta != nil,
              let url = Bundle.main.url(forResource: "BETA_NOTES", withExtension: "md"),
              let markdown = try? String(contentsOf: url, encoding: .utf8) else { return }
        let notes = BetaNotes.parse(markdown)
        let defaults = UserDefaults.standard
        guard notes.shouldShow(isBeta: build.beta != nil, lastShown: defaults.string(forKey: lastShownKey)) else { return }

        let window = BetaNotesWindow(build: build, items: notes.items)
        if let wall = MainWindow.window, wall.isVisible, !wall.isMiniaturized {
            window.center(in: wall.frame)
        } else if let screen = NSScreen.main {
            window.center(in: screen.visibleFrame)
        } else {
            window.center()
        }
        openWindow = window
        window.makeKeyAndOrderFront(nil)
        defaults.set(notes.text, forKey: lastShownKey)
    }

    private init(build: BuildNumber, items: [String]) {
        super.init(contentRect: NSRect(x: 0, y: 0, width: 420, height: 100),
                   styleMask: [.titled, .closable], backing: .buffered, defer: false)
        title = "What to Test in \(build.version)"
        isFloatingPanel = false
        hidesOnDeactivate = false
        collectionBehavior.insert(.fullScreenAuxiliary)

        let list = VStack(alignment: .leading, spacing: 8) {
            ForEach(items.indices, id: \.self) { index in
                HStack(alignment: .firstTextBaseline, spacing: 8) {
                    Text("•").accessibilityHidden(true)
                    Text(verbatim: items[index]).fixedSize(horizontal: false, vertical: true)
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.trailing, 12)
        .frame(width: 388)

        let maxListHeight: CGFloat = 328
        let scrolls = NSHostingView(rootView: list).fittingSize.height > maxListHeight
        let content = NSHostingView(rootView: VStack(alignment: .trailing, spacing: 14) {
            if scrolls {
                ScrollView { list }.frame(width: 388, height: maxListHeight)
            } else {
                list
            }
            Button("Done") { [weak self] in self?.close() }
                .keyboardShortcut(.defaultAction)
        }.padding(16))
        contentView = content
        setContentSize(content.fittingSize)
    }

    private func center(in frame: NSRect) {
        setFrameOrigin(NSPoint(x: frame.midX - self.frame.width / 2, y: frame.midY - self.frame.height / 2))
    }

    override func close() {
        // Ordering out avoids the last-window quit path while the wall is tucked away.
        orderOut(nil)
        Self.openWindow = nil
    }

    override func cancelOperation(_ sender: Any?) { close() }
}
