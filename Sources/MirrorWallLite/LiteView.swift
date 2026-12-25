import AVFoundation
import SwiftUI

struct LiteView: View {
    @ObservedObject var session: LiteSession

    var body: some View {
        VStack(spacing: 0) {
            ZStack {
                Color.black
                if let pairing = session.pairing {
                    pairingScreen(pairing)
                } else {
                    phoneContent
                }
            }
            Divider()
            bar
        }
        .contextMenu { actions }
        .preferredColorScheme(.dark)
    }

    @ViewBuilder private var phoneContent: some View {
        switch session.phase {
        case .waiting, .disconnected:
            waiting
        case .connecting:
            Text("Connecting…")
        case .live, .paused:
            let paused = session.phase == .paused
            ZStack {
                if session.hasPicture {
                    LitePictureView(renderer: session.renderer).opacity(paused ? 0.45 : 1)
                }
                if paused {
                    Text("Phone screen is off")
                        .padding(.horizontal, 12)
                        .padding(.vertical, 8)
                        .background(.black.opacity(0.75), in: RoundedRectangle(cornerRadius: 8))
                } else if !session.hasPicture {
                    Text("Connecting…")
                }
            }
        case .failed(let reason):
            VStack(spacing: 12) {
                Text("Mirror Wall Lite couldn’t start").font(.title2.bold())
                Text(reason).foregroundStyle(.secondary).lineLimit(1)
                Button("Try Again", action: session.tryAgain)
            }
            .padding(20)
        }
    }

    private func pairingScreen(_ pairing: LiteSession.Pairing) -> some View {
        VStack(spacing: 14) {
            Text("Pair \(pairing.phoneName)").font(.title2.bold())
            Text("Enter this code on your Android phone")
            digits(pairing.code)
            Text("Only pair a phone you have in your hand.")
                .font(.footnote)
                .foregroundStyle(.secondary)
        }
        .padding(20)
        .multilineTextAlignment(.center)
    }

    private func digits(_ value: String) -> some View {
        Text(verbatim: value)
            .font(.system(size: 62, weight: .semibold, design: .monospaced))
            .tracking(10)
            .padding(.leading, 10)
            .minimumScaleFactor(0.65)
            .lineLimit(1)
    }

    private var waiting: some View {
        VStack(spacing: 0) {
            Spacer(minLength: 10)
            VStack(spacing: 14) {
                Text(session.phase == .disconnected ? "Phone disconnected" : "Show your phone here")
                    .font(.title2.bold())
                VStack(alignment: .leading, spacing: 12) {
                    Text("1.  On your iPhone, open Control Center › Screen Mirroring")
                    Text("2.  Pick \(Text(verbatim: session.receiverName).fontWeight(.semibold))")
                    Text("3.  Enter this PIN")
                }
                .multilineTextAlignment(.leading)
                .frame(maxWidth: 350, alignment: .leading)
                digits(session.pin)
                VStack(spacing: 5) {
                    Text("Your phone and this computer need to be on the same Wi-Fi.")
                    Text("On Android, open Mirror Wall Cast and pick \(Text(verbatim: session.receiverName).fontWeight(.semibold)).")
                }
                .font(.footnote)
                .foregroundStyle(.secondary)
                if session.showsNetworkHint {
                    Text("Not in the list on your iPhone? Allow Mirror Wall Lite in System Settings › Privacy & Security › Local Network.")
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                }
            }
            Spacer(minLength: 10)
            Text(verbatim: session.version)
                .font(.caption2)
                .foregroundStyle(.tertiary)
        }
        .padding(20)
        .multilineTextAlignment(.center)
    }

    private var bar: some View {
        VStack(spacing: 5) {
            HStack(spacing: 8) {
                actions
                Spacer(minLength: 0)
                if let since = session.recordingSince {
                    TimelineView(.periodic(from: since, by: 1)) { timeline in
                        let seconds = max(0, Int(timeline.date.timeIntervalSince(since)))
                        HStack(spacing: 5) {
                            Circle().fill(.red).frame(width: 7, height: 7)
                            Text("\(seconds / 60):\(String(format: "%02d", seconds % 60))")
                                .monospacedDigit()
                        }
                    }
                }
            }
            if let message = session.saveMessage {
                Text(verbatim: message)
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
        }
        .font(.callout)
        .padding(.horizontal, 10)
        .padding(.vertical, 7)
        .background(.background)
    }

    @ViewBuilder private var actions: some View {
        Button("Take Screenshot", action: session.takeScreenshot)
            .disabled(!session.hasPicture || session.choosingFolder)
        Button(session.recordTitle, action: session.toggleRecording)
            .disabled(session.choosingFolder)
    }
}

/// Aspect-fitting video goes straight to a display layer, independently of SwiftUI updates.
private struct LitePictureView: NSViewRepresentable {
    let renderer: H264Renderer

    func makeCoordinator() -> H264Renderer { renderer }

    func makeNSView(context: Context) -> PictureHost {
        PictureHost(renderer: renderer)
    }

    func updateNSView(_ view: PictureHost, context: Context) {}

    static func dismantleNSView(_ view: PictureHost, coordinator: H264Renderer) {
        if let layer = view.layer as? AVSampleBufferDisplayLayer { coordinator.removeLayer(layer) }
    }

    final class PictureHost: NSView {
        init(renderer: H264Renderer) {
            super.init(frame: .zero)
            wantsLayer = true
            layer = renderer.makeLayer()
        }

        required init?(coder: NSCoder) { nil }

        // Let the SwiftUI content above the display layer receive the context-menu click.
        override func hitTest(_ point: NSPoint) -> NSView? { nil }
    }
}
