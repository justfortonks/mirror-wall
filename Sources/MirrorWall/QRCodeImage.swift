import AppKit
import CoreImage
import CoreImage.CIFilterBuiltins

/// Draws QR codes for windows that show one (a slot's Android Address).
enum QRCodeImage {
    /// A QR code for `text`, with a white border and crisp square modules, about 220 points wide.
    static func make(for text: String) -> NSImage? {
        let filter = CIFilter.qrCodeGenerator()
        filter.message = Data(text.utf8)
        filter.correctionLevel = "M"
        guard let output = filter.outputImage else { return nil }
        let scale = max(1, (220 / output.extent.width).rounded(.down))
        let scaled = output.transformed(by: CGAffineTransform(scaleX: scale, y: scale))
        guard let code = CIContext().createCGImage(scaled, from: scaled.extent) else { return nil }
        let border = 4 * scale
        let size = NSSize(width: scaled.extent.width + 2 * border, height: scaled.extent.height + 2 * border)
        return NSImage(size: size, flipped: false) { rect in
            NSColor.white.setFill()
            rect.fill()
            NSGraphicsContext.current?.imageInterpolation = .none
            NSImage(cgImage: code, size: scaled.extent.size)
                .draw(in: NSRect(x: border, y: border, width: scaled.extent.width, height: scaled.extent.height))
            return true
        }
    }
}
