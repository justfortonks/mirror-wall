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

    func testOnlyAnOlderPluginWithDifferentOrMissingContentNeedsAnUpdate() {
        let app = Setup.App.installed(version("7.1"))
        let bundled = version("2")
        XCTAssertEqual(Setup.decide(app: app, installedPlugin: version("1"), bundledPlugin: bundled,
                                    installedContent: "same", bundledContent: "same"), .ready)
        XCTAssertEqual(Setup.decide(app: app, installedPlugin: version("1"), bundledPlugin: bundled,
                                    installedContent: "old", bundledContent: "new"), .updatePlugin)
        XCTAssertEqual(Setup.decide(app: app, installedPlugin: version("1"), bundledPlugin: bundled,
                                    bundledContent: "new"), .updatePlugin)
        XCTAssertEqual(Setup.decide(app: app, installedPlugin: version("1"), bundledPlugin: bundled,
                                    installedContent: "old"), .updatePlugin)
        for installed in [version("2"), version("3")] {
            XCTAssertEqual(Setup.decide(app: app, installedPlugin: installed, bundledPlugin: bundled,
                                        installedContent: "other", bundledContent: "new"), .ready)
        }
    }

    func testLaunchUpdateOnlyOffersAnEligiblePluginThatWasNotDeclined() {
        let app = Setup.App.installed(version("7.1"))
        let older = version("1")
        let bundled = version("2")
        func offer(enabled: Bool = true, app: Setup.App = app, installed: Setup.Version? = older,
                   bundled: Setup.Version? = bundled, installedContent: String? = nil,
                   content: String? = "new", declined: String? = nil) -> String? {
            let decision = Setup.decide(app: app, installedPlugin: installed, bundledPlugin: bundled,
                                       installedContent: installedContent, bundledContent: content)
            return Setup.launchUpdateID(enabled: enabled, decision: decision, bundledPlugin: bundled,
                                        bundledContent: content, declined: declined)
        }
        XCTAssertEqual(offer(), "new")
        XCTAssertNil(offer(enabled: false))
        XCTAssertNil(offer(app: .notInstalled))
        XCTAssertNil(offer(app: .installed(version("7.0"))))
        XCTAssertNil(offer(installed: nil))
        XCTAssertNil(offer(bundled: nil))
        XCTAssertNil(offer(installed: bundled))
        XCTAssertNil(offer(installed: version("3")))
        XCTAssertNil(offer(installedContent: "new"))
        XCTAssertNil(offer(declined: "new"))
        XCTAssertNil(offer(bundled: version("3"), declined: "new"))
        XCTAssertEqual(offer(content: "later", declined: "new"), "later")
        let fallback = offer(content: nil)
        XCTAssertNotNil(fallback)
        XCTAssertNil(offer(content: nil, declined: fallback))
        XCTAssertNotNil(offer(bundled: version("3"), content: nil, declined: fallback))
    }

    func testLaunchUpdateWaitKeepsSupportOnAndReportsItsOwnTimeout() {
        var wait = Setup.InstallWait.idle
        wait.begin(version: version("2"), now: 10, updating: true)
        XCTAssertTrue(wait.isWaiting)
        XCTAssertFalse(wait.enablesSupportOnSuccess)
        XCTAssertEqual(wait.statusText, "Waiting for the Stream Deck app to update the plugin…")
        XCTAssertFalse(wait.poll(installed: version("1"), now: 129))
        XCTAssertFalse(wait.poll(installed: version("1"), now: 130))
        XCTAssertFalse(wait.isWaiting)
        XCTAssertFalse(wait.enablesSupportOnSuccess)
        XCTAssertEqual(wait.statusText, "The plugin wasn't updated. Turn this off and on to try again.")
        wait.begin(version: version("2"), now: 140, updating: true)
        XCTAssertFalse(wait.enablesSupportOnSuccess)
        XCTAssertTrue(wait.poll(installed: version("2"), now: 141))
        XCTAssertNil(wait.statusText)
        wait.begin(version: version("2"), now: 150, updating: true)
        wait.cancel()
        XCTAssertFalse(wait.poll(installed: version("2"), now: 151))
        XCTAssertNil(wait.statusText)
        wait.begin(version: version("2"), now: 152)
        XCTAssertTrue(wait.enablesSupportOnSuccess)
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
