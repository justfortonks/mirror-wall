import AppKit
import CryptoKit
import Foundation
import MirrorCore
import SwiftUI

/// This Mac's long-term Mirror Wall Cast key: paired phones know the Mac by it, and it signs every
/// secure connection. Made the first time it's needed and kept in
/// ~/Library/Application Support/Mirror Wall/cast-identity.key, readable only by this user. (Not
/// the Keychain: the app is signed ad hoc, so each update would be a stranger to its own item.)
enum CastIdentity {
    static let key: P256.Signing.PrivateKey = load()
    static let publicKey: [UInt8] = Array(key.publicKey.x963Representation)
    /// The fingerprint phones list in their hello's `known` when they're paired with this Mac.
    static let fingerprint: String = Data(CastSecurity.fingerprint(publicKey)).base64EncodedString()

    private static var file: URL {
        MirrorWallStorage.applicationSupportFolder.appendingPathComponent("cast-identity.key")
    }

    private static func load() -> P256.Signing.PrivateKey {
        if let data = try? Data(contentsOf: file), let key = try? P256.Signing.PrivateKey(rawRepresentation: data) {
            return key
        }
        let key = P256.Signing.PrivateKey()
        // Without a saved key, phones paired this session have to pair again after a relaunch.
        try? FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
        FileManager.default.createFile(atPath: file.path, contents: key.rawRepresentation, attributes: [.posixPermissions: 0o600])
        return key
    }
}

/// An Android phone paired with this Mac (Settings › Phones › Android phones).
struct PairedPhone: Codable, Identifiable, Equatable {
    /// The phone's long-term public key, base64: what it's known by.
    var key: String
    var name: String
    var model: String
    var deviceID: String
    var pairedAt: Date

    var id: String { key }
}

/// The pairing setting and the saved keys and device IDs of paired Android phones.
struct CastTrust: Equatable {
    var requirePairing = false
    var pairedKeys: Set<String> = []
    var pairedDeviceIDs: Set<String> = []

    func decision(for hello: CastHello) -> CastSecurity.ConnectionDecision {
        CastSecurity.connectionDecision(for: hello, requirePairing: requirePairing, pairedKeys: pairedKeys,
                                        pairedDeviceIDs: pairedDeviceIDs, computerFingerprint: CastIdentity.fingerprint)
    }
}

extension CastServer {
    /// Full Mirror Wall keeps its identity across launches, loaded only when needed.
    convenience init(port: UInt16, name: String, requestPairingCooldown: RequestPairingCooldown,
                     onConnection: @escaping (CastConnection) -> Void) {
        self.init(port: port, name: name, requestPairingCooldown: requestPairingCooldown,
                  signingKey: { CastIdentity.key }, onConnection: onConnection)
    }
}

/// What the pairing window shows for one phone, and how to cancel it.
struct CastPairingPrompt {
    let phoneName: String
    let phoneModel: String
    let code: Int
    /// Turns the phone away; the window is already closing.
    let cancel: () -> Void
}

/// The window a slot shows while an Android phone pairs: the code as a QR code to scan with Mirror
/// Wall Cast, and the six digits under it to type instead. It closes itself when pairing ends.
@MainActor
final class CastPairingWindow {
    private let window: NSPanel
    private var cancelled: (() -> Void)?
    private var closeObserver: NSObjectProtocol?

    init(phoneName: String, phoneModel: String, slotName: String, code: Int, onCancel: @escaping () -> Void) {
        cancelled = onCancel
        window = NSPanel(
            contentRect: NSRect(x: 0, y: 0, width: 380, height: 480),
            styleMask: [.titled, .closable],
            backing: .buffered,
            defer: false
        )
        window.title = "Pair \(phoneName)"
        window.isReleasedWhenClosed = false
        window.level = .floating
        let view = CastPairingView(
            phoneName: phoneName,
            phoneModel: phoneModel,
            slotName: slotName,
            code: code,
            qr: QRCodeImage.make(for: CastSecurity.pairLink(code: code)),
            cancel: { [weak self] in self?.cancel(closing: true) }
        )
        window.contentView = NSHostingView(rootView: view)
        window.setContentSize(window.contentView?.fittingSize ?? NSSize(width: 380, height: 480))
        closeObserver = NotificationCenter.default.addObserver(forName: NSWindow.willCloseNotification, object: window, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.cancel(closing: false) }
        }
        window.center()
        NSApp.activate()
        window.makeKeyAndOrderFront(nil)
    }

    /// Closes the window without cancelling: pairing finished or the phone left.
    func dismiss() {
        cancelled = nil
        stopObserving()
        window.close()
    }

    /// The Cancel button (`closing` the window) or the window's close button.
    private func cancel(closing: Bool) {
        guard let action = cancelled else { return }
        cancelled = nil
        stopObserving()
        if closing { window.close() }
        action()
    }

    private func stopObserving() {
        if let closeObserver { NotificationCenter.default.removeObserver(closeObserver) }
        closeObserver = nil
    }
}

private struct CastPairingView: View {
    let phoneName: String
    let phoneModel: String
    let slotName: String
    let code: Int
    let qr: NSImage?
    let cancel: () -> Void

    var body: some View {
        VStack(spacing: 14) {
            Text("Pair \(phoneName) with \(slotName)")
                .font(.headline)
                .multilineTextAlignment(.center)
            Text("On the phone, tap Scan QR Code in Mirror Wall Cast and point it here.")
                .multilineTextAlignment(.center)
                .fixedSize(horizontal: false, vertical: true)
            if let qr {
                Image(nsImage: qr)
                    .interpolation(.none)
                    .accessibilityLabel("Pairing QR code")
            }
            Text("Can't scan it? Type this code on the phone instead:")
                .font(.callout)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
            Text(CastSecurity.formatCode(code))
                .font(.system(size: 34, weight: .semibold, design: .monospaced))
                .textSelection(.enabled)
            Text("\(phoneModel.isEmpty ? "Android phone" : phoneModel). Pair only a phone you have in your hand. Once paired, it connects without a code, encrypted.")
                .font(.caption)
                .foregroundStyle(.secondary)
                .multilineTextAlignment(.center)
                .fixedSize(horizontal: false, vertical: true)
            Button("Cancel", action: cancel)
                .keyboardShortcut(.cancelAction)
        }
        .padding(22)
        .frame(width: 380)
    }
}
