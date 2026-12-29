import Foundation
import XCTest
@testable import MirrorCore

final class StreamDeckSetupTests: XCTestCase {
    private typealias Setup = StreamDeckSetup

    func testVersionsCompareNumericallyAndPadMissingParts() {
        XCTAssertEqual(version("7"), version("7.0.0.0"))
        XCTAssertEqual(version("7.1"), version("07.01.0"))
        XCTAssertGreaterThan(version("7.10"), version("7.9"))
        XCTAssertGreaterThan(version("7.1.0.1"), version("7.1"))
        XCTAssertGreaterThan(version("7.1.1"), version("7.1.0.10"))
        XCTAssertGreaterThan(version("7.100000000000000000000"), version("7.99999999999999999999"))
        for text in ["", "v7.1", "7.1 beta", "7.1 ", "7..1", "7.", ".7", "1.2.3.4.5", "7.-1", "+7", "７"] {
            XCTAssertNil(Setup.Version(text), text)
        }
    }

    func testManifestRequiresAValidVersionString() {
        XCTAssertEqual(Setup.manifestVersion(Data(#"{"Version":"0.100.0.0","Name":"Mirror Wall"}"#.utf8)), version("0.100"))
        for json in ["{", "[]", "null", "{}", #"{"version":"7.1"}"#, #"{"Version":7.1}"#, #"{"Version":"bad"}"#] {
            XCTAssertNil(Setup.manifestVersion(Data(json.utf8)), json)
        }
    }

    func testAppChecksTakePriorityOverPluginChecks() {
        let old = version("6.9")
        let plugin = version("1.2")
        XCTAssertEqual(Setup.decide(app: .notInstalled, installedPlugin: plugin, bundledPlugin: plugin), .appMissing)
        XCTAssertEqual(Setup.decide(app: .installed(old), installedPlugin: nil, bundledPlugin: plugin), .appTooOld(old))
        XCTAssertEqual(Setup.decide(app: .installed(nil), installedPlugin: plugin, bundledPlugin: plugin), .ready)
        XCTAssertEqual(Setup.decide(app: .installed(version("7.0.9")), installedPlugin: plugin, bundledPlugin: nil), .appTooOld(version("7.0.9")))
    }

    func testPluginDecisions() {
        let app = Setup.App.installed(version("7.1"))
        let bundled = version("1.10")
        XCTAssertEqual(Setup.decide(app: app, installedPlugin: nil, bundledPlugin: bundled), .installPlugin)
        XCTAssertEqual(Setup.decide(app: app, installedPlugin: nil, bundledPlugin: nil), .installPlugin)
        XCTAssertEqual(Setup.decide(app: app, installedPlugin: version("1.9"), bundledPlugin: bundled), .updatePlugin)
        XCTAssertEqual(Setup.decide(app: app, installedPlugin: version("1.10.0"), bundledPlugin: bundled), .ready)
        XCTAssertEqual(Setup.decide(app: app, installedPlugin: version("1.11"), bundledPlugin: bundled), .ready)
        XCTAssertEqual(Setup.decide(app: app, installedPlugin: version("1.9"), bundledPlugin: nil), .ready)
    }

    func testWaitCompletesOnceForTheRequiredVersionOrNewer() {
        var wait = Setup.InstallWait.idle
        wait.begin(version: version("1.10"), now: 10)
        wait.begin(version: version("1.8"), now: 11)
        XCTAssertFalse(wait.poll(installed: nil, now: 12))
        XCTAssertFalse(wait.poll(installed: version("1.9"), now: 13))
        XCTAssertTrue(wait.isWaiting)
        XCTAssertTrue(wait.poll(installed: version("1.10.0"), now: 14))
        XCTAssertEqual(wait, .idle)
        XCTAssertFalse(wait.poll(installed: version("1.11"), now: 15))
    }

    func testWaitCanBeCancelledOrRetriedAfterTimeout() {
        var wait = Setup.InstallWait.idle
        wait.begin(version: version("1.10"), now: 10)
        wait.cancel()
        XCTAssertFalse(wait.poll(installed: version("1.11"), now: 11))
        XCTAssertEqual(wait, .idle)
        wait.begin(version: version("1.10"), now: 20)
        XCTAssertFalse(wait.poll(installed: nil, now: 139))
        XCTAssertTrue(wait.isWaiting)
        XCTAssertFalse(wait.poll(installed: version("1.9"), now: 140))
        XCTAssertEqual(wait, .timedOut)
        wait.begin(version: version("1.10"), now: 141)
        XCTAssertTrue(wait.poll(installed: version("1.11"), now: 142))

        // One that arrived while the Mac slept past the deadline still counts.
        wait.begin(version: version("1.10"), now: 200)
        XCTAssertTrue(wait.poll(installed: version("1.10"), now: 900))
        XCTAssertEqual(wait, .idle)
    }

    private func version(_ text: String) -> Setup.Version { Setup.Version(text)! }
}
