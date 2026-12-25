import CoreVideo
import Darwin
import Foundation

/// Local integration hook. Both --test-lite-cast and MIRRORWALL_LITE_CAST_TEST=1 must be
/// supplied at launch, with anonymous pipes for input and output. Network messages cannot
/// enable it. It uses a loopback-only Cast listener and a stand-in for uxplay. The pairing
/// code goes only to the inherited pipe, never to a log or file. Closing stdin quits normally.
final class LiteCastTest {
    static func atLaunch(arguments: [String], environment: [String: String]) -> LiteCastTest? {
        guard arguments.contains("--test-lite-cast"), environment["MIRRORWALL_LITE_CAST_TEST"] == "1",
              isPipe(STDIN_FILENO), isPipe(STDOUT_FILENO) else { return nil }
        let receiver = environment["MIRRORWALL_LITE_CAST_TEST_RECEIVER"]
            .flatMap { $0.hasPrefix("/") ? URL(fileURLWithPath: $0) : nil }
        return LiteCastTest(receiver: receiver)
    }

    private static func isPipe(_ fd: Int32) -> Bool {
        var info = stat()
        return fstat(fd, &info) == 0 && info.st_mode & S_IFMT == S_IFIFO
    }

    let receiver: URL?
    var quit: (() -> Void)?
    private let input = DispatchSource.makeReadSource(fileDescriptor: STDIN_FILENO, queue: .main)

    private init(receiver: URL?) {
        self.receiver = receiver
        input.setEventHandler { [weak self] in
            var byte: UInt8 = 0
            if read(STDIN_FILENO, &byte, 1) == 0 {
                self?.input.cancel()
                self?.quit?()
            }
        }
        input.resume()
    }

    deinit { input.cancel() }

    func event(_ name: String, _ values: [String: Any] = [:]) {
        var fields = values
        fields["event"] = name
        guard var data = try? JSONSerialization.data(withJSONObject: fields) else { return }
        data.append(10)
        try? FileHandle.standardOutput.write(contentsOf: data)
    }

    func picture(_ image: CVImageBuffer, timestamp: UInt32) {
        guard CVPixelBufferIsPlanar(image), CVPixelBufferLockBaseAddress(image, .readOnly) == kCVReturnSuccess else { return }
        defer { CVPixelBufferUnlockBaseAddress(image, .readOnly) }
        guard let luma = CVPixelBufferGetBaseAddressOfPlane(image, 0)?.assumingMemoryBound(to: UInt8.self) else { return }
        let width = CVPixelBufferGetWidthOfPlane(image, 0)
        let height = CVPixelBufferGetHeightOfPlane(image, 0)
        let row = (height / 2) * CVPixelBufferGetBytesPerRowOfPlane(image, 0)
        event("picture", ["width": width, "height": height, "timestamp": timestamp,
                          "left": luma[row + width / 4], "right": luma[row + 3 * width / 4]])
    }
}
