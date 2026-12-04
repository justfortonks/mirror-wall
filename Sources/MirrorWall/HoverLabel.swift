import AppKit
import SwiftUI

extension View {
    /// Shows `text` in a small label under this view a moment after the pointer rests on it, in
    /// place of the system's tooltip. The system's only appears when Mirror Wall is the front app,
    /// waits a second or two and cuts long text short; this one is drawn by Mirror Wall, so it
    /// appears the same way on the Stage's bar and in its controls window, shows all of the text,
    /// and (like the Windows app's) wraps it.
    func hoverLabel(_ text: String) -> some View {
        background(HoverLabelAnchor(text: text))
    }
}

extension EnvironmentValues {
    /// False while the views are there but not showing (the Stage's bar between fades), so a
    /// resting pointer doesn't bring up a label for something nobody can see.
    var hoverLabelsEnabled: Bool {
        get { self[HoverLabelsEnabledKey.self] }
        set { self[HoverLabelsEnabledKey.self] = newValue }
    }
}

private struct HoverLabelsEnabledKey: EnvironmentKey {
    static let defaultValue = true
}

/// Sits behind the view that has the label and watches the pointer over it.
private struct HoverLabelAnchor: NSViewRepresentable {
    let text: String

    func makeNSView(context: Context) -> HoverLabelAnchorView { HoverLabelAnchorView() }

    func updateNSView(_ view: HoverLabelAnchorView, context: Context) {
        view.text = text
        view.isEnabled = context.environment.hoverLabelsEnabled
    }
}

private final class HoverLabelAnchorView: NSView {
    /// A moment, like the system's, but shorter: the bar fades away when the pointer stops
    /// elsewhere, so the label should come before that.
    private static let delay: Duration = .milliseconds(400)

    var text = "" {
        didSet {
            // What it says changed (for example after a click), so what's showing is out of date.
            if text != oldValue { HoverLabel.shared.hide(for: self) }
        }
    }
    var isEnabled = true {
        didSet {
            guard !isEnabled else { return }
            pending?.cancel()
            HoverLabel.shared.hide(for: self)
        }
    }
    private var area: NSTrackingArea?
    private var pending: Task<Void, Never>?

    /// Never takes a click: the view in front of it does.
    override func hitTest(_ point: NSPoint) -> NSView? { nil }

    override func updateTrackingAreas() {
        super.updateTrackingAreas()
        if let area { removeTrackingArea(area) }
        // Always, not only in the key window: the controls' own window is often not the key one.
        let new = NSTrackingArea(rect: .zero, options: [.mouseEnteredAndExited, .activeAlways, .inVisibleRect], owner: self, userInfo: nil)
        addTrackingArea(new)
        area = new
    }

    override func mouseEntered(with event: NSEvent) {
        pending?.cancel()
        pending = Task { @MainActor [weak self] in
            try? await Task.sleep(for: Self.delay)
            guard !Task.isCancelled, let self, isEnabled, !text.isEmpty, let window, window.isVisible else { return }
            let frame = window.convertToScreen(convert(bounds, to: nil))
            HoverLabel.shared.show(text, below: frame, for: self)
        }
    }

    override func mouseExited(with event: NSEvent) {
        pending?.cancel()
        HoverLabel.shared.hide(for: self)
    }

    override func viewWillMove(toWindow newWindow: NSWindow?) {
        pending?.cancel()
        HoverLabel.shared.hide(for: self)
        super.viewWillMove(toWindow: newWindow)
    }
}

/// The one label on screen: a small window that never takes the mouse or the keyboard. Kept out of
/// screen sharing and recordings where macOS allows it, like the Stage's controls window.
@MainActor
final class HoverLabel {
    static let shared = HoverLabel()

    private let panel: NSPanel
    private let content = HoverLabelContent()
    /// Whichever view the label is showing for, so only that one can hide it.
    private weak var owner: NSView?
    private var monitor: Any?

    private init() {
        panel = NSPanel(contentRect: .zero, styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: true)
        panel.contentView = content
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = true
        panel.ignoresMouseEvents = true
        panel.hidesOnDeactivate = false
        panel.isReleasedWhenClosed = false
        panel.level = .popUpMenu
        panel.sharingType = .none
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .transient, .ignoresCycle]
    }

    /// Shows `text` under `anchor` (a rectangle in screen coordinates), or above it when there's no
    /// room below, kept inside the screen.
    func show(_ text: String, below anchor: NSRect, for view: NSView) {
        owner = view
        content.text = text
        let size = HoverLabelContent.size(of: text)
        let screen = NSScreen.screens.first { $0.frame.contains(NSPoint(x: anchor.midX, y: anchor.midY)) } ?? NSScreen.main
        let visible = screen?.visibleFrame ?? NSRect(x: 0, y: 0, width: 10_000, height: 10_000)
        var origin = NSPoint(x: anchor.minX, y: anchor.minY - size.height - 6)
        if origin.y < visible.minY + 4 { origin.y = anchor.maxY + 6 }
        origin.x = max(visible.minX + 4, min(origin.x, visible.maxX - size.width - 4))
        panel.setFrame(NSRect(origin: origin, size: size), display: true)
        content.needsDisplay = true
        panel.invalidateShadow()
        panel.orderFrontRegardless()
        if monitor == nil {
            // A click, a scroll or a key means the person is doing something, not reading.
            monitor = NSEvent.addLocalMonitorForEvents(matching: [.leftMouseDown, .rightMouseDown, .otherMouseDown, .scrollWheel, .keyDown]) { [weak self] event in
                MainActor.assumeIsolated { self?.hideNow() }
                return event
            }
        }
    }

    /// Hides it if it's showing for `view`.
    func hide(for view: NSView) {
        guard owner === view else { return }
        hideNow()
    }

    private func hideNow() {
        owner = nil
        panel.orderOut(nil)
        if let monitor {
            NSEvent.removeMonitor(monitor)
            self.monitor = nil
        }
    }
}

/// The label's picture: dark rounded box, white text. Measured and drawn with the same text
/// options, so what's measured is what's drawn.
private final class HoverLabelContent: NSView {
    private static let font = NSFont.systemFont(ofSize: 12, weight: .medium)
    private static let attributes: [NSAttributedString.Key: Any] = [.font: font, .foregroundColor: NSColor.white]
    private static let options: NSString.DrawingOptions = [.usesLineFragmentOrigin, .usesFontLeading]
    private static let maxTextWidth: CGFloat = 320
    private static let inset = NSSize(width: 10, height: 6)

    var text = ""

    static func size(of text: String) -> NSSize {
        let box = (text as NSString).boundingRect(
            with: NSSize(width: maxTextWidth, height: .greatestFiniteMagnitude),
            options: options,
            attributes: attributes
        )
        return NSSize(width: ceil(box.width) + inset.width * 2, height: ceil(box.height) + inset.height * 2)
    }

    override var isFlipped: Bool { true }

    override func draw(_ dirtyRect: NSRect) {
        let path = NSBezierPath(roundedRect: bounds.insetBy(dx: 0.5, dy: 0.5), xRadius: 8, yRadius: 8)
        NSColor(white: 0.1, alpha: 0.97).setFill()
        path.fill()
        NSColor(white: 1, alpha: 0.16).setStroke()
        path.lineWidth = 1
        path.stroke()
        let rect = NSRect(
            x: Self.inset.width,
            y: Self.inset.height,
            width: bounds.width - Self.inset.width * 2,
            height: bounds.height - Self.inset.height * 2
        )
        (text as NSString).draw(with: rect, options: Self.options, attributes: Self.attributes)
    }
}
