import XCTest
@testable import MirrorCore

final class LiteSaveFoldersTests: XCTestCase {
    func testAsksOncePerKindAndRemembersOnlyInThisInstance() throws {
        let root = try temporaryFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        let png = root.appendingPathComponent("png")
        let mov = root.appendingPathComponent("mov")
        for folder in [png, mov] {
            try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: false)
        }

        var folders = LiteSaveFolders()
        XCTAssertNil(folders.folder(for: .screenshots, choose: { nil }))
        XCTAssertEqual(folders.folder(for: .screenshots, choose: { png }), png)
        XCTAssertEqual(folders.folder(for: .recordings, choose: { mov }), mov)
        XCTAssertEqual(folders.folder(for: .screenshots) { XCTFail("Asked again"); return nil }, png)
        XCTAssertEqual(folders.folder(for: .recordings) { XCTFail("Asked again"); return nil }, mov)

        var anotherRun = LiteSaveFolders()
        XCTAssertNil(anotherRun.folder(for: .recordings, choose: { nil }))
    }

    func testMissingOrUnwritableFolderAsksAgain() throws {
        let root = try temporaryFolder()
        defer { try? FileManager.default.removeItem(at: root) }
        let png = root.appendingPathComponent("removed")
        try FileManager.default.createDirectory(at: png, withIntermediateDirectories: false)

        var folders = LiteSaveFolders()
        XCTAssertEqual(folders.folder(for: .screenshots, choose: { png }), png)
        try FileManager.default.removeItem(at: png)
        XCTAssertNil(folders.folder(for: .screenshots, choose: { nil }))
        XCTAssertNil(folders.folder(for: .screenshots, choose: { png }))
        XCTAssertEqual(folders.folder(for: .screenshots, choose: { root }), root)
        XCTAssertNil(folders.folder(for: .screenshots, isWritable: { _ in false }, choose: { nil }))
    }

    func testPhoneNameIsOneSafeFileComponent() {
        XCTAssertEqual(LiteSaveFolders.fileBaseName(nil), "iPhone")
        XCTAssertEqual(LiteSaveFolders.fileBaseName("   "), "iPhone")
        XCTAssertEqual(LiteSaveFolders.fileBaseName("..."), "iPhone")
        XCTAssertEqual(LiteSaveFolders.fileBaseName("Ana’s iPhone"), "Ana’s iPhone")
        XCTAssertEqual(LiteSaveFolders.fileBaseName("../..\\A:/B\n\0"), "-..-A--B--")
        let longName = LiteSaveFolders.fileBaseName(String(repeating: "🛰️", count: 100))
        XCTAssertLessThanOrEqual(longName.utf8.count, 180)
        XCTAssertTrue(longName.allSatisfy { $0 == "🛰️" })
    }

    private func temporaryFolder() throws -> URL {
        let url = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: url, withIntermediateDirectories: false)
        return url
    }
}
