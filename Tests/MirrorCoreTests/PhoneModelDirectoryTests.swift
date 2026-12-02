import XCTest
@testable import MirrorCore

/// A stand-in for the network: counts the pages asked for and answers with whatever it's given.
private final class FakeNetwork: @unchecked Sendable {
    private let lock = NSLock()
    private var asked: [URL] = []
    var reply: (data: Data, status: Int) = (Data(), 404)
    var failure: Error?
    /// How long an answer takes, for checking that two lookups share one question.
    var delay: UInt64 = 0

    var urls: [URL] { lock.withLock { () -> [URL] in asked } }

    func fetch(_ url: URL) async throws -> (data: Data, status: Int) {
        lock.withLock { () -> Void in asked.append(url) }
        if delay > 0 { try await Task.sleep(nanoseconds: delay) }
        if let failure { throw failure }
        return reply
    }
}

final class PhoneModelDirectoryTests: XCTestCase {
    /// AppleDB's page for the iPhone 17e, trimmed to the fields that matter.
    private let page17e = Data(#"{"name":"iPhone 17e","identifier":["iPhone18,5"],"soc":"A19","type":"iPhone","board":["V159AP"],"model":["A3575","A3634","A3635"],"released":"2026-03-11","key":"iPhone18,5","imageKey":"iPhone18,5"}"#.utf8)

    private func temporaryFile() -> URL {
        FileManager.default.temporaryDirectory
            .appendingPathComponent("mirror-wall-tests-\(UUID().uuidString)", isDirectory: true)
            .appendingPathComponent("phone-models.json")
    }

    private func makeDirectory(_ network: FakeNetwork, file: URL? = nil, enabled: @escaping @Sendable () -> Bool = { true }) -> PhoneModelDirectory {
        PhoneModelDirectory(file: file, isEnabled: enabled, fetch: { url in try await network.fetch(url) })
    }

    // MARK: - The built-in table

    func testIPhone17eIsKnownWithoutAnyLookup() {
        XCTAssertEqual(phoneModelName("iPhone18,5"), "iPhone 17e")
        XCTAssertTrue(phoneModelIsKnown("iPhone18,5"))
        XCTAssertEqual(phoneScreenDiagonal("iPhone18,5"), 6.1)
        XCTAssertEqual(BezelStyle(modelCode: "iPhone18,5"), .notch)
    }

    // MARK: - Codes and pages

    func testOnlyAppleModelCodesAreLookedUp() {
        for code in ["iPhone18,5", "iPhone10,3", "iPad14,3", "iPod9,1", "iPhone100,12"] {
            XCTAssertTrue(PhoneModelDirectory.isModelCode(code), code)
        }
        for code in ["", "iPhone", "iPhone18", "iPhone18,", "iPhone,5", "iPhone18,5,1", "iPhone18,5\n", "iPhone18,5/../x",
                     " iPhone18,5", "iPhone1234,5", "Pixel 8", "Zebra Technologies HC50", "iPhone18,٥"] {
            XCTAssertFalse(PhoneModelDirectory.isModelCode(code), code)
        }
        XCTAssertEqual(PhoneModelDirectory.lookupURL(for: "iPhone18,5")?.absoluteString, "https://api.appledb.dev/device/iPhone18,5.json")
        XCTAssertNil(PhoneModelDirectory.lookupURL(for: "iPhone18,5/../../x"))
    }

    func testReadsTheNameFromAppleDBsPage() {
        XCTAssertEqual(PhoneModelDirectory.name(fromAppleDB: page17e, code: "iPhone18,5"), "iPhone 17e")
        // The identifier may be a single string.
        let single = Data(#"{"name":"iPad Pro 11-inch (M5)","identifier":"iPad17,3"}"#.utf8)
        XCTAssertEqual(PhoneModelDirectory.name(fromAppleDB: single, code: "iPad17,3"), "iPad Pro 11-inch (M5)")
    }

    func testRefusesPagesThatAreNotForThisModel() {
        // Another device's page.
        XCTAssertNil(PhoneModelDirectory.name(fromAppleDB: page17e, code: "iPhone18,3"))
        // No name, no identifier, a name that isn't a phone's, an empty name, a name with a line break.
        XCTAssertNil(PhoneModelDirectory.name(fromAppleDB: Data(#"{"identifier":["iPhone18,5"]}"#.utf8), code: "iPhone18,5"))
        XCTAssertNil(PhoneModelDirectory.name(fromAppleDB: Data(#"{"name":"iPhone 17e"}"#.utf8), code: "iPhone18,5"))
        XCTAssertNil(PhoneModelDirectory.name(fromAppleDB: Data(#"{"name":"Battery Charger","identifier":["iPhone18,5"]}"#.utf8), code: "iPhone18,5"))
        XCTAssertNil(PhoneModelDirectory.name(fromAppleDB: Data(#"{"name":"  ","identifier":["iPhone18,5"]}"#.utf8), code: "iPhone18,5"))
        XCTAssertNil(PhoneModelDirectory.name(fromAppleDB: Data(#"{"name":"iPhone 17e\nfree gift","identifier":["iPhone18,5"]}"#.utf8), code: "iPhone18,5"))
        // Not JSON, not an object, too long.
        XCTAssertNil(PhoneModelDirectory.name(fromAppleDB: Data("<html>".utf8), code: "iPhone18,5"))
        XCTAssertNil(PhoneModelDirectory.name(fromAppleDB: Data("[]".utf8), code: "iPhone18,5"))
        XCTAssertNil(PhoneModelDirectory.name(fromAppleDB: Data(#"{"name":"iPhone \#(String(repeating: "x", count: 80))","identifier":["iPhone18,5"]}"#.utf8), code: "iPhone18,5"))
    }

    // MARK: - Looking up and remembering

    func testLooksUpANameAndRemembersItAcrossLaunches() async {
        let network = FakeNetwork()
        network.reply = (page17e, 200)
        let file = temporaryFile()
        let directory = makeDirectory(network, file: file)

        XCTAssertNil(directory.name(for: "iPhone18,5"))
        let result = await directory.lookUp("iPhone18,5")
        XCTAssertEqual(result, .found("iPhone 17e"))
        XCTAssertEqual(directory.name(for: "iPhone18,5"), "iPhone 17e")
        XCTAssertEqual(network.urls.map(\.absoluteString), ["https://api.appledb.dev/device/iPhone18,5.json"])

        // Asking again doesn't ask the network again.
        let again = await directory.lookUp("iPhone18,5")
        XCTAssertEqual(again, .found("iPhone 17e"))
        XCTAssertEqual(network.urls.count, 1)

        // A later launch reads it from the file, with no network at all.
        let offline = FakeNetwork()
        offline.failure = URLError(.notConnectedToInternet)
        let later = makeDirectory(offline, file: file)
        XCTAssertEqual(later.name(for: "iPhone18,5"), "iPhone 17e")
        let fromFile = await later.lookUp("iPhone18,5")
        XCTAssertEqual(fromFile, .found("iPhone 17e"))
        XCTAssertTrue(offline.urls.isEmpty)
    }

    func testAModelAppleDBDoesNotKnowIsLeftAloneForADay() async {
        let network = FakeNetwork() // answers 404
        let file = temporaryFile()
        let directory = makeDirectory(network, file: file)
        let start = Date(timeIntervalSince1970: 1_800_000_000)

        let first = await directory.lookUp("iPhone99,1", now: start)
        XCTAssertEqual(first, .notFound)
        let soon = await directory.lookUp("iPhone99,1", now: start.addingTimeInterval(3600))
        XCTAssertEqual(soon, .skipped)
        XCTAssertEqual(network.urls.count, 1)

        // The wait survives a relaunch, and ends after a day, when the page may exist.
        let relaunched = makeDirectory(network, file: file)
        let stillWaiting = await relaunched.lookUp("iPhone99,1", now: start.addingTimeInterval(3600))
        XCTAssertEqual(stillWaiting, .skipped)
        network.reply = (Data(#"{"name":"iPhone 99","identifier":["iPhone99,1"]}"#.utf8), 200)
        let nextDay = await relaunched.lookUp("iPhone99,1", now: start.addingTimeInterval(PhoneModelDirectory.retryAfterMiss + 1))
        XCTAssertEqual(nextDay, .found("iPhone 99"))
        XCTAssertEqual(network.urls.count, 2)
    }

    func testAFailedLookupIsAskedAgainNextTime() async {
        let network = FakeNetwork()
        network.failure = URLError(.notConnectedToInternet)
        let directory = makeDirectory(network)

        let offline = await directory.lookUp("iPhone18,5")
        guard case .failed = offline else { return XCTFail("expected a failure, got \(offline)") }

        network.failure = nil
        network.reply = (page17e, 200)
        let online = await directory.lookUp("iPhone18,5")
        XCTAssertEqual(online, .found("iPhone 17e"))
        XCTAssertEqual(network.urls.count, 2)
    }

    func testAServerErrorAndAnUnreadableAnswerAreFailures() async {
        let network = FakeNetwork()
        network.reply = (Data(), 503)
        let directory = makeDirectory(network)
        let unavailable = await directory.lookUp("iPhone18,5")
        guard case .failed = unavailable else { return XCTFail("expected a failure, got \(unavailable)") }

        network.reply = (Data("<html>Welcome</html>".utf8), 200)
        let unreadable = await directory.lookUp("iPhone18,5")
        guard case .failed = unreadable else { return XCTFail("expected a failure, got \(unreadable)") }
        XCTAssertNil(directory.name(for: "iPhone18,5"))
    }

    func testSwitchedOffAsksNothing() async {
        let network = FakeNetwork()
        network.reply = (page17e, 200)
        let directory = makeDirectory(network, enabled: { false })
        let result = await directory.lookUp("iPhone18,5")
        XCTAssertEqual(result, .skipped)
        XCTAssertTrue(network.urls.isEmpty)
    }

    func testAnythingThatIsNotAnAppleCodeAsksNothing() async {
        let network = FakeNetwork()
        network.reply = (page17e, 200)
        let directory = makeDirectory(network)
        for code in ["", "Zebra Technologies HC50", "iPhone18,5/../../etc", "iPhone18,5?x=1"] {
            let result = await directory.lookUp(code)
            XCTAssertEqual(result, .skipped, code)
        }
        XCTAssertTrue(network.urls.isEmpty)
    }

    func testTwoSlotsMeetingTheSameNewModelAskOnce() async {
        let network = FakeNetwork()
        network.reply = (page17e, 200)
        network.delay = 100_000_000
        let directory = makeDirectory(network)
        async let first = directory.lookUp("iPhone18,5")
        async let second = directory.lookUp("iPhone18,5")
        let results = await [first, second]
        XCTAssertEqual(results, [.found("iPhone 17e"), .found("iPhone 17e")])
        XCTAssertEqual(network.urls.count, 1)
    }

    // MARK: - The one-time question

    func testLookupsStartOffAndTheQuestionIsAskedOnce() throws {
        let suite = "mirror-wall-tests-\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }

        // A fresh install or an update from a copy without lookups: not asked yet, and off.
        XCTAssertTrue(PhoneModelDirectory.needsToAsk(defaults))
        XCTAssertFalse(defaults.bool(forKey: PhoneModelDirectory.enabledKey))

        PhoneModelDirectory.record(answer: true, in: defaults)
        XCTAssertFalse(PhoneModelDirectory.needsToAsk(defaults))
        XCTAssertTrue(defaults.bool(forKey: PhoneModelDirectory.enabledKey))

        // "Leave Off" is remembered as an answer too, so the question doesn't come back.
        PhoneModelDirectory.record(answer: false, in: defaults)
        XCTAssertFalse(PhoneModelDirectory.needsToAsk(defaults))
        XCTAssertFalse(defaults.bool(forKey: PhoneModelDirectory.enabledKey))
    }

    func testIgnoresEditedOrBrokenSavedEntries() throws {
        let file = temporaryFile()
        try FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
        let saved = #"{"names":{"iPhone18,5":"iPhone 17e","Zebra HC50":"Zebra","iPhone18,6":"","iPhone18,7":"bad\nname"},"misses":{}}"#
        try Data(saved.utf8).write(to: file)
        let directory = PhoneModelDirectory(file: file)
        XCTAssertEqual(directory.name(for: "iPhone18,5"), "iPhone 17e")
        XCTAssertNil(directory.name(for: "Zebra HC50"))
        XCTAssertNil(directory.name(for: "iPhone18,6"))
        XCTAssertNil(directory.name(for: "iPhone18,7"))

        try Data("not json".utf8).write(to: file)
        XCTAssertNil(PhoneModelDirectory(file: file).name(for: "iPhone18,5"))
    }
}
